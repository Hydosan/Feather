using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using Feather.Controls;
using Feather.Core;

namespace Feather;

/// <summary>What the window shows while something is dragged over it.</summary>
public sealed class DropRow(string title, string name) : Observable
{
    public string Title { get; set => Set(ref field, value); } = title;
    public string Name { get; set => Set(ref field, value); } = name;
    public string Text { get; set => Set(ref field, value); } = "";
    public Mood Mood { get; set => Set(ref field, value); }
    public bool HasVerdict { get; set => Set(ref field, value); }
    public ImageSource? Picture { get; set => Set(ref field, value); }
    /// <summary>Letting go would do nothing.</summary>
    public bool IsRefused { get; set => Set(ref field, value); }

    public void Refuse(string why) => (Title, Text, Mood, HasVerdict, IsRefused) = ("This can't be installed", why, Mood.No, true, true);
}

/// <summary>One mod that's about to be installed.</summary>
public sealed class InstallItem : Observable
{
    private readonly string? _old;
    private readonly bool? _isNewer;

    public InstallItem(string source, Found found, Addon? old, string home, bool hasSim, bool chosen)
    {
        (Source, Found, Chosen) = (source, found, chosen);
        Verdict = Verdict.On(Mod);
        _old = old is null ? null : old.Version;
        _isNewer = old is null ? null : Versions.Newer(old.Version, Mod.Version);
        Will = !hasSim ? $"It goes in {home}, ready for when Flight Simulator is on this PC." : $"It goes in {home} and is turned on.";
        _ = Load();
    }

    public string Source { get; }
    public Found Found { get; }
    public Addon Mod => Found.Mod;
    public Verdict Verdict { get; }
    public Mood Mood => MoodOf(Verdict.Fit);
    public string Title => Mod.Title;
    public string By => Mod.Creator.Length > 0 ? $"By {Mod.Creator}" : "Its maker isn't named";
    public string Facts => string.Join(", ", new[] { AddonRow.KindName(Mod.Kind), Mod.Version.Length > 0 ? $"version {Mod.Version}" : "", Mod.Size > 0 ? Files.Size(Mod.Size) : "" }.Where(t => t.Length > 0));
    public string Will { get; }
    /// <summary>What happens to the copy that's already here.</summary>
    public string? Change => _old is null ? null : _old == Mod.Version ? "You already have this version. Installing it again replaces your copy."
        : _isNewer == false ? $"You have a newer version, {_old}. This replaces it with the older one."
        : _old.Length > 0 ? $"It replaces version {_old}, which you have now." : "It replaces the copy you have now.";
    public bool IsStepBack => _old is not null && _old != Mod.Version && _isNewer == false;
    /// <summary>For a row in a list: what someone should know before ticking it.</summary>
    public string Short => string.Join(". ", new[] { Verdict.Title, Inside, _old is null ? "" : _old == Mod.Version ? "You have this version" : $"Replaces {(_old.Length > 0 ? _old : "your copy")}" }.Where(t => t.Length > 0));
    /// <summary>Tells variants apart that share a name.</summary>
    public string Inside { get; set; } = "";
    /// <summary>There's something to know before it goes in, even for someone who just asked for it.</summary>
    public bool NeedsAsking => Verdict.Fit is Fit.Older or Fit.Unusable || _old is not null && _isNewer != true;
    public string Yes => Verdict.Fit is Fit.Older or Fit.Unusable || IsStepBack ? "Install anyway" : _old is null ? "Install" : _old == Mod.Version ? "Install again" : "Update";
    public bool Chosen { get; set => Set(ref field, value); }
    public ImageSource? Picture { get; private set => Set(ref field, value); }

    private async Task Load()
    {
        if (Mod.Thumb is { } file) Picture = await Task.Run(() => Pictures.Read(file, 1080));
    }

    public static Mood MoodOf(Fit fit) => fit switch { Fit.Good => Mood.Good, Fit.Unsaid => Mood.Unsaid, _ => Mood.Caution };
}

