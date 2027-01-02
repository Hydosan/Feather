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
    private static string? Repo => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "FeatherRepo")?.Value;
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
    public bool CanUpdateItself => _self.IsSetUp;
    public Release? NewFeather { get; private set { if (Set(ref field, value)) Raise(nameof(SelfLine)); } }
    private bool _selfChecked;
    public string SelfLine => NewFeather is { } release ? $"Feather {release.Version} is out. You have {Version}." : _selfChecked ? $"You have {Version}, and nothing newer is out." : $"You have {Version}. Feather looks for a newer one each time it starts.";

    private async Task CheckSelf()
    {
        if (!_self.IsSetUp || !ChecksUpdates) return;
        try
        {
            NewFeather = await _self.Newer();
            _selfChecked = true;
            Raise(nameof(SelfLine));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { /* Next time. */ }
    }

    /// <summary>Downloads the setup program, checks it, and hands over to it. Returns whether Feather should close.</summary>
    public async Task<bool> UpdateSelf()
    {
        if (NewFeather is not { } release) return false;
        var job = Begin($"Downloading Feather {release.Version}");
        try
        {
            var setup = await _self.Download(release, new Progress<double>(p => job.Progress = p));
            // A copy that the setup program put here is replaced on the spot. Any other copy gets a proper install, which asks first.
            var here = AppContext.BaseDirectory.TrimEnd('\\');
            var how = File.Exists(Path.Combine(here, "installed.txt")) ? $"/update /wait:{Environment.ProcessId} \"/to:{here}\"" : $"/wait:{Environment.ProcessId}";
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(setup, how) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            Fail(job, Explain(e));
            return false;
        }
    }
}
