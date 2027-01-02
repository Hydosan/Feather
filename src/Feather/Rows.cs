using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Feather.Core;

namespace Feather;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string name = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class AddonRow(Addon addon, AppModel model) : Observable
{
    public Addon Addon { get; private set; } = addon;
    public string Title => Addon.Title;
    public string Creator => Addon.Creator.Length > 0 ? Addon.Creator : "Unknown creator";
    public string Size => Addon.Size > 0 ? Files.Size(Addon.Size) : "";
    public string Version => Addon.Version.Length > 0 ? Addon.Version : "Not stated";
    public string MadeFor => Addon.For switch { BuiltFor.Fs2024 => "FS2024", BuiltFor.Fs2020 => "FS2020", _ => "Not stated" };
    public string Contents => Addon.Files == 1 ? "1 file" : $"{Addon.Files:N0} files";
    public string Where => Addon.Place switch
    {
        Place.Library => "In your library",
        Place.Community => "In the Community folder",
        Place.Marketplace => "In the sim, from its Marketplace",
        _ => "Linked from another folder",
    };
    public string Kind => KindName(Addon.Kind);
    public static string KindName(AddonKind kind) => kind switch
    {
        AddonKind.Aircraft => "Aircraft",
        AddonKind.Airport => "Airport",
        AddonKind.Scenery => "Scenery",
        AddonKind.Livery => "Livery",
        _ => "Extra",
    };

    // --- What the person chose for it ---

    public ModChoice? Choice => model.ChoiceFor(Addon);
    public string? Note => Choice?.Note;
    public string? Page => Choice?.Page;
    public bool IsFavourite { get => Choice?.Favourite == true; set => model.Choose(this, c => c.Favourite = value); }
    /// <summary>A star when it's a favourite, an outline when it isn't.</summary>
    public string Star => IsFavourite ? "\uE735" : "\uE734";

    // --- Newer versions ---

    /// <summary>The newest release of a mod that lives on GitHub.</summary>
    public Release? Newest { get; private set; }
    public bool HasUpdate { get; private set; }
    public string UpdateText => HasUpdate ? $"Version {Newest!.Version} is out." : Newest is null ? "" : $"Newest release: {Newest.Version}, {Newest.Published.ToLocalTime():d MMM yyyy}.";
    public void Found(Release? newest, bool update)
    {
        (Newest, HasUpdate) = (newest, update && newest is not null);
        Raise("");
    }
    public bool HasProblem => Addon.Problems.Count > 0;
    /// <summary>The sim can't use it the way it is now.</summary>
    public bool IsBroken => Addon.Problems.Any(p => p.Kind is ProblemKind.BrokenLink or ProblemKind.Nested);
    public bool CanFix => IsBroken || Addon.Problems.Any(p => p.Kind == ProblemKind.NeedsOff);
    public string FixLabel => IsBroken ? "Fix it" : "Turn on what it needs";
    public bool CanSwitch => !IsBroken && !IsBought && model.HasSim;
    /// <summary>Bought inside the sim, which looks after it by itself.</summary>
    public bool IsBought => Addon.Place == Place.Marketplace;
    /// <summary>A mod it needs that isn't here.</summary>
    public string? Lacks => Addon.Problems.FirstOrDefault(p => p.Kind == ProblemKind.NeedsMissing)?.Others[0];

    // --- Liveries ---

    /// <summary>A livery that is shown with its aircraft instead of by itself.</summary>
    public bool IsTucked { get; private set; }
    public IReadOnlyList<AddonRow> Liveries { get; private set; } = [];
    public string LiveryCount => $"{Liveries.Count} {(Liveries.Count == 1 ? "livery" : "liveries")}";
    public void Dress(bool tucked, IReadOnlyList<AddonRow> liveries)
    {
        if (tucked == IsTucked && liveries.SequenceEqual(Liveries)) return;
        (IsTucked, Liveries) = (tucked, liveries);
        Raise("");
    }

    /// <summary>The version an update replaced, while Feather still has it.</summary>
    public string? Previous { get; set => Set(ref field, value); }
    public string Problem => string.Join("\n", Addon.Problems.Select(p => p.Text).Distinct());
    public string ShortProblem => Addon.Problems.FirstOrDefault()?.Kind switch
    {
        ProblemKind.BrokenLink => "Files are gone",
        ProblemKind.Nested => "Sim can't see it",
        ProblemKind.NoLayout or ProblemKind.BadManifest => "Damaged package",
        ProblemKind.Conflict => "Clashes with another mod",
        ProblemKind.NeedsOff or ProblemKind.NeedsMissing => "Needs another mod",
        _ => "",
    };