public sealed record RefusedRow(string Name, string Why);

/// <summary>Asks before anything is installed, and shows what it is.</summary>
public sealed class InstallSheet : Sheet
{
    public InstallSheet(IReadOnlyList<InstallItem> items, IReadOnlyList<RefusedRow> refused)
    {
        (Items, Refused) = (items, refused);
        foreach (var item in items) item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(InstallItem.Chosen)) { Raise(nameof(Yes)); Raise(nameof(CanGo)); } };
    }

    public IReadOnlyList<InstallItem> Items { get; }
    public IReadOnlyList<RefusedRow> Refused { get; }
    /// <summary>One mod gets its picture large. More of them get a list.</summary>
    public InstallItem? One => Items.Count == 1 ? Items[0] : null;
    public bool HasList => Items.Count > 1;
    public bool HasAny => Items.Count > 0;
    private int Ticked => Items.Count(i => i.Chosen);
    public string Title => Items.Count == 0 ? Refused.Count == 1 ? "This can't be installed" : "None of these can be installed" : $"Install {AppModel.Count(Items.Count, "mod", "mods")}?";
    public string Text => Items.Select(i => i.Mod.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() < Items.Count ? "Some of these are versions of the same mod, so only one of each can be installed." : "Untick the ones you don't want.";
    public string Yes => One is { } one ? one.Yes : Ticked == Items.Count ? "Install all" : $"Install {Ticked}";
    public bool CanGo => Ticked > 0;
}

/// <summary>Mods that someone drags in or picks: looked at first, then confirmed, then installed.</summary>
public sealed partial class AppModel
{
    private Inspector? _inspector;

    /// <summary>Looks into files and folders without installing them.</summary>
    public Task<IReadOnlyList<Inspection>> LookAt(IReadOnlyList<string> paths, CancellationToken cancel) => Task.Run<IReadOnlyList<Inspection>>(() => _inspector is { } inspector ? [.. paths.Select(p => inspector.Look(p, cancel))] : [], cancel);

    /// <summary>Fills in what's being dragged, once it's known.</summary>
    public async Task Describe(DropRow row, IReadOnlyList<Inspection> looks)
    {
        var mods = looks.SelectMany(l => l.Mods.Select(m => m.Mod)).ToList();
        if (looks.All(l => !l.CanInstall))
        {
            row.Refuse(looks.Count == 1 ? looks[0].Refusal! : "There's no mod for Flight Simulator in any of these.");
            return;
        }
        if (mods is [var mod] && looks.Count == 1)
        {
            row.Name = mod.Title;
            var verdict = Verdict.On(mod);
            (row.Mood, row.Text, row.HasVerdict) = (InstallItem.MoodOf(verdict.Fit), verdict.Title, true);
            if (mod.Thumb is { } file) row.Picture = await Task.Run(() => Pictures.Read(file, 800));
        }
        else if (mods.Count > 0)
        {
            row.Name = Count(mods.Count, "mod", "mods");
            var older = mods.Count(m => m.For == BuiltFor.Fs2020);
            (row.Mood, row.Text, row.HasVerdict) = older > 0 ? (Mood.Caution, older == mods.Count ? "Made for FS2020" : $"{older} made for FS2020", true)
                : mods.All(m => m.For == BuiltFor.Fs2024) ? (Mood.Good, "Made for FS2024", true) : (Mood.Unsaid, "", false);
        }
        else
        {
            row.Text = "Feather looks inside when you let go";
        }
    }

