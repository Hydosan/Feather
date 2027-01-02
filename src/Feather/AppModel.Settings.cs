using System.Collections.ObjectModel;
using System.IO;
using Feather.Core;

namespace Feather;

/// <summary>One thing this PC has: what it is, and what part it plays.</summary>
public sealed record FactRow(string Value, string Label);

/// <summary>How much room one kind of mod takes up. Tone goes from 1 down, so neighbours can be told apart.</summary>
public sealed record ShareRow(string Name, string Size, double Share, double Tone, int Count);

/// <summary>What the settings page tells about this PC, its folders and the mods in them.</summary>
public sealed partial class AppModel
{
    private static string Plain(string processor) => System.Text.RegularExpressions.Regex.Replace(processor, @"\s+(\d+-Core\s+)?(Processor|CPU).*$", "").Trim();

    public IReadOnlyList<FactRow> Facts =>
    [
        new(Hardware.Gpu, Hardware.VramGB >= 1 ? $"Graphics card, {Hardware.VramGB:0} GB" : "Graphics card"),
        new(Plain(Hardware.Cpu), Hardware.Cores > 0 ? $"Processor, {Hardware.Cores} cores" : "Processor"),
        new($"{Hardware.RamGB:0} GB", "Memory"),
        new($"{Hardware.Width} x {Hardware.Height}", "Screen"),
    ];

    /// <summary>The mods by kind, the largest kind first.</summary>
    public ObservableCollection<ShareRow> Space { get; } = [];
    public string SpaceTitle { get; private set => Set(ref field, value); } = "";
    public string SpaceText { get; private set => Set(ref field, value); } = "";

    /// <summary>Adds up what the mods take, from the sizes their own packages state.</summary>
    public async Task MeasureSpace()
    {
        var mods = Addons.Where(r => !r.IsBroken).Select(r => r.Addon).ToList();
        var all = mods.Sum(a => a.Size);
        Space.Clear();
        var tone = 1.0;
        foreach (var kind in mods.GroupBy(a => a.Kind).Select(g => (g.Key, Size: g.Sum(a => a.Size), Count: g.Count())).Where(g => g.Size > 0).OrderByDescending(g => g.Size))
        {
            Space.Add(new ShareRow(kind.Key switch { AddonKind.Aircraft => "Aircraft", AddonKind.Airport => "Airports", AddonKind.Scenery => "Scenery", AddonKind.Livery => "Liveries", _ => "Extras" }, Files.Size(kind.Size), kind.Size / (double)all, tone, kind.Count));
            tone = Math.Max(0.2, tone - 0.2);
        }
        SpaceTitle = mods.Count == 0 ? "No mods yet" : $"{Files.Size(all)} in {Count(mods.Count, "mod", "mods")}";
        var root = LibraryPath;
        var free = await Task.Run(() =>
        {
            try { return Path.GetPathRoot(root) is { Length: > 0 } drive ? new DriveInfo(drive).AvailableFreeSpace : (long?)null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        });
        SpaceText = free is { } bytes ? $"{Files.Size(bytes)} free on {Path.GetPathRoot(root)!.TrimEnd('\\')}" : "";
    }

    /// <summary>The name SimBrief knows the pilot by, kept as soon as it's typed in Settings.</summary>
    public string SavedSimBrief
    {
        get => _state.SimBriefName ?? "";
        set
        {
            _state.SimBriefName = value.Trim() is { Length: > 0 } name ? name : null;
            _state.Save(_env);
            SimBriefName = _state.SimBriefName ?? "";
            Raise();
        }
    }

    public bool TakesColours { get => _state.TakesColours; set { _state.TakesColours = value; _state.Save(_env); Raise(); Raise(nameof(Ambient)); } }
    public bool TellsByClock { get => _state.TellsByClock; set { _state.TellsByClock = value; _state.Save(_env); Raise(); } }
    public int OpensOn { get => _state.OpensOn; set { if (value < 0) return; _state.OpensOn = value; _state.Save(_env); Raise(); } }

    public string BackupLine => _state.BackedUp is { } at ? $"Last saved {FlightRow.Day(at)} at {at.ToLocalTime():HH:mm}." : "You haven't saved one yet.";
    public bool HasPresets => Presets.Count > 0;

    public void OpenFolder(string folder) => _ = Try(() =>
    {
        if (!Directory.Exists(folder)) throw new IOException($"{folder} isn't there yet.");
        Tools.Open(folder);
        return Task.CompletedTask;
    });

    public void OpenDataFolder() => OpenFolder(DataFolder);

    /// <summary>Shows the first-start choices once more.</summary>
    public async Task SetUpAgain() => await FinishSetup(await Ask(new WelcomeSheet(this)));
}