    public bool IsOn
    {
        get => Addon.Enabled;
        set { if (value != Addon.Enabled) model.Switch(this, value); }
    }

    public string? CheckResult { get; set => Set(ref field, value); }

    private string? _file;
    private WeakReference<ImageSource>? _picture;
    private bool _asked;

    /// <summary>The mod's picture. Read in the background when it's shown, and let go some time after the last place that shows it.</summary>
    public ImageSource? Picture
    {
        get
        {
            var file = model.PictureFor(Addon);
            if (file != _file) (_file, _picture, _asked) = (file, null, false);
            if (file is null) return null;
            if (_picture is not null)
            {
                if (_picture.TryGetTarget(out var here)) return here;
                (_picture, _asked) = (null, false);
            }
            // One that can't be read isn't asked for again and again.
            if (!_asked) _ = Load(file);
            return null;
        }
    }
    public bool HasOwnPicture => model.HasOwnPicture(Addon);

    private async Task Load(string file)
    {
        _asked = true;
        var picture = await Pictures.ReadSoon(file, Pictures.Card);
        if (file != _file || picture is null) return;
        Pictures.Keep(picture);
        _picture = new(picture);
        Raise(nameof(Picture));
    }

    public void Update(Addon addon)
    {
        Addon = addon;
        Raise("");
    }
}

public static partial class Pictures
{
    /// <summary>A program's own icon, large. Null if it has none.</summary>
    public static ImageSource? IconOf(string program)
    {
        if (PrivateExtractIcons(program, 0, 128, 128, out var icon, 0, 1, 0) != 1 || icon == 0) return null;
        try
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally
        {
            DestroyIcon(icon);
        }
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll", EntryPoint = "PrivateExtractIconsW", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf16)]
    private static partial uint PrivateExtractIcons(string file, int index, int width, int height, out nint icon, nint ids, uint count, uint flags);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);

    // --- The ones that are kept ---

    /// <summary>How wide a mod's picture is read, in pixels. Enough for a tile and for the panel beside the list.</summary>
    public static int Card { get; private set; } = 480;
    /// <param name="scale">How much larger than usual everything is drawn.</param>
    public static void FitTo(double scale) => Card = (int)Math.Clamp(Math.Ceiling(scale * 3 - 0.01) * 160, 480, 960);

    private const long Room = 64 << 20;
    private static readonly Queue<(ImageSource Picture, long Bytes)> Kept = new();
    private static long _held;

    /// <summary>Holds on to the pictures read last, so scrolling back is instant, without a large library filling the memory.</summary>
    public static void Keep(ImageSource picture)
    {
        var bytes = picture is BitmapSource bitmap ? 4L * bitmap.PixelWidth * bitmap.PixelHeight : 0;
        Kept.Enqueue((picture, bytes));
        _held += bytes;
        while (_held > Room && Kept.TryDequeue(out var oldest)) _held -= oldest.Bytes;
    }

    /// <summary>Lets go of everything that isn't on screen, for when the window is put away.</summary>
    public static void Forget()
    {
        Kept.Clear();
        _held = 0;
    }

    // --- Reading ---

    private static readonly Stack<Action> Waiting = new();
    private static int _readers;

