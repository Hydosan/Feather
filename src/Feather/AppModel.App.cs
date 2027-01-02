using System.IO;
using System.Reflection;
using Feather.Core;
using Microsoft.Win32;

namespace Feather;

/// <summary>Feather itself: running by the clock, text size, backups and its own updates.</summary>
public sealed partial class AppModel
{
    /// <summary>Feather's own version, from the build.</summary>
    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);
    private static string? Repo => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "FeatherRepo")?.Value ?? RepoInTest;
    internal static string? RepoInTest { get; set; }
    public string VersionLine => $"Feather {Version} isn't affiliated with Microsoft, Asobo Studio or any mod site.";

    // --- By the clock ---

    public bool RunsInBackground
    {
        get => _state.RunsInBackground;
        set
        {
            _state.RunsInBackground = value;
            _state.Save(_env);
            Raise();
            if (!value && StartsWithWindows) StartsWithWindows = false;
        }
    }

    /// <summary>True the first time the window is closed to the clock, so that's explained once.</summary>
    public bool NeedsTold()
    {
        if (_state.ToldAboutBackground) return false;
        _state.ToldAboutBackground = true;
        _state.Save(_env);
        return true;
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private bool _startsInTest;

    public bool StartsWithWindows
    {
        get
        {
            if (_env.IsTest) return _startsInTest;
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue("Feather") is string command && command.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            _ = Try(() =>
            {
                if (_env.IsTest) _startsInTest = value;
                else
                {
                    using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                    if (value) key.SetValue("Feather", $"\"{Environment.ProcessPath}\" --background");
                    else key.DeleteValue("Feather", throwOnMissingValue: false);
                }
                if (value && !RunsInBackground) RunsInBackground = true;
                return Task.CompletedTask;
            });
            Raise();
        }
    }

    /// <summary>The last things to do before Feather really ends.</summary>
    public void Leave()
    {
        try
        {
            _library?.ClearAside();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
        {
            // Something still uses those files. The next start takes care of them.
        }
    }

    public bool KeepsPrevious
    {
        get => _state.KeepsPrevious;
        set
        {
            _state.KeepsPrevious = value;
            _state.Save(_env);
            Raise();
        }
    }

    // --- Reading comfort ---

    public int TextSizeIndex
    {
        get => (int)_state.TextSize;
        set
        {
            if (value < 0 || value == (int)_state.TextSize) return;
            _state.TextSize = (TextSize)value;
            _state.Save(_env);
            Raise();
            Raise(nameof(TextScale));
        }
    }

    /// <summary>How much larger everything is drawn. Follows Windows' own text size unless someone chose here.</summary>
    public double TextScale => _state.TextSize switch { TextSize.Normal => 1, TextSize.Large => 1.15, TextSize.Larger => 1.3, _ => WindowsTextScale };

    internal static double? TextScaleInTest { get; set; }
    private static double WindowsTextScale => TextScaleInTest ?? (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", 100) is int percent ? Math.Clamp(percent / 100.0, 1, 2.25) : 1);
    public void TextSizeMayHaveChanged() => Raise(nameof(TextScale));

    // --- Backups ---

    public Task SaveBackup(string file) => Try(async () =>
    {
        var bundle = new Bundle
        {
            State = _state,
            Graphics = _tuner is null ? [] : await Task.Run(_tuner.Current),
            Mods = [.. Addons.Where(r => !r.IsBroken).Select(r => new BundleMod(r.Addon.Id, r.Title, r.Addon.Version, r.Page, r.IsOn))],
        };
        await Locked(() => bundle.Save(file, PictureFolder));
        _state.BackedUp = DateTime.UtcNow;
        _state.Save(_env);
        Raise(nameof(BackupLine));
        Say($"Saved everything in {Path.GetFileName(file)}. The mods themselves aren't in it, only which ones you have and where they're from.");
    });

    public Task RestoreBackup(string file) => Try(async () =>
    {
        var bundle = await Task.Run(() => Bundle.Read(file));
        var here = Addons.Select(r => r.Addon.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = bundle.Mods.Where(m => !here.Contains(m.Id)).ToList();
        var sheet = new RestoreSheet(bundle, missing, this);
        if (!await Ask(sheet)) return;
        var pages = bundle.State.Mods;
        var state = bundle.For(_state);
        await Task.Run(() => Bundle.UnpackPictures(file, PictureFolder));
        state.Save(_env);
        await Open(_env);
        App.UseLook(_state.Look);
        Raise("");
        if (sheet.UsesGraphics && _tuner is not null && bundle.Graphics.Count > 0)
        {
            var values = _tuner.Differing(bundle.Graphics);
            if (values.Count > 0) await Locked(() => _tuner.Apply(values));
            LoadTuning();
        }
        Say($"Restored the backup from {bundle.Made.ToLocalTime():d MMMM yyyy}.");
        var pagesToGet = missing.Select(m => new MissingRow(m.Title, _state.Mods.GetValueOrDefault(m.Id)?.Page)).ToList();
        if (pagesToGet.Count > 0) _ = Ask(new MissingSheet(pagesToGet, this));
    });

    // --- Newer versions of Feather ---

    private readonly SelfUpdate _self;
    private DateTime? _selfChecked;
    private string? _selfProblem;
    private static readonly TimeSpan Usually = TimeSpan.FromHours(1), Sooner = TimeSpan.FromMinutes(10);
    private readonly System.Windows.Threading.DispatcherTimer _selfWatch = new() { Interval = Usually };

    /// <summary>This copy knows its own GitHub project.</summary>
    public bool CanUpdateItself => _self.IsSetUp;
    /// <summary>The setup program put this copy here, so an update can replace it on the spot.</summary>
    public static bool IsInstalled { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "installed.txt"));
    public string SelfPage => _self.Page;

    /// <summary>A newer Feather, while there is one.</summary>
    public Release? NewFeather { get; private set { if (Set(ref field, value)) RaiseSelf(); } }
    public bool HasNewFeather => NewFeather is not null;
    public bool IsUpdatingItself { get; private set { if (Set(ref field, value)) RaiseSelf(); } }
    public bool IsCheckingItself { get; private set { if (Set(ref field, value)) RaiseSelf(); } }
    public double SelfProgress { get; private set => Set(ref field, value); } = -1;
    public string SelfLabel => NewFeather is { } release ? $"Update to {release.Version}" : "";
    public string SelfTitle => NewFeather is { } release ? $"Feather {release.Version} is out" : $"Feather {Version}";
    public string SelfLine => !_self.IsSetUp ? "This copy was built from source, so it doesn't look for updates."
        : IsCheckingItself ? "Looking for a newer version"
        : NewFeather is { } release ? $"You have {Version}. The update is {Files.Size(release.Size)}."
        : _selfProblem is { } problem ? $"Couldn't look for a newer version. {problem}{(_selfChecked is { } last ? $" The last look was {FlightRow.Day(last)} at {last.ToLocalTime():HH:mm}." : "")}"
        : _selfChecked is { } at ? $"Nothing newer is out. Checked {FlightRow.Day(at)} at {at.ToLocalTime():HH:mm}."
        : ChecksSelf ? "Feather looks for a newer version when it starts and every hour." : "Feather only looks when you ask.";

    private void RaiseSelf()
    {
        foreach (var name in new[] { nameof(HasNewFeather), nameof(SelfLabel), nameof(SelfTitle), nameof(SelfLine), nameof(IsUpdatingItself) }) Raise(name);
    }

    public bool ChecksSelf
    {
        get => _state.ChecksSelf;
        set
        {
            _state.ChecksSelf = value;
            _state.Save(_env);
            Raise();
            RaiseSelf();
            if (value) _ = CheckSelf();
        }
    }

    /// <summary>Notices that Feather was just updated, then looks for the next version now and every hour.</summary>
    private async Task WatchSelf()
    {
        var before = _state.RanVersion;
        if (before != Version)
        {
            _state.RanVersion = Version;
            _state.Save(_env);
        }
        if (!_self.IsSetUp) return;
        _selfWatch.Tick += async (_, _) => { if (ChecksSelf) await CheckSelf(); };
        _selfWatch.Start();
        if (ChecksSelf) await CheckSelf();
        if (before is not null && Versions.Newer(before, Version) == true) Say($"Feather was updated from {before} to {Version}.", "What's new", () => _ = ShowNews());
    }

    /// <summary>Asks GitHub for the newest Feather.</summary>
    /// <param name="asked">Someone pressed the button, so ask again even if the last answer is recent, and say what came of it.</param>
    public async Task CheckSelf(bool asked = false)
    {
        if (!_self.IsSetUp || IsCheckingItself || IsUpdatingItself) return;
        IsCheckingItself = true;
        try
        {
            var newest = await _self.Look(asked ? TimeSpan.Zero : TimeSpan.FromMinutes(10));
            // An older answer can still know of a newer version, but it can't say that there is none.
            (_selfChecked, _selfProblem) = (newest.At, newest.Problem);
            NewFeather = newest.Release is { } found && _self.IsNewer(found) ? found : null;
            if (asked && NewFeather is null && newest.Problem is { } why) Say(why, failed: true);
            if (NewFeather is not { } release || _state.ToldVersion == release.Version) return;
            _state.ToldVersion = release.Version;
            _state.Save(_env);
            if (Sheet is null) Say($"Feather {release.Version} is out.", "See what's new", () => _ = ShowUpdate());
            App.Announce($"Feather {release.Version} is out", "Click here to see what's new and update.", () => _ = ShowUpdate());
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _selfProblem = Explain(e);
            if (asked) Say(_selfProblem, failed: true);
        }
        finally
        {
            _selfWatch.Interval = _selfProblem is null ? Usually : Sooner; // A lost connection is usually back before the hour is over.
            IsCheckingItself = false;
        }
    }

    /// <summary>Shows what the newer version brings, with the button that installs it.</summary>
    public async Task ShowUpdate()
    {
        if (NewFeather is { } release) await Ask(new FeatherSheet(release, this, isNew: true));
    }

    /// <summary>Shows what this version brought.</summary>
    public Task ShowNews() => Try(async () =>
    {
        if ((await _self.Look(TimeSpan.FromDays(1))).Release is { } release && release.Version == Version) await Ask(new FeatherSheet(release, this, isNew: false));
        else OpenPage(_self.Page + "/releases");
    });

    /// <summary>What was handed to the setup program, for the window check.</summary>
    internal string? Handed { get; private set; }

    /// <summary>Downloads the setup program, checks it, and hands over to it. Returns whether Feather should close.</summary>
    public async Task<bool> UpdateSelf()
    {
        if (NewFeather is not { } release || IsUpdatingItself) return false;
        (SelfProgress, IsUpdatingItself) = (0, true);
        try
        {
            var setup = await _self.Download(release, new Progress<double>(p => SelfProgress = p));
            SelfProgress = -1;
            // A copy that the setup program put here is replaced on the spot. Any other copy gets a proper install, which asks first.
            var here = AppContext.BaseDirectory.TrimEnd('\\');
            var how = IsInstalled ? $"/update /wait:{Environment.ProcessId} \"/to:{here}\"" : $"/wait:{Environment.ProcessId}";
            if (_env.IsTest)
            {
                Handed = $"{setup} {how}";
                return false;
            }
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup, how) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            Say(Explain(e), failed: true);
            return false;
        }
        finally
        {
            IsUpdatingItself = false;
        }
    }
}

/// <summary>A version of Feather and what it brings.</summary>
public sealed class FeatherSheet(Release release, AppModel model, bool isNew) : Sheet
{
    public AppModel Model => model;
    public bool IsNew => isNew;
    public string Title => isNew ? $"Feather {release.Version} is out" : $"New in Feather {release.Version}";
    public string Text => isNew ? $"You have {AppModel.Version}. Your mods, presets and settings stay as they are." : $"Out since {release.Published.ToLocalTime():d MMMM yyyy}.";
    public string News => release.ShortNews.Length > 0 ? release.ShortNews : "No notes were written for this version.";
    /// <summary>A copy from somewhere else can't be replaced in place.</summary>
    public string? Note => !isNew || AppModel.IsInstalled ? null : "This copy wasn't put here by the setup program, so that opens next and asks where Feather should live. After that, updates need one click.";
    public string Yes => $"Update, {Files.Size(release.Size)}";
}