    /// <summary>Shows what these files hold, asks, and installs what was chosen.</summary>
    /// <param name="isChosen">The person just chose this to be installed, so they're only asked when there's something to know about it.</param>
    /// <returns>The folder names of what was installed.</returns>
    public async Task<IReadOnlyList<string>> Receive(IReadOnlyList<string> paths, Task<IReadOnlyList<Inspection>>? looking = null, bool isChosen = false)
    {
        var done = new List<string>();
        if (_installer is not { } installer || paths.Count == 0) return done;
        var unpacked = new Dictionary<string, Staged>(StringComparer.OrdinalIgnoreCase);
        var job = (JobRow?)null;
        try
        {
            looking ??= LookAt(paths, CancellationToken.None);
            if (!looking.IsCompleted) job = Begin(paths.Count == 1 ? $"Looking inside {Inspector.NameOf(paths[0])}" : $"Looking inside {paths.Count} files");
            var looks = (await looking).ToList();
            var current = Addons.Select(r => r.Addon).ToList();
            HoldPlace();
            for (var i = 0; i < looks.Count; i++)
            {
                if (looks[i] is not { CanInstall: true, IsSure: false } look) continue;
                job ??= Begin("");
                (job.Text, job.Progress) = ($"Unpacking {look.Name}", 0);
                try
                {
                    var progress = new Progress<double>(p => job.Progress = p);
                    unpacked[look.Source] = await Locked(() => installer.Stage(look.Source, current, progress));
                    looks[i] = Inspector.Of(unpacked[look.Source]);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception)
                {
                    looks[i] = new Inspection(look.Source, [], Explain(e));
                }
            }
            if (job is not null) Jobs.Remove(job);
            job = null;

            var sheet = SheetFor(looks);
            var go = (isChosen && sheet is { One.NeedsAsking: false, Refused.Count: 0 } || await Ask(sheet)) && sheet.CanGo;
            foreach (var look in go ? looks : [])
            {
                var chosen = sheet.Items.Where(i => i.Chosen && i.Source == look.Source).Select(i => i.Found.Inside).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (chosen.Count == 0) continue;
                unpacked.Remove(look.Source, out var ready);
                done.AddRange(await Install(look.Source, null, ready, chosen));
            }
            if (done.Count > 1) Say(HasSim ? $"Installed {done.Count} mods and turned them on." : $"Added {done.Count} mods to your library, ready for when Flight Simulator is on this PC.", "Show", () => Screen = Screen.Library);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Say(Explain(e), failed: true);
        }
        finally
        {
            if (job is not null) Jobs.Remove(job);
            foreach (var left in unpacked.Values) await Locked(() => installer.Discard(left.Folder));
            await Task.Run(() => _inspector?.Forget());
        }
        return done;
    }

    private InstallSheet SheetFor(IReadOnlyList<Inspection> looks)
    {
        // Variants often share a folder name, and only one of those can be installed.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = looks.SelectMany(l => l.Mods.Select(m => new InstallItem(l.Source, m, Addons.FirstOrDefault(r => r.Addon.Id.Equals(m.Mod.Id, StringComparison.OrdinalIgnoreCase) && !r.IsBroken)?.Addon, HomeName(m.Mod), HasSim, seen.Add(m.Mod.Id)))).ToList();
        foreach (var twins in items.GroupBy(i => i.Title).Where(g => g.Count() > 1))
            foreach (var item in twins) item.Inside = item.Found.Inside.Contains('/') ? item.Found.Inside[..item.Found.Inside.LastIndexOf('/')] : Inspector.NameOf(item.Source);
        foreach (var item in items)
        {
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(InstallItem.Chosen) || !item.Chosen) return;
                foreach (var twin in items.Where(i => i != item && i.Mod.Id.Equals(item.Mod.Id, StringComparison.OrdinalIgnoreCase))) twin.Chosen = false;
            };
        }
        return new InstallSheet(items, [.. looks.Where(l => !l.CanInstall).Select(l => new RefusedRow(l.Name, l.Refusal!))]);
    }

    private string HomeName(Addon mod) => Path.GetDirectoryName(_library!.HomeFor(_library.Chosen(mod))) is { } folder && !Paths.Same(folder, _library.Root) ? Path.GetFileName(folder) : "your Feather folder";

    /// <summary>The sim decides where the library goes by default, so without it the place chosen now is held on to.</summary>
    private void HoldPlace()
    {
        if (HasSim || _state.LibraryPath is not null) return;
        _state.LibraryPath = _library!.Root;
        _state.Save(_env);
    }
}
