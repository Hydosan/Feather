using System.Windows.Media;
using Feather.Core;

namespace Feather;

/// <summary>A button in a notice or a list: its words and what it does.</summary>
public sealed record Act(string Label, Func<Task> Run);

/// <summary>Something on the home screen that needs an answer.</summary>
public sealed record NoticeRow(string Title, string Text, Act? First, Act? Second, Act? Third);

/// <summary>One past flight.</summary>
public sealed class FlightRow(Session session)
{
    public Session Session => session;
    public string Name => session.Aircraft ?? session.Preset ?? "Flight Simulator";
    public string When => $"{Day(session.Start)[..1].ToUpperInvariant()}{Day(session.Start)[1..]} {session.Start.ToLocalTime():HH:mm}";
    public string Details => string.Join(", ", new[]
    {
        session.Length.TotalMinutes >= 1 ? Span(session.Length) : "",
        session.Miles >= 1 ? $"{session.Miles:N0} nm" : "",
        session.Fps is { } fps ? $"{fps:0} fps" : "",
    }.Where(t => t.Length > 0));
    public bool Crashed => session.Ending == Ending.Crashed;

    public static string Span(TimeSpan time) => time.TotalHours >= 1 ? $"{(int)time.TotalHours} h {time.Minutes:00}" : $"{Math.Max(0, (int)time.TotalMinutes)} min";

    public static string Day(DateTime utc) => (DateTime.Now.Date - utc.ToLocalTime().Date).Days switch
    {
        0 => "today",
        1 => "yesterday",
        < 7 => $"on {utc.ToLocalTime():dddd}",
        _ => $"on {utc.ToLocalTime():d MMMM}",
    };
}

/// <summary>What the running sim tells about the flight.</summary>
public sealed class LiveRow : Observable
{
    private DateTime _start = DateTime.UtcNow;
    public string Aircraft { get; private set => Set(ref field, value); } = "Flight Simulator is running";
    public string Time { get; private set => Set(ref field, value); } = "";
    public string Miles { get; private set => Set(ref field, value); } = "";
    public string Frames { get; private set => Set(ref field, value); } = "";
    public string Steady { get; private set => Set(ref field, value); } = "";
    /// <summary>There are numbers to show.</summary>
    public bool IsLinked { get; private set => Set(ref field, value); }

    public void Begin(DateTime start)
    {
        _start = start;
        (Aircraft, Time, Miles, Frames, Steady, IsLinked) = ("Flight Simulator is running", "", "", "", "", false);
    }

    public void Show(SimLink link)
    {
        IsLinked = link.IsLinked;
        Time = FlightRow.Span(DateTime.UtcNow - _start);
        if (!link.IsLinked) return;
        Aircraft = link.Aircraft ?? "In the menus";
        Miles = $"{link.Miles:N0} nm";
        Frames = link.IsFlying && link.Meter.Now > 0 ? $"{link.Meter.Now:0} fps" : "Paused";
        Steady = link.Meter.Result is var (average, steady) ? $"{average:0} on average, seldom below {steady:0}" : "Counting frames";
    }
}

/// <summary>One of your own screenshots.</summary>
public sealed record ShotRow(string File, ImageSource? Picture);

public sealed class ToolPick(string id, string name, bool chosen) : Observable
{
    public string Id => id;
    public string Name => name;
    public bool Chosen { get; set => Set(ref field, value); } = chosen;
}

public enum PresetWish { Nothing, Delete, Shortcut }

/// <summary>Everything one preset holds: mods, graphics and tools.</summary>
public sealed class PresetSheet(Preset? preset, int on, bool same, IReadOnlyList<ToolPick> tools, bool hasSim) : Sheet
{
    public bool IsNew => preset is null;
    public bool IsOld => preset is not null;
    public string Title => preset is null ? "New preset" : "Change this preset";
    public string Name { get; set => Set(ref field, value); } = preset?.Name ?? "";
    public string ModsText => preset is null ? on == 0 ? "No mods are on, so it starts without any." : $"The {AppModel.Count(on, "mod", "mods")} on now" : AppModel.Count(preset.Addons.Count, "mod", "mods");
    public string TakeMods => $"Use the {on} on now instead";
    public bool CanTakeMods => preset is not null && on > 0 && !same;
    public bool TakesMods { get; set => Set(ref field, value); }
    public int GraphicsIndex { get; set { if (value >= 0 && Set(ref field, value)) { Raise(nameof(GraphicsText)); Raise(nameof(CanTakeGraphics)); } } } = (int)(preset?.Graphics ?? PresetGraphics.Keep);
    public PresetGraphics Graphics => (PresetGraphics)GraphicsIndex;
    public bool HasSim => hasSim;
    public string GraphicsText => Graphics switch
    {
        PresetGraphics.Keep => "Leaves your graphics the way they are.",
        PresetGraphics.Saved => "Your graphics settings as they are now, exactly.",
        _ => "Picked for your PC, the same as on the Graphics page.",
    };
    public bool CanTakeGraphics => Graphics == PresetGraphics.Saved && preset is { Settings.Count: > 0 };
    public bool TakesGraphics { get; set => Set(ref field, value); }
    public IReadOnlyList<ToolPick> Tools => tools;
    public PresetWish Wants { get; set; }
}

public sealed class ChangeRow(AddonRow row, string what)
{
    public AddonRow Row => row;
    public string What => what;
}