    /// <summary>Reads a picture in the background, a few at a time. The last one asked for goes first, because that's the one being looked at.</summary>
    public static Task<ImageSource?> ReadSoon(string file, int width)
    {
        var done = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Waiting)
        {
            Waiting.Push(() => done.SetResult(Read(file, width)));
            if (_readers >= 4) return done.Task;
            _readers++;
        }
        _ = Task.Run(() =>
        {
            while (true)
            {
                Action? next;
                lock (Waiting)
                {
                    if (!Waiting.TryPop(out next)) { _readers--; return; }
                }
                next();
            }
        });
        return done.Task;
    }

    private const long MostBytes = 64 << 20, MostPixels = 200_000_000;

    /// <summary>The size of a picture, without reading all of it. Null if it isn't one Feather can show.</summary>
    public static System.Windows.Size? SizeOf(string file) => Open(file, (_, size) => (System.Windows.Size?)size);

    /// <summary>Reads a picture no wider than needed, without keeping the file open. Null if it can't be read.</summary>
    public static ImageSource? Read(string file, int width) => Open<ImageSource>(file, (data, size) =>
    {
        data.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.DecodePixelWidth = Math.Min(width, (int)size.Width);
        image.StreamSource = data;
        image.EndInit();
        image.Freeze();
        return image;
    });

    private static T? Open<T>(string file, Func<Stream, System.Windows.Size, T?> use)
    {
        try
        {
            // Read straight from the file: a picture holds on to what it was read from, and that shouldn't be all of its bytes.
            using var data = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            if (data.Length > MostBytes) return default;
            var frame = BitmapDecoder.Create(data, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            return (long)frame.PixelWidth * frame.PixelHeight > MostPixels ? default : use(data, new(frame.PixelWidth, frame.PixelHeight));
        }
        catch (Exception e) when (e is NotSupportedException or IOException or FileFormatException or UnauthorizedAccessException or ArgumentException or OverflowException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return default;
        }
    }
}

public enum TileKind { Preset, Library, Save, Browse }

/// <summary>A large tile on the home screen.</summary>
public sealed class PresetTile(TileKind kind, Preset? preset, string name, string detail, IReadOnlyList<AddonRow> covers, bool active)
{
    public TileKind Kind => kind;
    public Preset? Preset => preset;
    public string Name => name;
    public string Detail => detail;
    public bool IsActive => active;
    public bool IsPreset => preset is not null;
    public bool HasCover => covers.Count > 0;
    /// <summary>Three pictures make a collage. Fewer show one picture large.</summary>
    public bool IsCollage => covers.Count >= 3;
    public AddonRow? First => covers.ElementAtOrDefault(0);
    public AddonRow? Second => covers.ElementAtOrDefault(1);
    public AddonRow? Third => covers.ElementAtOrDefault(2);
}

/// <summary>One of the checks before a flight.</summary>
public sealed class CheckRow(string title, Screen screen) : Observable
{
    public string Title => title;
    public Screen Screen => screen;
    public string Text { get; set => Set(ref field, value); } = "";
    public bool IsDone { get; set => Set(ref field, value); }
    public bool IsWorking { get; set => Set(ref field, value); }
}

public sealed class FilterRow(string label, Func<AddonRow, bool> match) : Observable
{
    public string Name => label;
    public Func<AddonRow, bool> Match { get; } = match;
    public int Count { get; set { if (Set(ref field, value)) Raise(nameof(Label)); } }
    public string Label => $"{label} {Count}";
}

public sealed class GroupRow(string label, Func<ToolRow, bool> match) : Observable
{
    public Func<ToolRow, bool> Match { get; } = match;
    public int Count { get; set { if (Set(ref field, value)) Raise(nameof(Label)); } }
    public string Label => $"{label} {Count}";
}

public sealed class TuneItem(TuneRow row, string chosen, Action changed) : Observable
{
    public TuneRow Row { get; } = row;
    public string Name => Row.Setting.Label;
    public string Why => Row.Setting.Why;
    public string Uses => Row.Setting.Load switch
    {
        Load.Processor => "Processor",
        Load.GraphicsCard => "Graphics card",
        Load.VideoMemory => "Video memory",
        _ => "Processor and graphics card",
    };
    public string Current => Row.CurrentLabel;
    public IReadOnlyList<Choice> Choices { get; } = [.. row.Setting.Choices];
    public Choice? Chosen
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            Raise(nameof(WillChange));
            Raise(nameof(IsOwn));
            changed();
        }
    } = row.Setting.Choices.FirstOrDefault(c => Tuner.SameValue(c.Value, chosen));
    public bool WillChange => Chosen is not null && !Tuner.SameValue(Chosen.Value, Row.Current);
    public bool IsOwn => Chosen is not null && !Tuner.SameValue(Chosen.Value, Row.Recommended);
}

