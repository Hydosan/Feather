using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using System.Windows.Threading;
using Feather.Controls;
using Feather.Core;

namespace Feather;

public enum Screen { Fly, Library, Browse, Studios, Tune, Clean, Tools }

/// <summary>Everything the screens show, and the actions they offer. Lives on the interface thread.</summary>
public sealed partial class AppModel : Observable
{
    private readonly Env _real;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(5) };
    private Env _env;
    private State _state = new();
    private SimInstall? _install;
    private Library? _library;
    private Installer? _installer;
    private Tuner? _tuner;
    private Cleaner _cleaner;
    private readonly GitHub _github;
    private readonly Tools _tools;
    private readonly Picks _picks;
    private bool? _simWasRunning;

    public AppModel(Env env, Hardware hardware)
    {
        _real = _env = env;
        Hardware = hardware;
        _cleaner = new Cleaner(env, null, _state);
        _github = new GitHub(env);
        _tools = new Tools(env, _github);
        _links = new Links(_github);
        _picks = new Picks(env, _github);
        _log = new Logbook(env);
        _studios = new Studios(env);
        _self = new SelfUpdate(env, _github, Repo, Version);
        StudioRows = [.. Studios.Catalog.Select(s => new StudioRow(s, this))];
        Kinds =
        [
            new("All", r => !r.IsTucked),
            new("Aircraft", r => r.Addon.Kind == AddonKind.Aircraft),
            new("Airports", r => r.Addon.Kind == AddonKind.Airport),
            new("Scenery", r => r.Addon.Kind == AddonKind.Scenery),
            new("Liveries", r => r.Addon.Kind == AddonKind.Livery),
            new("Extras", r => r.Addon.Kind == AddonKind.Other),
        ];
        Filters =
        [
            new("On and off", _ => true),
            new("On", r => r.IsOn),
            new("Off", r => !r.IsOn),
            new("Favourites", r => r.IsFavourite),
            new("Updates", r => r.HasUpdate),
            new("To fix", r => r.HasProblem),
        ];
        AddonView = CollectionViewSource.GetDefaultView(Addons);
        Kind = Kinds[0];
        Filter = Filters[0];
        // Liveries that sit under their aircraft still turn up when you look for something.
        AddonView.Filter = r => r is AddonRow row && (Kind.Match(row) || Kind == Kinds[0] && (Search.Length > 0 || Filter != Filters[0])) && Filter.Match(row) && MatchesSearch(row);
        ToolGroups =
        [
            new("All", _ => true),
            new("Installed", t => t.IsInstalled),
            new("Flying", t => t.Tool.Group == ToolGroup.Flying),
            new("Performance", t => t.Tool.Group == ToolGroup.Performance),
            new("Aircraft", t => t.Tool.Group == ToolGroup.Aircraft),
            new("Hardware", t => t.Tool.Group == ToolGroup.Hardware),
            new("Yours", t => t.IsOwn || t.IsLinked),
        ];
        ToolView = CollectionViewSource.GetDefaultView(ToolRows);
        Group = ToolGroups[0];
        ToolView.Filter = t => t is ToolRow row && Group.Match(row);
        _watch.Tick += (_, _) => { if (!_env.IsTest) SimSeen(Sim.IsRunning()); };
        _watch.Start();
    }

    // --- Where things are ---

    public Hardware Hardware { get; }
    public bool HasSim => _install is not null;
    public bool Loaded { get; private set => Set(ref field, value); }
    public string DataFolder => _env.Data;
    /// <summary>The sim's graphics settings are at hand too. With only its Community folder known, mods work and these don't.</summary>
    public bool HasSettings => _tuner is not null;
    public string CommunityPath => _install?.Community ?? "";
    public string LibraryPath => _library?.Root ?? "";
    public string GpuLine => Hardware.VramGB >= 1 ? $"{Hardware.Gpu} ({Hardware.VramGB:0} GB)" : Hardware.Gpu;
    public bool SimRunning { get; private set { if (Set(ref field, value)) RaiseChecks(); } }

    public Screen Screen { get; set { if (Set(ref field, value)) { Raise(nameof(Ambient)); _ = Entered(value); } } }
    public Sheet? Sheet { get; private set => Set(ref field, value); }

    /// <summary>Loads everything the home screen needs, telling the startup window how far it is.</summary>
    public async Task Start(Action<double, string> step)
    {
        await Open(_real, step);
        if (!NeedsSetup) Screen = OpensOn switch { 1 => Screen.Library, 2 => Screen.Browse, _ => Screen.Fly };
        Loaded = true;
        if (ChecksUpdates) _ = CheckUpdates();
        _ = FillHome();
        _ = FindStudios();
        _ = WatchSelf();
    }

    private async Task Open(Env env, Action<double, string>? step = null)
    {
        step?.Invoke(0.2, "Looking for Flight Simulator");
        _env = env;
        _state = await Task.Run(() => State.Load(env));
        var installs = await Task.Run(() => Sim.Find(env, _state.CustomConfig, _state.PackagesPath));
        _install = installs.FirstOrDefault();
        _log = new Logbook(env);
        await Task.Run(_log.Load);
        _undo.Clear();
        _cleaner = new Cleaner(env, _install, _state);
        if (_cleaner.NoteDriver(Hardware.Driver)) _state.Save(env);
        // The library works without the sim too, so mods can be collected before it's installed.
        Action<string> recycle = env.IsTest ? Files.DeleteTree : Files.Recycle;
        _library = new Library(_install, _state.LibraryPath ?? Sim.DefaultLibrary(env, _install), _state, recycle);
        _installer = new Installer(_library);
        _inspector = new Inspector(Path.Combine(env.Data, "looks"), _library.Root, _install?.Community);
        _cleaner.Library = _library.Root;
        // Whatever was removed last time had its chance to come back.
        await Try(() => Locked(_library.ClearAside));
        await Try(() => Locked(_library.Recover));
        _ = Task.Run(() => Files.ClearOlder(Path.Combine(env.Data, "downloads"), TimeSpan.FromDays(2)));
        _tuner = _install?.ConfigPath is null ? null : new Tuner(env, _install);
        (_tools.Folder, _tools.Linked) = (Path.Combine(_library.Root, Library.ToolsFolder), _state.LinkedTools);
        Addons.Clear();
        Selected = null;
        ToolRows.Clear();
        Raise("");
        ReloadPresets();
        step?.Invoke(0.35, "Reading your mods");
        await Try(() => Rescan(step is null ? null : new Progress<double>(part => step(0.35 + part * 0.3, "Reading your mods"))));
        await CatchUp();
        if (_install is null)
        {
            Raise("");
            return;
        }
        step?.Invoke(0.7, "Checking your graphics settings");
        LoadTuning();
        step?.Invoke(0.8, "Measuring caches");
        await ScanCaches();
        Raise("");
    }

    /// <summary>Looks for the sim again, for someone who just installed it.</summary>
    public async Task LookAgain()
    {
        await Open(_real);
        if (!HasSim) Say("Still no sign of it. Start the sim once, or choose its Community folder yourself.");
        else if (!HasSettings) Say("Still no sign of its settings. Start the sim once, or choose UserCfg.opt yourself.");
    }

    public Task UseConfig(string path) => Try(async () =>
    {
        await Task.Run(() => Sim.Read(Edition.Custom, path));
        var state = State.Load(_real);
        state.CustomConfig = path;
        state.Save(_real);
        await Open(_real);
    });

    /// <summary>Mods go where the person says, and the sim's settings are looked for around it.</summary>
    public Task UseCommunity(string folder) => Try(async () =>
    {
        var packages = await Task.Run(() => Sim.PackagesAround(_real, folder));
        if (_state.LibraryPath is { } library && Paths.Inside(Path.Combine(packages, "Community"), library))
            throw new IOException("Your Feather folder is inside that one. Move it out of Community first.");
        var state = State.Load(_real);
        // The folder the sim names itself needs no remembering, and is followed when it moves.
        var own = await Task.Run(() => Sim.Find(_real, state.CustomConfig).FirstOrDefault());
        state.PackagesPath = own is not null && Paths.Same(own.PackagesPath, packages) ? null : packages;
        // The library's usual place follows the sim, so mods that are already in it hold it where it is.
        if (Addons.Count > 0) state.LibraryPath ??= _library!.Root;
        state.Save(_real);
        await Open(_real);
        if (Loaded) Say($"Mods now go in {CommunityPath}.");
    });

    public Task UseLibrary(string folder) => Try(async () =>
    {
        if (_install is not null && (Paths.Same(folder, _install.Community) || Paths.Inside(_install.Community, folder) || Paths.Inside(folder, _install.Community)))
            throw new IOException("The library can't be inside Community, or hold it. Pick a separate folder.");
        _state.LibraryPath = folder;
        _state.Save(_env);
        await Open(_env);
    });

    private Task Entered(Screen screen) => screen switch
    {
        Screen.Tools => LoadTools(),
        Screen.Fly => FillHome(),
        Screen.Studios => FindStudios(),
        Screen.Clean => ScanCaches(),
        Screen.Tune when HasSettings => Try(() => { LoadTuning(); return Task.CompletedTask; }),
        _ => Task.CompletedTask,
    };

    /// <summary>Runs an action and shows any failure in the strip, in the app's own words.</summary>
    private async Task Try(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException
            or System.Net.Http.HttpRequestException or Win32Exception or TaskCanceledException or TimeoutException or System.Text.Json.JsonException or System.Runtime.InteropServices.COMException)
        {
            Say(Explain(e), failed: true);
        }
    }

    internal static string Explain(Exception e) => e switch
    {
        System.Net.Http.HttpRequestException => "Couldn't get online. Check your connection, then try again.",
        UnauthorizedAccessException => "Windows blocked that. Another program may be using the files, or they need admin rights.",
        Win32Exception { NativeErrorCode: 1223 } => "You cancelled the Windows prompt, so nothing was installed.",
        TaskCanceledException or TimeoutException => "That took too long to answer. Try again.",
        System.Text.Json.JsonException => "That answer can't be read. Try again later.",
        _ => e.Message,
    };

    // --- Mods ---

    public ObservableCollection<AddonRow> Addons { get; } = [];
    public ICollectionView AddonView { get; }
    public IReadOnlyList<FilterRow> Filters { get; }
    /// <summary>What sort of mod to show. Works together with Filter.</summary>
    public ObservableCollection<FilterRow> Kinds { get; }
    public FilterRow Kind { get; set { if (value is not null && Set(ref field, value)) { Raise(nameof(ShowsBought)); RefreshView(); } } }
    public IReadOnlyList<string> Sorts { get; } = ["By name", "Newest first", "Largest first"];
    public int SortIndex
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            ((ListCollectionView)AddonView).CustomSort = value switch
            {
                1 => Comparer<AddonRow>.Create((a, b) => Added(b).CompareTo(Added(a))),
                2 => Comparer<AddonRow>.Create((a, b) => b.Addon.Size.CompareTo(a.Addon.Size)),
                _ => null,
            };
        }
    }
    private static DateTime Added(AddonRow row) => row.Choice?.Added ?? row.Addon.Modified;
    public FilterRow Filter { get; set { if (value is not null && Set(ref field, value)) RefreshView(); } }
    public string Search { get; set { if (Set(ref field, value)) RefreshView(); } } = "";
    public AddonRow? Selected
    {
        get;
        set
        {
            if (field is not null) field.PropertyChanged -= PictureCame;
            if (Set(ref field, value)) Raise(nameof(Ambient));
            if (value is null) return;
            value.PropertyChanged += PictureCame;
            Describe(value);
        }
    }
    private void PictureCame(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName is "" or nameof(AddonRow.Picture)) Raise(nameof(Ambient)); }
    /// <summary>With no sim and nothing collected yet, the library has only its message to show.</summary>
    public bool ShowsLibrary => HasSim || Addons.Count > 0;
    public bool NoMatches => ShowsLibrary && !ShowsBought && AddonView.IsEmpty;
    public bool HasNoMods => HasSim && Addons.Count == 0;
    public string EmptyText => Addons.Count == 0
        ? "No mods yet. Drop a download here, or find one online."
        : Search.Length > 0 || Kind != Kinds[0] ? "No mod matches that."
        : Filter == Filters[^1] ? "Nothing to fix. Every mod that's on looks healthy."
        : Filter == Filters[3] ? "No favourites yet. Press the star on a mod to keep it here."
        : Filter == Filters[4] ? "Every mod Feather can check is up to date." : "No mod matches that.";

    private bool MatchesSearch(AddonRow row) => Search.Length == 0 || Search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
        row.Addon.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
        row.Addon.Creator.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
        row.Addon.Id.Contains(word, StringComparison.OrdinalIgnoreCase));

    private void RefreshView()
    {
        AddonView.Refresh();
        Raise(nameof(NoMatches));
        Raise(nameof(EmptyText));
        Raise(nameof(HasNoMods));
        Raise(nameof(ShowsLibrary));
    }

    private void CountFilters()
    {
        foreach (var filter in Kinds.Concat(Filters)) filter.Count = filter == _boughtKind ? Bought.Count : Addons.Count(filter.Match);
    }

    public Task Reload() => Try(() => Rescan());

    private async Task Rescan(IProgress<double>? progress = null)
    {
        if (_library is null) return;
        var (scanned, bought) = await Locked(() => (_library.Scan(progress), _library.Marketplace()));
        ShowBought(bought);
        var left = Addons.ToDictionary(r => r.Addon.Path + "|" + r.Addon.Id, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < scanned.Count; i++)
        {
            // Moving a real Community folder into the library changes its path but not its identity.
            var addon = scanned[i];
            var row = left.GetValueOrDefault(addon.Path + "|" + addon.Id) ?? left.Values.FirstOrDefault(r => r.Addon.Id == addon.Id && scanned.All(s => s == addon || s.Id != addon.Id));
            if (row is not null)
            {
                left.Remove(row.Addon.Path + "|" + row.Addon.Id);
                row.Update(addon);
                var at = Addons.IndexOf(row);
                if (at != i && i < Addons.Count) Addons.Move(at, i);
            }
            else
            {
                Addons.Insert(Math.Min(i, Addons.Count), new AddonRow(addon, this));
            }
        }
        foreach (var row in left.Values) Addons.Remove(row);
        foreach (var row in Addons)
        {
            // A rescan makes new rows, so give them what is already known about updates.
            if (_newest.TryGetValue(row.Addon.Id, out var newest)) row.Found(newest, IsNewer(row, newest));
        }
        PutWithAircraft();
        CountFilters();
        RefreshView();
        RebuildTiles();
        ShareWithStudios();
        Raise(nameof(NoMatches));
        Raise(nameof(EmptyText));
        Raise(nameof(HasNoMods));
        Raise(nameof(ShowsLibrary));
        RaiseChecks();
    }

    /// <summary>File work runs off the interface thread and one job at a time.</summary>
    private async Task<T> Locked<T>(Func<T> work)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            _gate.Release();
        }
    }

    private Task Locked(Action work) => Locked(() => { work(); return true; });

    public async void Switch(AddonRow row, bool on)
    {
        await Try(async () =>
        {
            var moved = !on && row.Addon.Place == Place.Community;
            await Locked(() =>
            {
                // Another change may have just moved this mod, so make sure where it is now.
                var now = _library!.IsStill(row.Addon) ? [] : _library.Scan();
                _library.SetEnabled(now.FirstOrDefault(a => a.Path == row.Addon.Path) ?? now.FirstOrDefault(a => a.Id == row.Addon.Id) ?? row.Addon, on);
            });
            _state.ActivePreset = null;
            _state.Save(_env);
            CanGoBack(on ? $"Turned {row.Title} off again." : $"Turned {row.Title} on again.", () => SwitchTo([row.Addon.Id], !on));
            if (moved) Say($"Turned off {row.Title} and moved it to your library.", "Undo", () => _ = GoBack());
            NoteRunning();
        });
        await Reload();
        Raise(nameof(ActivePreset));
        // Puts the switch back if nothing changed.
        row.Update(row.Addon);
    }

    private void NoteRunning()
    {
        if (SimRunning) Say("The sim is running. Mod changes show up the next time you start it.");
    }

    public Task FixAddons() => Try(async () =>
    {
        await Locked(() => _library!.Repair(_library.Scan()));
        await Rescan();
    });

    public Task Check(AddonRow row) => Try(async () =>
    {
        row.CheckResult = "Checking";
        var (missing, changed) = await Task.Run(() => Library.Verify(row.Addon));
        row.CheckResult = (missing, changed) switch
        {
            (0, 0) => "All files are present and complete.",
            (_, 0) => $"{Count(missing, "file is", "files are")} missing. Install it again.",
            (0, _) => $"{Count(changed, "file differs", "files differ")} from the original. That's normal if you edited it.",
            _ => $"{Count(missing, "file is", "files are")} missing and {Count(changed, "differs", "differ")} from the original. Install it again.",
        };
    });

    public Task Remove(AddonRow row) => Remove([row]);

    public void Reveal(string path) => _ = Try(() =>
    {
        using var _ = System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\"");
        return Task.CompletedTask;
    });

    // --- Installing ---

    /// <summary>Installs from an archive or folder. Returns the folder names of what was installed.</summary>
    /// <param name="staged">The same thing, when it's already unpacked.</param>
    /// <param name="wanted">The mods in it that were already confirmed, by their place inside. Null installs the only one, and asks when there are more.</param>
    public async Task<IReadOnlyList<string>> Install(string source, JobRow? job = null, Staged? staged = null, IReadOnlySet<string>? wanted = null)
    {
        if (_installer is null)
        {
            Say("Feather needs to find the sim before it can install mods.", failed: true);
            return [];
        }
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
        job ??= Begin(name);
        job.Text = $"Unpacking {name}";
        job.Progress = 0;
        try
        {
            var current = Addons.Select(r => r.Addon).ToList();
            var progress = new Progress<double>(p => job.Progress = p);
            HoldPlace();
            staged ??= await Locked(() => _installer.Stage(source, current, progress));
            string PlaceOf(StagedPackage package) => Path.GetRelativePath(staged.Folder, package.Path).Replace('\\', '/');
            var asked = wanted is not null;
            if (wanted is null && staged.Packages.Count > 1)
            {
                var sheet = SheetFor([Inspector.Of(staged)]);
                asked = await Ask(sheet);
                wanted = asked ? sheet.Items.Where(i => i.Chosen).Select(i => i.Found.Inside).ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>();
            }
            IReadOnlyList<StagedPackage> chosen = [.. staged.Packages.Where(p => wanted?.Contains(PlaceOf(p)) != false).DistinctBy(p => p.Info.Id, StringComparer.OrdinalIgnoreCase)];
            if (chosen.Count == 0)
            {
                await Locked(() => _installer.Discard(staged.Folder));
                Jobs.Remove(job);
                return [];
            }
            job.Text = $"Installing {name}";
            job.Progress = -1;
            var ids = await Locked(() => _installer.Commit(staged, chosen, current));
            foreach (var id in ids)
            {
                _newest.Remove(id);
                // Kept originals belong to the version that was just replaced.
                if (Directory.Exists(OriginalOf(id, ""))) Files.DeleteTree(OriginalOf(id, ""));
                Remember(id, c => (c.Added, c.Release, c.Refused) = (c.Added ?? DateTime.Now, null, null));
            }
            _state.Save(_env);
            await Rescan();
            var first = Addons.FirstOrDefault(r => r.Addon.Id == chosen[0].Info.Id);
            Finish(job, !HasSim ? $"Added {(chosen.Count > 1 ? $"{chosen.Count} mods" : chosen[0].Info.Title)} to your library, ready for when Flight Simulator is on this PC."
                : chosen.Count > 1 ? $"Installed {chosen.Count} mods and turned them on."
                : chosen[0].Replaces ? $"Updated {chosen[0].Info.Title} from {chosen[0].ReplacesVersion} to {chosen[0].Info.Version}."
                : $"Installed {chosen[0].Info.Title} and turned it on.{(!asked && chosen[0].Info.For == BuiltFor.Fs2020 ? " It was made for FS2020, so try it before a long flight." : "")}", "Show", () =>
            {
                Kind = Kinds[0];
                Filter = Filters[0];
                Search = "";
                Screen = Screen.Library;
                Selected = first;
            });
            NoteRunning();
            return ids;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            if (staged is not null) await Task.Run(() => _installer.Discard(staged.Folder));
            Fail(job, Explain(e));
            await Reload();
            return [];
        }
    }

    // --- What the person chose for each mod ---

    public ModChoice? ChoiceFor(Addon addon) => _state.Mods.GetValueOrDefault(addon.Id);

    private void Remember(string id, Action<ModChoice> change)
    {
        var choice = _state.Mods.GetValueOrDefault(id) ?? new ModChoice();
        change(choice);
        // A scan may be reading the old list in the background, so hand it a new one instead of changing it.
        _state.Mods = new(_state.Mods) { [id] = choice };
    }

    public void Choose(AddonRow row, Action<ModChoice> change)
    {
        Remember(row.Addon.Id, change);
        _state.Save(_env);
        row.Update(row.Addon);
        CountFilters();
        if (Filter != Filters[0]) RefreshView();
    }

    /// <summary>Opens the settings for one mod, and saves them if they were kept.</summary>
    public async Task Configure(AddonRow row)
    {
        var files = await Task.Run(() => Library.SettingsFiles(row.Addon).Select(f =>
        {
            var name = Path.GetRelativePath(row.Addon.Path, f);
            return new SettingsFile(f, name, File.Exists(OriginalOf(row.Addon.Id, name)));
        }).ToList());
        var sheet = new ModSheet(row, _state.Presets, files);
        if (!await Ask(sheet)) return;
        await Try(async () =>
        {
            var page = sheet.Page.Trim();
            if (page.Length > 0 && !page.Contains("://")) page = "https://" + page;
            if (page.Length > 0 && (!Uri.TryCreate(page, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))) throw new ArgumentException("That page isn't a web address, so nothing was saved. Copy it from your browser's address bar.");
            var moved = sheet.Kind.Kind != row.Addon.Kind;
            Remember(row.Addon.Id, c =>
            {
                c.Name = sheet.Name.Trim() is { Length: > 0 } name && name != row.Addon.OwnTitle ? name : null;
                c.Kind = sheet.Kind.Kind == row.Addon.OwnKind ? null : sheet.Kind.Kind;
                c.Note = sheet.Note.Trim() is { Length: > 0 } note ? note : null;
                if (c.Page != page) (c.Release, c.Asset) = (null, null);
                c.Page = page.Length > 0 ? page : null;
                c.SkipsUpdates = !sheet.ChecksUpdates;
            });
            foreach (var pick in sheet.Presets)
            {
                pick.Preset.Addons.RemoveAll(id => id.Equals(row.Addon.Id, StringComparison.OrdinalIgnoreCase));
                if (pick.Chosen) pick.Preset.Addons.Add(row.Addon.Id);
            }
            _state.Save(_env);
            await Rescan();
            if (moved && _state.SortsMods && Addons.FirstOrDefault(r => r.Addon.Id == row.Addon.Id) is { Addon.Place: Place.Library } now)
            {
                await Locked(() => _library!.Sort([now.Addon]));
                await Rescan();
            }
            _newest.Remove(row.Addon.Id);
            await CheckUpdates();
        });
    }

    private string OriginalOf(string id, string name) => Path.Combine(_env.Data, "originals", id, name);

    /// <summary>Opens a mod's own settings file in Notepad, after keeping the original once.</summary>
    public void EditFile(ModSheet sheet, SettingsFile file) => _ = Try(() =>
    {
        var original = OriginalOf(sheet.Row.Addon.Id, file.Name);
        if (!File.Exists(original))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(original)!);
            File.Copy(file.Path, original);
        }
        file.HasCopy = true;
        if (!_env.IsTest) using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", [file.Path]))) { }
        return Task.CompletedTask;
    });

    public void RestoreFile(ModSheet sheet, SettingsFile file) => _ = Try(() =>
    {
        var original = OriginalOf(sheet.Row.Addon.Id, file.Name);
        File.Copy(original, file.Path, overwrite: true);
        File.Delete(original);
        file.HasCopy = false;
        Say($"Put {Path.GetFileName(file.Name)} back the way it was.");
        return Task.CompletedTask;
    });

    // --- Newer versions of mods ---

    private readonly Dictionary<string, Release> _newest = new(StringComparer.OrdinalIgnoreCase);

    private (string Repo, string Asset, string Page, string? Tag)? SourceOf(AddonRow row)
    {
        var known = Picks.Essentials.FirstOrDefault(p => p.Package == row.Addon.Id);
        var page = row.Page ?? known?.Page;
        return GitHub.RepoOf(page) is { } repo ? (repo, row.Choice?.Asset ?? (known?.Repo == repo ? known.Asset : null) ?? @"\.(zip|7z)$", page!, known?.Repo == repo ? known.Tag : null) : null;
    }

    private static bool IsNewer(AddonRow row, Release newest) => row.Choice?.Refused != newest.Version && row.Choice?.Release is { } installed
        ? installed != newest.Version
        : row.Choice?.Refused != newest.Version && Versions.Newer(row.Addon.Version, newest.Version) == true;

    public int UpdateCount => Addons.Count(r => r.HasUpdate);

    /// <summary>Looks up mods that come from GitHub. Other sites have no list Feather may read, so those keep a link to their page.</summary>
    public async Task CheckUpdates(bool tell = false)
    {
        var rows = Addons.Where(r => r.Choice?.SkipsUpdates != true && SourceOf(r) is not null).ToList();
        string? problem = null;
        foreach (var row in rows)
        {
            var (repo, asset, _, tag) = SourceOf(row)!.Value;
            try
            {
                var answer = await _github.Release(repo, tag, keep: tell ? TimeSpan.FromMinutes(10) : null);
                if (answer.Problem is not null) problem = answer.Problem; // What's shown is from an earlier look.
                if (GitHub.Find(repo, asset, answer.Json) is not { } newest) continue;
                _newest[row.Addon.Id] = newest;
                row.Found(newest, IsNewer(row, newest));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                problem = Explain(e);
            }
        }
        foreach (var row in Addons.Except(rows).Where(r => r.Newest is not null)) row.Found(null, false);
        CountFilters();
        Raise(nameof(UpdateCount));
        Raise(nameof(UpdateLabel));
        if (!tell) return;
        if (problem is not null) Say(problem, failed: true);
        else if (rows.Count == 0) Say("None of your mods come from GitHub, so there's nothing Feather can check by itself. Open a mod's page to look.");
        else if (UpdateCount > 0) Say($"{Count(UpdateCount, "mod has", "mods have")} a newer version.", "Show", () => { Kind = Kinds[0]; Filter = Filters[4]; });
        else Say($"Checked {Count(rows.Count, "mod", "mods")}. Everything is up to date.");
    }

    public Task UpdateMod(AddonRow row) => SourceOf(row) is var (repo, asset, page, tag) ? InstallFromGitHub(row.Title, repo, asset, page, tag) : Task.CompletedTask;

    /// <summary>Downloads a mod from its project's own releases, checks it, and files it in the library.</summary>
    private async Task InstallFromGitHub(string name, string repo, string asset, string page, string? tag = null, Action<double>? progress = null)
    {
        var job = Begin($"Downloading {name}");
        using var cancel = new CancellationTokenSource();
        job.ActionLabel = "Cancel";
        job.Action = cancel.Cancel;
        string? file = null;
        try
        {
            var release = GitHub.Find(repo, asset, await _github.ReleaseJson(repo, tag, cancel.Token)) ?? throw new InvalidDataException($"The newest {name} release has no file Feather can install. Open its page to look.");
            var folder = Path.Combine(_env.Data, "downloads", "mods");
            Directory.CreateDirectory(folder);
            file = Path.Combine(folder, Path.GetFileName(release.File));
            await GitHub.Download(release, file, new Progress<double>(p => { if (job.ActionLabel is not null) { job.Progress = p; progress?.Invoke(p); } }), cancel.Token);
            (job.ActionLabel, job.Action) = (null, null);
            progress?.Invoke(-1);
            foreach (var id in await Install(file, job)) Remember(id, c => (c.Page, c.Release, c.Asset) = (page, release.Version, GitHub.PatternFor(release.File)));
            _state.Save(_env);
            await CheckUpdates();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Jobs.Remove(job);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            (job.ActionLabel, job.Action) = (null, null);
            Fail(job, Explain(e));
        }
        finally
        {
            try { if (file is not null) File.Delete(file); }
            catch (Exception busy) when (busy is IOException or UnauthorizedAccessException) { /* A virus scanner may still hold it. It's only a spare copy. */ }
        }
    }

    // --- Recommended ---

    public ObservableCollection<PickRow> Essentials { get; } = [];
    /// <summary>The one or two shown large, because their makers have a picture that can take it.</summary>
    public ObservableCollection<PickRow> Leads { get; } = [];
    /// <summary>The rest of the essentials.</summary>
    public ObservableCollection<PickRow> Others { get; } = [];
    public ObservableCollection<PickRow> LivePicks { get; } = [];
    public string? PicksProblem { get; private set => Set(ref field, value); }
    public bool LoadingPicks { get; private set => Set(ref field, value); }
    /// <summary>The recommended mods are on their way, and there's nothing to show in their place yet.</summary>
    public bool PlacingPicks { get; private set => Set(ref field, value); }
    private DateOnly _picksFor;
    private int _shuffle;
    private HashSet<string> _toolsHere = [];

    public bool Has(Pick pick) => pick.Tool is { } tool ? _toolsHere.Contains(tool)
        : Addons.Any(r => r.Addon.Id == pick.Package || pick.Package is null && pick.Repo is { } repo && string.Equals(GitHub.RepoOf(r.Page), repo, StringComparison.OrdinalIgnoreCase));

    /// <summary>Fills the recommended page. The list changes every day, and each time it's refreshed.</summary>
    public async Task LoadPicks(bool again = false)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (LoadingPicks) return;
        if (!again && _picksFor == today && LivePicks.Count > 0)
        {
            foreach (var row in Essentials.Concat(LivePicks)) row.Refresh();
            return;
        }
        LoadingPicks = true;
        PicksProblem = null;
        _picksFor = today;
        if (again) _shuffle++;
        _toolsHere = [.. (await Task.Run(_tools.Installed)).Keys];
        // What you don't have yet comes first, and the rest takes turns.
        var turn = today.DayNumber + _shuffle;
        Essentials.Clear();
        foreach (var (pick, _) in Picks.Essentials.Select((p, i) => (p, At: (i + turn) % Picks.Essentials.Length)).OrderBy(p => Has(p.p)).ThenBy(p => p.At)) Essentials.Add(new PickRow(pick, this));
        // The pictures decide which ones go large. They're on this PC after the first time, so that takes a moment at most.
        var pictures = Task.WhenAll(Essentials.Select(LoadPicture));
        PlacingPicks = Essentials.Count > 0 && Others.Count == 0;
        await Task.WhenAny(pictures, Task.Delay(Leads.Count == 0 ? 2500 : 600));
        await PlaceLeads();
        PlacingPicks = false;
        if (!pictures.IsCompleted) _ = Late();
        Raise(nameof(HomePicks));
        try
        {
            var live = await Task.Run(() => _picks.Live(today, _shuffle));
            LivePicks.Clear();
            if (live.Limited is not null) PicksProblem = $"{live.Limited} Until then, some of these only open their page.";
            foreach (var pick in live.Picks) LivePicks.Add(new PickRow(pick, this));
            foreach (var row in LivePicks) _ = LoadPicture(row);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            PicksProblem = e is System.Text.Json.JsonException ? "GitHub sent an answer Feather can't read. Try again later." : Explain(e);
        }
        LoadingPicks = false;

        async Task Late()
        {
            await pictures;
            if (Leads.Count == 0) await PlaceLeads();
        }
    }

    private async Task PlaceLeads()
    {
        var leads = Essentials.Where(r => r.IsSharp).OrderBy(r => r.IsHere).Take(2).ToList();
        foreach (var row in leads) row.Large ??= await Task.Run(() => Pictures.Read(row.Own!.Picture!, 1600));
        Leads.Clear();
        Others.Clear();
        foreach (var row in leads) Leads.Add(row);
        foreach (var row in Essentials.Except(leads)) Others.Add(row);
    }

    private static bool IsGoodPicture(string file) => Pictures.SizeOf(file) is { Width: >= 320, Height: >= 160 } size && size.Width >= size.Height * 0.9 && size.Width <= size.Height * 3.4 && Pictures.Read(file, 64) is not null;

    private async Task LoadPicture(PickRow row)
    {
        // Small pictures are usually logos or buttons, so look on for a real one.
        row.Own = await Task.Run(() => _picks.Look(row.Pick, IsGoodPicture));
        if (row.Own.Picture is not { } file) return;
        row.Picture = await Task.Run(() => Pictures.Read(file, 640));
        row.IsSharp = row.Pick.Tool is null && IsPhoto(row.Picture) && await Task.Run(() => Pictures.SizeOf(file)) is { Width: >= 1100 };
    }

    public async Task InstallPick(PickRow row)
    {
        if (!row.CanInstall) return;
        (row.Progress, row.IsBusy) = (-1, true);
        if (row.Pick.Tool is { } id)
        {
            await LoadTools();
            var tool = ToolRows.First(t => t.Tool.Id == id);
            void Follow(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => row.Progress = tool.Progress;
            tool.PropertyChanged += Follow;
            await InstallTool(tool);
            tool.PropertyChanged -= Follow;
            _toolsHere = [.. (await Task.Run(_tools.Installed)).Keys];
        }
        else
        {
            await InstallFromGitHub(row.Name, row.Pick.Repo!, row.Pick.Asset!, row.Pick.Page, row.Pick.Tag, p => row.Progress = p);
        }
        row.IsDone = row.IsHere;
        row.IsBusy = false;
        if (!row.IsDone) return;
        await Task.Delay(1500);
        row.IsDone = false;
    }

    /// <summary>Asks the Get mods page to open an address.</summary>
    public event Action<string>? PageWanted;
    public void OpenPage(string url)
    {
        Screen = Screen.Browse;
        PageWanted?.Invoke(url);
    }

    // --- Downloads from Get mods ---

    public string DownloadFolder => _state.DownloadFolder is { } chosen && Directory.Exists(chosen) ? chosen : _env.Downloads;

    /// <summary>File finished downloads in the library and delete the archive.</summary>
    public bool OrganisesDownloads
    {
        get => _state.OrganisesDownloads;
        set
        {
            _state.OrganisesDownloads = value;
            _state.Save(_env);
            Raise(nameof(OrganisesDownloads));
        }
    }

    public Task UseDownloadFolder(string folder) => Try(() =>
    {
        if (_install is not null && (Paths.Same(folder, _install.Community) || Paths.Inside(_install.Community, folder)))
            throw new IOException("Downloads can't go in Community, because the sim reads everything there. Pick another folder.");
        _state.DownloadFolder = Paths.Same(folder, _env.Downloads) ? null : folder;
        _state.Save(_env);
        Raise(nameof(DownloadFolder));
        return Task.CompletedTask;
    });

    /// <summary>Takes over when a file from Get mods has arrived in the download folder.</summary>
    public async Task Downloaded(string file, JobRow job, string? page)
    {
        var name = Path.GetFileName(file);
        var place = Path.GetFileName(DownloadFolder) is { Length: > 0 } folder ? folder : DownloadFolder;
        if (!Installer.IsArchive(file))
        {
            Finish(job, $"Saved {name} in {place}.", "Show", () => Reveal(file));
            return;
        }
        if (!OrganisesDownloads)
        {
            Finish(job, $"Saved {name} in {place}.", "Add to library", () => _ = InstallFrom(page, file, null));
            return;
        }
        await InstallFrom(page, file, job);
        if (job.State == JobState.Done)
        {
            try { File.Delete(file); }
            catch (Exception busy) when (busy is IOException or UnauthorizedAccessException) { /* A virus scanner may still hold it. It's only a spare copy. */ }
        }
        else if (job.State == JobState.Failed)
        {
            job.ActionLabel = "Show file";
            job.Action = () => Reveal(file);
        }
        else
        {
            Say($"{name} is still in {place}.", "Show", () => Reveal(file)); // Nothing was picked from it.
        }
    }

    private async Task InstallFrom(string? page, string file, JobRow? job)
    {
        var ids = await Install(file, job);
        if (page is null || ids.Count == 0) return;
        foreach (var id in ids) Remember(id, c => c.Page = page);
        _state.Save(_env);
        foreach (var row in Addons.Where(r => ids.Contains(r.Addon.Id))) row.Update(row.Addon);
    }

    // --- Ads on the mod sites ---

    public bool BlocksAds
    {
        get => _state.BlocksAds;
        set
        {
            _state.BlocksAds = value;
            _state.Save(_env);
            Raise();
        }
    }

    public IReadOnlyList<string> AdsAllowedOn => [.. _state.AdsAllowedOn];
    public bool BlocksAdsOn(string site) => _state.BlocksAds && !_state.AdsAllowedOn.Contains(site, StringComparer.OrdinalIgnoreCase);

    public void BlockAdsOn(string site, bool block)
    {
        _state.AdsAllowedOn.RemoveAll(s => s.Equals(site, StringComparison.OrdinalIgnoreCase));
        if (!block) _state.AdsAllowedOn.Add(site);
        if (block) _state.BlocksAds = true;
        _state.Save(_env);
        Raise(nameof(AdsAllowedOn));
        Raise(nameof(BlocksAds));
    }

    // --- Presets ---

    public ObservableCollection<Preset> Presets { get; } = [];
    public Preset? ActivePreset
    {
        get => Presets.FirstOrDefault(p => p.Id == _state.ActivePreset);
        set { if (value is not null && value.Id != _state.ActivePreset) _ = Apply(value); }
    }

    private void ReloadPresets()
    {
        Presets.Clear();
        foreach (var preset in _state.Presets) Presets.Add(preset);
        RebuildTiles();
        Raise(nameof(ActivePreset));
    }

    /// <summary>The home screen's picture tiles: one for each preset, then one to make another.</summary>
    public ObservableCollection<PresetTile> PresetTiles { get; } = [];

    private void RebuildTiles()
    {
        var rows = Addons.GroupBy(r => r.Addon.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // A preset's cover favours mods the other presets don't have, so covers differ.
        int Shared(AddonRow row) => _state.Presets.Count(p => p.Addons.Contains(row.Addon.Id, StringComparer.OrdinalIgnoreCase));
        List<AddonRow> Covers(IEnumerable<AddonRow> from) => [.. from.Where(r => PictureFor(r.Addon) is not null).OrderBy(Shared).ThenBy(r => r.Addon.Kind).ThenBy(r => r.Title).Take(3)];

        PresetTiles.Clear();
        _heroRow = (ActivePreset is { } now ? Covers(now.Addons.Select(id => rows.GetValueOrDefault(id)).OfType<AddonRow>()) : Covers(Addons.Where(r => r.IsOn && !r.IsBroken))).FirstOrDefault();
        ShowHero();
        if (!HasSim) return;
        foreach (var preset in _state.Presets)
        {
            var members = preset.Addons.Select(id => rows.GetValueOrDefault(id)).OfType<AddonRow>().ToList();
            PresetTiles.Add(new PresetTile(TileKind.Preset, preset, preset.Name, About(preset, members.Count), Covers(members), preset.Id == _state.ActivePreset));
        }
        var on = Addons.Where(r => r.IsOn && !r.IsBroken).ToList();
        if (Addons.Count == 0) PresetTiles.Add(new PresetTile(TileKind.Browse, null, "Find your first mod", "Installs with one click", [], false));
        PresetTiles.Add(new PresetTile(TileKind.Save, null, "New preset", on.Count > 0 ? $"From the {Count(on.Count, "mod", "mods")} on now" : "Graphics and tools", [], false));
    }

    public void OpenTile(PresetTile tile)
    {
        if (tile.Preset is { } preset) ActivePreset = preset;
        else if (tile.Kind == TileKind.Save) _ = EditPreset(null);
        else Screen = tile.Kind == TileKind.Browse ? Screen.Browse : Screen.Library;
    }

    internal Task Apply(Preset preset, bool quiet = false) => Try(async () =>
    {
        var (before, was) = (OnNow(), _state.ActivePreset);
        try
        {
            var missing = await Locked(() => _library!.Apply(preset, _library.Scan()));
            _state.ActivePreset = preset.Id;
            AimFor(preset);
            CanGoBack("Put your mods back the way they were.", async () => { await OnlyOn(before); _state.ActivePreset = was; });
            if (!quiet || missing.Count > 0) Say(missing.Count == 0 ? $"Switched to {preset.Name}." : $"Switched to {preset.Name}. {Count(missing.Count, "mod in it is", "mods in it are")} no longer installed.", "Undo", () => _ = GoBack());
        }
        finally
        {
            _state.Save(_env);
            await Rescan();
            Raise(nameof(ActivePreset));
        }
        NoteRunning();
    });

    public async Task DeletePreset(Preset preset)
    {
        if (!await Ask(new ConfirmSheet($"Delete the {preset.Name} preset?", "Your mods stay as they are.", "Delete", "Keep"))) return;
        _state.Presets.Remove(preset);
        if (_state.ActivePreset == preset.Id) _state.ActivePreset = null;
        _state.Save(_env);
        ReloadPresets();
    }

    // --- Pictures ---

    private string PictureFolder => Path.Combine(_env.Data, "pictures", "mods");

    /// <summary>The picture someone chose, else the one that came with the mod.</summary>
    public string? PictureFor(Addon addon) =>
        _state.Pictures.TryGetValue(addon.Id, out var name) && Path.Combine(PictureFolder, Path.GetFileName(name)) is var chosen && File.Exists(chosen) ? chosen : addon.Thumb;

    public bool HasOwnPicture(Addon addon) => _state.Pictures.ContainsKey(addon.Id);

    public Task SetPicture(AddonRow row, string? source) => Try(async () =>
    {
        var old = _state.Pictures.GetValueOrDefault(row.Addon.Id);
        if (source is null)
        {
            _state.Pictures.Remove(row.Addon.Id);
        }
        else
        {
            if (await Task.Run(() => Pictures.Read(source, 64)) is null) throw new InvalidDataException($"{Path.GetFileName(source)} isn't a picture Feather can open. Use a JPG or PNG.");
            // A new name each time, so the old picture is never shown from memory.
            var name = $"{row.Addon.Id}-{DateTime.Now:yyyyMMddHHmmss}{Path.GetExtension(source).ToLowerInvariant()}";
            Directory.CreateDirectory(PictureFolder);
            await Task.Run(() => File.Copy(source, Path.Combine(PictureFolder, name), overwrite: true));
            _state.Pictures[row.Addon.Id] = name;
        }
        _state.Save(_env);
        if (old is not null) File.Delete(Path.Combine(PictureFolder, Path.GetFileName(old)));
        row.Update(row.Addon);
        RebuildTiles();
    });

    // --- Tuning ---

    public ObservableCollection<TuneItem> TuneItems { get; } = [];
    public int GoalIndex
    {
        get => (int)_state.Goal;
        set
        {
            if (value < 0 || value == (int)_state.Goal) return;
            _state.Goal = (Goal)value;
            _state.OwnChoices.Clear();
            _state.Save(_env);
            Raise();
            LoadTuning();
        }
    }
    public int ChangeCount => TuneItems.Count(i => i.WillChange);
    public bool CanApply => ChangeCount > 0;
    public string ApplyLabel => ChangeCount == 0 ? "Nothing to change" : ChangeCount == 1 ? "Apply 1 change" : $"Apply {ChangeCount} changes";
    public bool KeepOwnSettings
    {
        get => _state.KeepOwnSettings;
        set
        {
            _state.KeepOwnSettings = value;
            _state.Save(_env);
            Raise();
            RaiseChecks();
        }
    }

    /// <summary>The goals, then "keep mine", as one choice for the settings list.</summary>
    public int GraphicsIndex
    {
        get => KeepOwnSettings ? 3 : GoalIndex;
        set
        {
            if (value < 0) return;
            KeepOwnSettings = value == 3;
            if (value < 3) GoalIndex = value;
            Raise();
        }
    }

    // --- Feather's own settings ---

    public int LookIndex
    {
        get => (int)_state.Look;
        set
        {
            if (value < 0 || value == (int)_state.Look) return;
            _state.Look = (Look)value;
            _state.Save(_env);
            Raise();
            App.UseLook(_state.Look);
        }
    }

    public bool ChecksUpdates
    {
        get => _state.ChecksUpdates;
        set
        {
            _state.ChecksUpdates = value;
            _state.Save(_env);
            Raise();
            if (value) _ = CheckUpdates();
        }
    }

    public bool SortsMods
    {
        get => _state.SortsMods;
        set
        {
            _state.SortsMods = value;
            _state.Save(_env);
            Raise();
        }
    }

    public string CommunityLine => HasSim ? CommunityPath : "Flight Simulator 2024 isn't on this PC yet. Feather looks again each time it starts.";
    public string CommunityButton => HasSim ? "Change" : "Choose";
    public string NoSimTitle => HasSim ? "The sim's settings aren't where they usually are" : "Flight Simulator 2024 isn't on this PC";
    public string NoSimText => HasSim ? "Your mods work, but Feather needs the sim's settings file for graphics. Start the sim once, then look again, or choose the file named UserCfg.opt yourself."
        : "Feather looked for the Steam, Microsoft Store and Xbox app versions. If you just installed it, start the sim once, then look again.";
    public string NoSimButton => HasSim ? "Choose UserCfg.opt" : "Choose the Community folder";
    public bool NeedsSetup => !_state.IsSetUp;

    /// <summary>Saves the first-start choices. The folders are only made when the setup was finished, not skipped.</summary>
    public Task FinishSetup(bool kept) => Try(async () =>
    {
        _state.IsSetUp = true;
        if (kept)
        {
            // The sim's own place can change later, so hold on to the folder that was agreed to here.
            _state.LibraryPath ??= _library!.Root;
            await Locked(_library!.MakeFolders);
        }
        _state.Save(_env);
    });

    /// <summary>Sorts mods that are already in the library into the folders.</summary>
    public Task SortNow() => Try(async () =>
    {
        SortsMods = true;
        var moved = await Locked(() => { _library!.MakeFolders(); return _library.Sort(_library.Scan()); });
        await Rescan();
        Say(moved == 0 ? "Every mod is already in the right folder." : $"Sorted {Count(moved, "mod", "mods")} into folders.");
    });

    public string WindowsNote =>
        !Hardware.GameMode ? "Game Mode is off in Windows. Turning it on keeps background work away from the sim."
        : Hardware.Hags == false ? "Hardware-accelerated GPU scheduling is off in Windows. Frame generation needs it."
        : "";

    private void LoadTuning()
    {
        if (_tuner is null)
        {
            TuneItems.Clear();
            TuneChanged();
            return;
        }
        var plan = _tuner.Plan(Hardware, _state.Goal);
        TuneItems.Clear();
        foreach (var row in plan.Rows.OrderByDescending(r => r.Changed))
            TuneItems.Add(new TuneItem(row, _state.OwnChoices.GetValueOrDefault(row.Setting.Id, row.Recommended), TuneChanged));
        TuneChanged();
    }

    private void TuneChanged()
    {
        Raise(nameof(ChangeCount));
        Raise(nameof(CanApply));
        Raise(nameof(ApplyLabel));
        RaiseChecks();
    }

    public Task ApplyTuning() => Try(async () =>
    {
        var values = TuneItems.Where(i => i.WillChange).ToDictionary(i => i.Row.Setting.Id, i => i.Chosen!.Value);
        if (values.Count == 0) return;
        await Locked(() => _tuner!.Apply(values));
        foreach (var item in TuneItems)
        {
            if (item.IsOwn) _state.OwnChoices[item.Row.Setting.Id] = item.Chosen!.Value;
            else _state.OwnChoices.Remove(item.Row.Setting.Id);
        }
        _state.KeepOwnSettings = false;
        _state.Save(_env);
        LoadTuning();
        Raise(nameof(KeepOwnSettings));
        Say($"Applied {Count(values.Count, "change", "changes")}. Your old settings are backed up.", "Undo", () => _ = UndoTuning());
    });

    private Task UndoTuning() => Try(async () =>
    {
        await Locked(() => _tuner!.Restore(_tuner.Backups()[0]));
        LoadTuning();
        Say("Put your old settings back.");
    });

    public async Task RestoreBackup()
    {
        var backups = _tuner?.Backups() ?? [];
        if (backups.Count == 0)
        {
            Say("No backups yet. Feather makes one every time it changes your settings.");
            return;
        }
        var sheet = new BackupsSheet(backups);
        if (!await Ask(sheet) || sheet.Chosen is not { } chosen) return;
        await Try(async () =>
        {
            await Locked(() => _tuner!.Restore(chosen));
            LoadTuning();
            Say($"Restored your settings from {chosen.At:d MMMM, HH:mm}.");
        });
    }

    // --- Cleaning ---

    public ObservableCollection<CleanRow> CleanRows { get; } = [];
    public long CleanBytes => CleanRows.Sum(r => r.Bytes);
    public bool CanClean => CleanBytes > 0 && !Cleaning;
    public bool Cleaning { get; private set { if (Set(ref field, value)) Raise(nameof(CanClean)); } }
    public string CleanLabel => CleanBytes == 0 ? "Nothing chosen" : $"Clear {Files.Size(CleanBytes)}";
    public bool NothingToClean => CleanRows.Count == 0;

    private Task ScanCaches() => Try(async () =>
    {
        var items = await Locked(_cleaner.Scan);
        var largest = Math.Max(1, items.Count == 0 ? 1 : items.Max(i => i.Total));
        CleanRows.Clear();
        foreach (var item in items) CleanRows.Add(new CleanRow(item, item.Total / (double)largest, CleanChanged));
        CleanChanged();
    });

    private void CleanChanged()
    {
        Raise(nameof(CleanBytes));
        Raise(nameof(CanClean));
        Raise(nameof(CleanLabel));
        Raise(nameof(NothingToClean));
        RaiseChecks();
    }

    public Task Clean() => Try(async () =>
    {
        Cleaning = true;
        try
        {
            long freed = 0;
            var skipped = 0;
            foreach (var row in CleanRows.Where(r => r.Bytes > 0).ToList())
            {
                var result = await Locked(() => _cleaner.Clean(row.Item.Id, row.ScopeValue));
                freed += result.Freed;
                skipped += result.Skipped;
                // Let the bar drain before the row is measured again.
                row.Share *= 1 - result.Freed / (double)Math.Max(1, row.Item.Total);
                if (Motion.Enabled) await Task.Delay(320);
            }
            await ScanCaches();
            Say(skipped == 0 ? $"Cleared {Files.Size(freed)}." : $"Cleared {Files.Size(freed)}. {Count(skipped, "file was", "files were")} in use and left alone.");
        }
        finally
        {
            Cleaning = false;
        }
    });

    // --- Tools ---

    public ObservableCollection<ToolRow> ToolRows { get; } = [];
    /// <summary>Said once for the whole screen when GitHub can't be reached.</summary>
    public string? ToolsProblem { get; private set => Set(ref field, value); }
    public IReadOnlyList<GroupRow> ToolGroups { get; }
    public GroupRow Group { get; set { if (value is not null && Set(ref field, value)) ToolView.Refresh(); } }
    public ICollectionView ToolView { get; }

    public async Task LoadTools()
    {
        ToolsProblem = null;
        if (ToolRows.Count == 0)
        {
            foreach (var (tool, reason) in Tools.Catalog.Select(t => (t, t.Suggest(Hardware))).OrderByDescending(t => t.Item2 is not null))
                ToolRows.Add(new ToolRow(tool, reason, this));
            foreach (var (id, linked) in _state.LinkedTools) ToolRows.Add(new ToolRow(Tools.ToolFor(id, linked), null, this));
            foreach (var (id, own) in _state.Tools.Where(t => t.Value.Path is not null && !IsStudio(t.Key))) ToolRows.Add(OwnRow(id, own));
        }
        await FindInstalled();
        foreach (var row in ToolRows.Where(r => r.Picture is null).ToList()) _ = LoadPicture(row);
        await Task.WhenAll(ToolRows.Where(r => r.Newest is null && !r.IsOwn).ToList().Select(async row =>
        {
            try
            {
                row.Newest = await _tools.Latest(row.Tool);
                row.Error = null;
            }
            catch (InvalidDataException e)
            {
                // A linked project may only have early versions, and the one that was picked still works.
                row.Error = row.IsLinked ? null : Explain(e);
            }
            catch (Exception e) when (e is IOException or System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                ToolsProblem = Explain(e);
            }
        }));
    }

    private async Task FindInstalled()
    {
        if (await Task.Run(_tools.Recognise))
        {
            _state.Save(_env);
            foreach (var row in ToolRows.Where(r => r.IsLinked && _state.LinkedTools.ContainsKey(r.Tool.Id))) row.Tool = Tools.ToolFor(row.Tool.Id, _state.LinkedTools[row.Tool.Id]);
        }
        var installed = await Task.Run(_tools.Installed);
        foreach (var row in ToolRows)
        {
            var before = row.Installed?.Program;
            row.Installed = row.IsOwn ? OwnProgram(row.Tool) : installed.GetValueOrDefault(row.Tool.Id);
            if (row.IsLinked && row.Installed?.Program is { } program && program != before) _ = LoadPicture(row);
        }
        foreach (var group in ToolGroups) group.Count = ToolRows.Count(group.Match);
        ToolView.Refresh();
    }

    private ToolRow OwnRow(string id, ToolChoice own) => new(new Tool(id, own.Name ?? id, "", ToolGroup.Own, own.Path!, "", ToolKind.Own, "", "", _ => null, own.Path), null, this);
    private static InstalledTool? OwnProgram(Tool tool) => File.Exists(tool.Program) ? new InstalledTool("", tool.Program, null) : null;

    private async Task LoadPicture(ToolRow row)
    {
        if (row.IsOwn) row.Picture = Pictures.IconOf(row.Tool.Program!);
        else if (row.IsLinked && row.Installed?.Program is { } program && Pictures.IconOf(program) is { } icon) row.Picture = icon;
        // The picture of a person isn't one of their program.
        else if (row.IsLinked && !_state.LinkedTools[row.Tool.Id].Team) return;
        else if (await _tools.Picture(row.Tool) is { } file) row.Picture = await Task.Run(() => Pictures.Read(file, 160));
    }

    /// <summary>The main button: installs, updates or opens a tool, whichever it needs.</summary>
    public async Task UseTool(ToolRow row)
    {
        if (row is { IsInstalled: true, HasUpdate: false, Installed.Program: { } program }) await Try(() => { Companions.Start(program); return Task.CompletedTask; });
        else if (!row.IsOwn) await InstallTool(row);
    }

    public async Task InstallTool(ToolRow row)
    {
        if (row.IsLinked)
        {
            await Try(async () => { if (await InstallLinked(row, row.Newest ?? await _tools.Latest(row.Tool))) _state.Save(_env); });
            await FindInstalled();
            return;
        }
        row.Busy = true;
        row.Progress = 0;
        await Try(async () =>
        {
            await _tools.Install(row.Tool, new Progress<double>(p => row.Progress = p));
            Say(row.Tool.Kind == ToolKind.Portable ? $"{row.Name} is ready." : $"The {row.Name} installer is open. Follow its steps to finish.");
        });
        row.Busy = false;
        await FindInstalled();
    }

    public async Task RemoveTool(ToolRow row)
    {
        if (row.IsOwn || row.IsLinked && !row.IsInstalled)
        {
            _state.Tools.Remove(row.Tool.Id);
            _state.LinkedTools.Remove(row.Tool.Id);
            _state.Save(_env);
            ToolRows.Remove(row);
            await FindInstalled();
            Say(row.IsOwn ? $"Took {row.Name} off the list. The program itself is still on your PC." : $"Took {row.Name} off the list.");
            return;
        }
        if (row.Installed is not { } installed) return;
        var portable = row.Tool.Kind == ToolKind.Portable;
        if (!await Ask(new ConfirmSheet($"Uninstall {row.Name}?", portable ? "Its files go to the Recycle Bin, so you can get them back." : "This opens its own uninstaller, which asks you what to do.", "Uninstall", "Keep"))) return;
        await Try(async () =>
        {
            await Task.Run(() => _tools.Uninstall(row.Tool, installed));
            if (portable) Say($"Uninstalled {row.Name}.");
        });
        await FindInstalled();
    }

    /// <summary>Adds any program to the list, so it can follow the sim too.</summary>
    public async Task AddTool(string program)
    {
        var known = _state.Tools.Values.Any(t => t.Path is not null && Paths.Same(t.Path, program));
        if (known)
        {
            Say($"{Path.GetFileNameWithoutExtension(program)} is already on the list.");
            return;
        }
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(program);
        var own = new ToolChoice { Path = program, Name = info.FileDescription is { Length: > 0 } name ? name.Trim() : Path.GetFileNameWithoutExtension(program), Starts = true, Closes = true };
        var id = "own-" + Guid.NewGuid().ToString("N")[..8];
        _state.Tools[id] = own;
        _state.Save(_env);
        var row = OwnRow(id, own);
        ToolRows.Add(row);
        _ = LoadPicture(row);
        await FindInstalled();
        Say($"Added {own.Name}. It now opens and closes with the sim.");
    }

    // --- Tools that follow the sim ---

    public ToolChoice? Follows(ToolRow row) => _state.Tools.GetValueOrDefault(row.Tool.Id);

    public void Follow(ToolRow row, Action<ToolChoice> change)
    {
        if (!_state.Tools.TryGetValue(row.Tool.Id, out var choice)) _state.Tools[row.Tool.Id] = choice = new ToolChoice();
        change(choice);
        _state.Save(_env);
    }

    /// <summary>Called every few seconds. Tools move only when the sim starts or ends while Feather is watching.</summary>
    internal void SimSeen(bool running)
    {
        var before = _simWasRunning;
        _simWasRunning = running;
        SimRunning = running;
        if (before == running) return;
        if (running) SimStarted();
        else if (before is not null) _ = SimEnded();
        // Tools only follow a start that Feather saw, so nothing opens twice.
        if (before is not null) _ = running ? OpenCompanions() : CloseCompanions();
    }

    private async Task<List<(string Name, string Program)>> Followers(Func<ToolChoice, bool> wanted)
    {
        // What always follows the sim, and what belongs to the preset being flown.
        var chosen = _state.Tools.Where(t => wanted(t.Value)).Select(t => t.Key).Union(ActivePreset?.Tools ?? []).ToList();
        if (chosen.Count == 0) return [];
        var installed = await Task.Run(_tools.Installed);
        return [.. chosen.Select(id => (Name: NameOf(id), Program: ProgramOf(id, installed))).Where(t => File.Exists(t.Program)).Select(t => (t.Name, t.Program!)).DistinctBy(t => t.Item2, StringComparer.OrdinalIgnoreCase)];
    }

    private Task OpenCompanions() => Try(async () =>
    {
        var tools = await Followers(t => t.Starts);
        foreach (var (_, program) in tools) await Task.Run(() => Companions.Start(program));
        if (tools.Count > 0) Say($"The sim started, so Feather opened {List(tools.Select(t => t.Name))}.");
    });

    private Task CloseCompanions() => Try(async () =>
    {
        var tools = (await Followers(t => t.Closes)).Where(t => Companions.IsRunning(t.Program)).ToList();
        var closed = await Task.WhenAll(tools.Select(t => Companions.Close(t.Program, TimeSpan.FromSeconds(15))));
        var done = tools.Where((_, i) => closed[i]).Select(t => t.Name).ToList();
        var left = tools.Where((_, i) => !closed[i]).ToList();
        if (left.Count > 0) Say($"{List(left.Select(t => t.Name))} didn't close. Check if {(left.Count == 1 ? "it's" : "they're")} asking you something, or end {(left.Count == 1 ? "it" : "them")} now without saving.", "End now", () => _ = Try(() => Task.Run(() => left.ForEach(t => Companions.End(t.Program)))));
        else if (done.Count > 0) Say($"The sim ended, so Feather closed {List(done)}.");
    });

    private string NameOf(string id) => StudioRows.FirstOrDefault(s => s.Id == id)?.Studio.AppName ?? _state.Tools.GetValueOrDefault(id)?.Name ?? Tools.Catalog.FirstOrDefault(c => c.Id == id)?.Name ?? id;
    private string? ProgramOf(string id, Dictionary<string, InstalledTool> installed) => StudioRows.FirstOrDefault(s => s.Id == id) is { } studio ? studio.Program : _state.Tools.GetValueOrDefault(id)?.Path ?? installed.GetValueOrDefault(id)?.Program;

    internal static string List(IEnumerable<string> names) => names.ToList() switch { [var one] => one, var all => $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}" };

    // --- Before a flight ---

    private int ToRepair => Addons.Count(r => r.CanFix);
    private int Lacking => Addons.Count(r => r.Addon.Problems.Any(p => p.Kind == ProblemKind.NeedsMissing));
    private int Clashes => Addons.Count(r => r.Addon.Problems.Any(p => p.Kind == ProblemKind.Conflict));
    private int Damaged => Addons.Count(r => r.IsOn && r.Addon.Problems.Any(p => p.Kind is ProblemKind.NoLayout or ProblemKind.BadManifest));
    private long OldShaders => CleanRows.Where(r => r.Item.Suggested).Sum(r => r.Item.Old);
    private int SettingsToTune => _state.KeepOwnSettings ? 0 : ChangeCount;

    public bool[] Fixable => [ToRepair > 0, SettingsToTune > 0, OldShaders > 0];

    /// <summary>The three checks on the home screen, in the order Get ready works through them.</summary>
    public CheckRow[] Checks { get; } = [new("Mods", Screen.Library), new("Graphics", Screen.Tune), new("Caches", Screen.Clean)];

    public string Headline
    {
        get
        {
            if (!HasSim) return "Flight Simulator 2024 isn't on this PC";
            if (SimRunning) return "You're flying";
            // What Feather can't fix by itself, such as two mods that clash, still counts as something to look at.
            var work = Checks.Count(c => !c.IsDone);
            if (!Fixable.Any(f => f)) return work switch { 0 => "Ready to fly", 1 => "Ready, with one thing to check", _ => "Ready, with a few things to check" };
            return work switch
            {
                1 => "One thing before you fly",
                2 => "Two things before you fly",
                _ => "Three things before you fly",
            };
        }
    }

    public string AddonsText
    {
        get
        {
            var on = Addons.Count(r => r.IsOn && !r.IsBroken);
            var notes = new List<string>();
            if (ToRepair > 0) notes.Add($"{Count(ToRepair, "needs", "need")} a quick fix");
            if (Clashes > 0) notes.Add($"{Clashes}\u00A0clash");
            if (Damaged > 0) notes.Add(Count(Damaged, "is damaged", "are damaged"));
            if (Lacking > 0) notes.Add($"{Count(Lacking, "needs", "need")} another mod");
            return Addons.Count == 0 ? "None yet" : notes.Count == 0 ? $"{on} on, all healthy" : $"{on} on, {string.Join(", ", notes)}";
        }
    }

    public string SettingsText => HasSim && !HasSettings ? "The sim's settings file wasn't found" : SettingsToTune > 0 ? $"{Count(SettingsToTune, "change", "changes")} would suit your {Hardware.Gpu}"
        : _state.KeepOwnSettings ? "Using your own" : $"Tuned for your {Hardware.Gpu}";

    public string CacheText => OldShaders > 0 ? $"{Files.Size(OldShaders)} of old shader files" : "Nothing old to clear";
    public bool NeedsReady => HasSim && !SimRunning && Fixable.Any(f => f);

    public bool GettingReady { get; private set { if (Set(ref field, value)) RaiseChecks(); } }
    public bool CanGo => HasSim && !SimRunning && !GettingReady;
    public bool CanSkip => CanGo && NeedsReady;
    public string GoLabel => SimRunning ? "Sim is running" : GettingReady ? "Getting ready" : NeedsReady ? "Get ready" : "Fly";

    private void RaiseChecks()
    {
        (Checks[0].IsDone, Checks[0].Text) = (ToRepair + Clashes + Damaged + Lacking == 0, AddonsText);
        (Checks[1].IsDone, Checks[1].Text) = (HasSettings && SettingsToTune == 0, SettingsText);
        (Checks[2].IsDone, Checks[2].Text) = (OldShaders == 0, CacheText);
        foreach (var name in new[] { nameof(Headline), nameof(NeedsReady), nameof(CanGo), nameof(CanSkip), nameof(GoLabel), nameof(IsIdle) }) Raise(name);
    }

    /// <summary>Works through the checks in order and stops at one it can't clear.</summary>
    public async Task GetReady()
    {
        if (GettingReady) return;
        GettingReady = true;
        try
        {
            Func<Task>[] steps = [FixAddons, TuneForFlight, ClearOldShaders];
            for (var i = 0; i < steps.Length; i++)
            {
                if (!Fixable[i]) continue;
                Checks[i].IsWorking = true;
                // Long enough to see which check is being worked on.
                await Task.WhenAll(steps[i](), Task.Delay(Motion.Enabled ? 600 : 0));
                Checks[i].IsWorking = false;
                if (Fixable[i]) break; // It has already said why.
            }
        }
        finally
        {
            foreach (var check in Checks) check.IsWorking = false;
            GettingReady = false;
        }
    }

    /// <summary>Applies the tuning exactly as the Tune screen shows it.</summary>
    public Task TuneForFlight() => SettingsToTune > 0 ? ApplyTuning() : Task.CompletedTask;

    public Task ClearOldShaders() => Try(async () =>
    {
        foreach (var row in CleanRows.Where(r => r.Item.Suggested).ToList())
            await Locked(() => _cleaner.Clean(row.Item.Id, CleanScope.Old));
        await ScanCaches();
    });


    // --- The strip and sheets ---

    public ObservableCollection<JobRow> Jobs { get; } = [];

    public JobRow Begin(string text)
    {
        var job = new JobRow(text);
        Jobs.Add(job);
        return job;
    }

    public void Say(string text, string? action = null, Action? run = null) => Finish(Begin(text), text, action, run);
    public void Say(string text, bool failed) => Fail(Begin(text), text);

    public async void Finish(JobRow job, string text, string? action = null, Action? run = null)
    {
        foreach (var old in Jobs.Where(j => j != job && j.State == JobState.Done).ToList()) Jobs.Remove(old);
        job.Text = text;
        job.ActionLabel = action;
        job.Action = run;
        job.State = JobState.Done;
        await Task.Delay(action is null ? 3500 : 7000);
        Jobs.Remove(job);
    }

    public void Fail(JobRow job, string text)
    {
        foreach (var old in Jobs.Where(j => j != job && j.State != JobState.Running).ToList()) Jobs.Remove(old);
        job.Text = text;
        job.State = JobState.Failed;
    }

    public async Task<bool> Ask(Sheet sheet)
    {
        Sheet?.Result.TrySetResult(false);
        Sheet = sheet;
        var result = await sheet.Result.Task;
        if (Sheet == sheet) Sheet = null;
        return result;
    }

    internal static string Count(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
}