public sealed class CrashSheet(Session crash, IReadOnlyList<ChangeRow> changes, int on, int tries) : Sheet
{
    public string Title => $"The crash {FlightRow.Day(crash.End ?? crash.Start)}";
    public string Blamed => crash.Fault is { Length: > 0 } fault ? $"Windows noted that {fault} failed. That says where it stopped, not always why." : "Windows noted that the sim stopped, but not which part failed.";
    public IReadOnlyList<ChangeRow> Changes => changes;
    public bool HasNoChanges => changes.Count == 0;
    public bool CanHunt => on > 0;
    public string HuntText => on == 0 ? "No mods are on, so this crash came from somewhere else."
        : $"Feather can find the mod by switching off half of them at a time. With {AppModel.Count(on, "mod", "mods")} on, that takes about {AppModel.Count(tries, "start", "starts")} of the sim. Your mods go back on at the end.";
}

public sealed class UpdateItem(AddonRow row) : Observable
{
    public AddonRow Row => row;
    public string Title => row.Title;
    public string From => row.Newest is { } newest ? $"{(row.Addon.Version.Length > 0 ? row.Addon.Version : "Yours")} to {newest.Version}, {Files.Size(newest.Size)}" : "";
    public string News => row.Newest?.ShortNews is { Length: > 0 } news ? news : "Its makers wrote no notes for this version.";
    public bool Chosen { get; set => Set(ref field, value); } = true;
}

public sealed class UpdateSheet(IReadOnlyList<UpdateItem> items) : Sheet
{
    public IReadOnlyList<UpdateItem> Items => items;
    public string Title => items.Count == 1 ? "1 update" : $"{items.Count} updates";
}

public sealed class RestoreSheet(Bundle bundle, IReadOnlyList<BundleMod> missing, AppModel model) : Sheet
{
    public string Text => $"From {bundle.Made.ToLocalTime():d MMMM yyyy, HH:mm}. It replaces your presets, mod names and notes, pictures and Feather's settings.";
    public string Holds => $"{AppModel.Count(bundle.State.Presets.Count, "preset", "presets")} and {AppModel.Count(bundle.Mods.Count, "mod", "mods")} on its list"
        + (missing.Count > 0 ? $". {AppModel.Count(missing.Count, "of those isn't", "of those aren't")} on this PC, and Feather shows you where to get {(missing.Count == 1 ? "it" : "them")}." : ", all on this PC.");
    public bool HasGraphics => bundle.Graphics.Count > 0 && model.HasSim;
    public bool UsesGraphics { get; set => Set(ref field, value); }
}

public sealed record MissingRow(string Title, string? Page);

public sealed class MissingSheet(IReadOnlyList<MissingRow> items, AppModel model) : Sheet
{
    public IReadOnlyList<MissingRow> Items => items;
    public void Open(MissingRow row)
    {
        if (row.Page is null) model.LookFor(row.Title);
        else model.OpenPage(row.Page);
        Result.TrySetResult(true);
    }
}

/// <summary>A studio whose add-ons come with an app of their own.</summary>
public sealed class StudioRow(Studio studio, AppModel model) : Observable
{
    public Studio Studio => studio;
    public string Id => studio.Id;
    public string Name => studio.Name;
    public string What => studio.What;
    public string Note => studio.Note;
    public string AppName => studio.AppName;
    public string? Program
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            Picture = value is null ? null : Pictures.IconOf(value);
            Raise("");
        }
    }
    /// <summary>The app's own icon.</summary>
    public ImageSource? Picture { get; private set; }
    public bool IsFound => Program is not null;
    public bool IsOpen { get; set { if (Set(ref field, value)) Raise(""); } }
    /// <summary>Its window is shown inside Feather right now.</summary>
    public bool IsInside { get; set { if (Set(ref field, value)) Raise(""); } }
    public string? Trouble { get; set => Set(ref field, value); }
    public IReadOnlyList<AddonRow> Mods { get; set { if (value.SequenceEqual(field)) return; field = value; Raise(""); } } = [];
    /// <summary>Mods from this studio that Feather installs by itself.</summary>
    public IReadOnlyList<PickRow> Picks { get; set => Set(ref field, value); } = [];
    /// <summary>The app itself: whether it's here, and which version.</summary>
    public string AppLine => Program is null ? "Not on this PC" : string.Join(", ", new[] { IsOpen ? "Open now" : "On this PC", VersionOf(Program) }.OfType<string>());
    public string ModsLine => Mods.Count == 0 ? "None in your library" : $"{AppModel.Count(Mods.Count, "mod", "mods")}, {Files.Size(Mods.Sum(m => m.Addon.Size))}, {Mods.Count(m => m.IsOn)} on";
    public string SiteLine => new Uri(studio.Page).Host.Replace("www.", "");
    public string NoMods => Picks.Count > 0 ? $"Install one of these and it shows up here." : $"Mods from {Name} show up here as soon as they're in the sim or your library.";

    private static string? VersionOf(string program)
    {
        try { return System.Diagnostics.FileVersionInfo.GetVersionInfo(program).ProductVersion?.Split('+')[0].Trim() is { Length: > 0 and < 20 } version ? $"version {version}" : null; }
        catch (System.IO.IOException) { return null; }
    }

    public string OpenLabel => IsOpen ? "Show it here" : $"Open {AppName}";
    public string Status => IsFound ? IsOpen && !IsInside ? $"{AppName} is open in its own window." : $"{AppName} is on this PC." : $"{AppName} isn't on this PC.";
    public string Missing => $"Get it from {Name}, or choose the program if you already have it. You sign in to it yourself, and your licences stay with {Name}.";
    public bool Starts { get => model.Follows(this)?.Starts == true; set { model.Follow(this, c => c.Starts = value); Raise(); } }
    public bool Closes { get => model.Follows(this)?.Closes == true; set { model.Follow(this, c => c.Closes = value); Raise(); } }
}