public sealed class CleanRow(CleanItem item, double share, Action changed) : Observable
{
    public CleanItem Item { get; } = item;
    public string Label => Item.Label;
    public string What => Item.What;
    public string Reason => Item.Reason;
    public string After => Item.After;
    public bool CanSplit => Item.CanSplit && Item.Old > 0 && Item.Old < Item.Total;
    public string Total => Files.Size(Item.Total);
    public double Share { get; set => Set(ref field, value); } = share;
    public bool Chosen { get; set { if (Set(ref field, value)) changed(); } } = item.Suggested;
    /// <summary>0 clears old files, 1 clears everything.</summary>
    public int Scope { get; set { if (Set(ref field, value)) changed(); } } = item.CanSplit && item.Old > 0 ? 0 : 1;
    public CleanScope ScopeValue => Scope == 0 ? CleanScope.Old : CleanScope.All;
    public long Bytes => !Chosen ? 0 : Scope == 0 ? Item.Old : Item.Total;
    public string OldLabel => $"Old files, {Files.Size(Item.Old)}";
}

/// <summary>A tool from the catalog, or a program the person added.</summary>
public sealed class ToolRow(Tool tool, string? reason, AppModel model) : Observable
{
    public Tool Tool { get; set { if (Set(ref field, value)) Raise(""); } } = tool;
    public string Name => Tool.Name;
    public string What => Tool.What;
    public string Licence => Tool.Licence;
    public string? Reason => IsInstalled ? null : reason;
    public bool IsSuggested => reason is not null;
    public bool IsOwn => Tool.Kind == ToolKind.Own;
    /// <summary>Added with the link of its project.</summary>
    public bool IsLinked => Tool.Group == ToolGroup.Linked;
    public Release? Newest { get; set { if (Set(ref field, value)) Raise(""); } }
    public InstalledTool? Installed { get; set { if (Set(ref field, value)) Raise(""); } }
    public string? Error { get; set => Set(ref field, value); }
    public ImageSource? Picture { get; set => Set(ref field, value); }
    public bool Busy { get; set { if (Set(ref field, value)) Raise(nameof(Idle)); } }
    public bool Idle => !Busy;
    public double Progress { get; set => Set(ref field, value); } = -1;

    public bool IsInstalled => Installed is not null;
    public bool HasPage => !IsOwn;
    public bool HasUpdate => Installed is { Version.Length: > 0 } here && Newest is not null && Versions.Newer(here.Version, Newest.Version) == true;
    /// <summary>It has a window to open, so it can also follow the sim.</summary>
    public bool CanFollow => Installed?.Program is not null;
    public bool CanRemove => IsInstalled || IsOwn || IsLinked;
    public string RemoveLabel => IsOwn || !IsInstalled ? "Take off this list" : "Uninstall";
    public string Action => !IsInstalled ? "Install" : HasUpdate ? "Update" : CanFollow ? "Open" : "Reinstall";

    public string Status
    {
        get
        {
            if (IsOwn) return IsInstalled ? "" : "Its file is gone. Add it again from its new place.";
            var newest = Newest is null ? "" : $"{(Newest.Version == "latest" ? "" : Newest.Version + ", ")}{Newest.Published.ToLocalTime():d MMM yyyy}";
            if (!IsInstalled) return newest;
            var here = Installed!.Version.Length > 0 ? $"Installed, version {Installed.Version}." : "Installed.";
            return HasUpdate ? $"{here} {Newest!.Version} is out." : here;
        }
    }

    public bool Starts { get => model.Follows(this)?.Starts == true; set { model.Follow(this, c => c.Starts = value); Raise(); } }
    public bool Closes { get => model.Follows(this)?.Closes == true; set { model.Follow(this, c => c.Closes = value); Raise(); } }
}

/// <summary>A recommended mod or tool.</summary>
public sealed class PickRow(Pick pick, AppModel model) : Observable
{
    public Pick Pick { get; } = pick;
    /// <summary>The project's own title and first words fill in for a list that has none.</summary>
    public string Name => Own?.Title is { } title && Pick.Id == Pick.Repo ? title : Pick.Name;
    public Front? Own { get; set { if (Set(ref field, value)) Refresh(); } }
    public string By => Pick.Note.Length > 0 ? $"{Pick.By}. {Pick.Note}" : Pick.By;
    public string What => Pick.What.Length > 0 ? Pick.What : Own?.What ?? "";
    public ImageSource? Picture { get; set => Set(ref field, value); }
    /// <summary>Its picture is sharp enough for a large place.</summary>
    public bool IsSharp { get; set; }
    /// <summary>The same picture for a large place, only while it has one.</summary>
    public ImageSource? Large { get; set => Set(ref field, value); }
    public bool IsBusy { get; set { if (Set(ref field, value)) Refresh(); } }
    /// <summary>How far the download is, or below 0 while that isn't known.</summary>
    public double Progress { get; set { var was = BusyLabel; if (Set(ref field, value) && BusyLabel != was) Raise(nameof(BusyLabel)); } } = -1;
    public string BusyLabel => Progress is >= 0 and < 1 ? "Downloading" : "Installing";
    /// <summary>It was just installed, so the button shows a tick for a moment.</summary>
    public bool IsDone { get; set { if (Set(ref field, value)) Refresh(); } }
    public bool HasButton => Pick.Installs && (!IsHere || IsBusy || IsDone);
    public bool IsHere => model.Has(Pick);
    public bool CanInstall => Pick.Installs && !IsHere && !IsBusy;
    public string State => IsHere && !HasButton ? "You have this" : "";
    public void Refresh() => Raise("");
}

public enum JobState { Running, Done, Failed }

/// <summary>One line in the strip along the bottom: a download, an install, or a message.</summary>
public sealed class JobRow(string text) : Observable
{
    public string Text { get; set => Set(ref field, value); } = text;
    public double Progress { get; set => Set(ref field, value); } = -1;
    public JobState State { get; set { if (Set(ref field, value)) { Raise(nameof(IsRunning)); Raise(nameof(IsFailed)); } } }
    public bool IsRunning => State == JobState.Running;
    public bool IsFailed => State == JobState.Failed;
    public string? ActionLabel { get; set => Set(ref field, value); }
    public Action? Action { get; set; }
}

public abstract class Sheet : Observable
{
    public TaskCompletionSource<bool> Result { get; } = new();
}

public sealed class ConfirmSheet(string title, string text, string yes, string no) : Sheet
{
    public string Title => title;
    public string Text => text;
    public string Yes => yes;
    public string No => no;
}

public sealed class BackupsSheet(IReadOnlyList<Backup> backups) : Sheet
{
    public ObservableCollection<Backup> Items { get; } = [.. backups];
    public Backup? Chosen { get; set => Set(ref field, value); } = backups.FirstOrDefault();
}

public sealed class SettingsSheet(AppModel model) : Sheet
{
    public AppModel Model => model;
}

/// <summary>Shown once, on the first start. Everything already has a sensible choice, so it can be skipped.</summary>
public sealed class WelcomeSheet(AppModel model) : Sheet
{
    public AppModel Model => model;
}

public sealed class PresetPick(Preset preset, bool chosen) : Observable
{
    public Preset Preset => preset;
    public string Name => preset.Name;
    public bool Chosen { get; set => Set(ref field, value); } = chosen;
}

public sealed record KindChoice(AddonKind Kind, string Name);

public sealed class SettingsFile(string path, string name, bool hasCopy) : Observable
{
    public string Path => path;
    public string Name => name;
    /// <summary>The original was kept, so it can be put back.</summary>
    public bool HasCopy { get; set => Set(ref field, value); } = hasCopy;
}

/// <summary>Everything that can be set for one mod.</summary>
public sealed class ModSheet : Sheet
{
    public static IReadOnlyList<KindChoice> Kinds { get; } = [.. Enum.GetValues<AddonKind>().Select(k => new KindChoice(k, AddonRow.KindName(k)))];

    public ModSheet(AddonRow row, IEnumerable<Preset> presets, IReadOnlyList<SettingsFile> files)
    {
        Row = row;
        Name = row.Choice?.Name ?? "";
        Kind = Kinds.First(k => k.Kind == row.Addon.Kind);
        Note = row.Note ?? "";
        Page = row.Page ?? "";
        ChecksUpdates = row.Choice?.SkipsUpdates != true;
        Presets = [.. presets.Select(p => new PresetPick(p, p.Addons.Contains(row.Addon.Id, StringComparer.OrdinalIgnoreCase)))];
        Files = files;
    }

    public AddonRow Row { get; }
    public string OwnTitle => Row.Addon.OwnTitle;
    public IReadOnlyList<KindChoice> AllKinds => Kinds;
    public string Name { get; set => Set(ref field, value); }
    public KindChoice Kind { get; set => Set(ref field, value); }
    public string Note { get; set => Set(ref field, value); }
    public string Page { get; set => Set(ref field, value); }
    public bool ChecksUpdates { get; set => Set(ref field, value); }
    public IReadOnlyList<PresetPick> Presets { get; }
    public IReadOnlyList<SettingsFile> Files { get; }
}
