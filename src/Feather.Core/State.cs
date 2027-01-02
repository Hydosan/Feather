using System.Text.Json;
using System.Text.Json.Serialization;

namespace Feather.Core;

public sealed class Preset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Folder names of the mods that are on in this preset.</summary>
    public List<string> Addons { get; set; } = [];
    public PresetGraphics Graphics { get; set; }
    /// <summary>The exact graphics settings, when Graphics is Saved.</summary>
    public Dictionary<string, string> Settings { get; set; } = [];
    /// <summary>Tools and studio apps that open with this preset, by id.</summary>
    public List<string> Tools { get; set; } = [];
}

/// <summary>What a preset does to the graphics settings: nothing, one of the goals, or its own saved set.</summary>
public enum PresetGraphics { Keep, Smoother, Balanced, Sharper, Saved }

/// <summary>What the person chose for one mod.</summary>
public sealed class ModChoice
{
    public string? Name { get; set; }
    public AddonKind? Kind { get; set; }
    public string? Note { get; set; }
    public bool Favourite { get; set; }
    /// <summary>Where it came from, to look for newer versions.</summary>
    public string? Page { get; set; }
    /// <summary>The GitHub release Feather installed, and which of its files.</summary>
    public string? Release { get; set; }
    public string? Asset { get; set; }
    public bool SkipsUpdates { get; set; }
    /// <summary>A release that was tried and taken back, so it isn't offered again.</summary>
    public string? Refused { get; set; }
    /// <summary>It came from the Community folder that only FS2024 reads.</summary>
    public bool For2024 { get; set; }
    public DateTime? Added { get; set; }
}

/// <summary>A tool that follows the sim, or a program the person added.</summary>
public sealed class ToolChoice
{
    public string? Name { get; set; }
    /// <summary>Set only for programs the person added.</summary>
    public string? Path { get; set; }
    public bool Starts { get; set; }
    public bool Closes { get; set; }
}

/// <summary>A tool that was added with the link of its GitHub project.</summary>
public sealed class LinkedTool
{
    public string Repo { get; set; } = "";
    public string Name { get; set; } = "";
    public string What { get; set; } = "";
    /// <summary>Made by an organisation, whose picture is a logo and not someone's face.</summary>
    public bool Team { get; set; }
    public ToolKind Kind { get; set; }
    /// <summary>Which of the files in a release it is.</summary>
    public string Asset { get; set; } = "";
    /// <summary>The program to open, once that's known.</summary>
    public string? Program { get; set; }
    /// <summary>What Windows calls it in its list of apps, once its setup has run.</summary>
    public string InstalledName { get; set; } = "";
    /// <summary>The apps that were in that list before its setup ran, to see which one is new.</summary>
    public List<string>? Before { get; set; }
    /// <summary>The release that's in the Feather folder, for one without a setup.</summary>
    public string? Release { get; set; }
}

public enum Look { Windows, Light, Dark }

public enum TextSize { Windows, Normal, Large, Larger }

/// <summary>What Feather remembers between runs.</summary>
public sealed class State
{
    /// <summary>The sim's settings file, when the person pointed it out.</summary>
    public string? CustomConfig { get; set; }
    /// <summary>The folder around the Community folder the person chose. Null means the one the sim itself names.</summary>
    public string? PackagesPath { get; set; }
    public string? LibraryPath { get; set; }
    public List<Preset> Presets { get; set; } = [];
    public string? ActivePreset { get; set; }
    /// <summary>Mods that live outside the library and were linked by another tool.</summary>
    public List<string> Elsewhere { get; set; } = [];
    public Goal Goal { get; set; } = Goal.Balanced;
    /// <summary>The person likes their own graphics settings, so don't flag them before a flight.</summary>
    public bool KeepOwnSettings { get; set; }
    /// <summary>Settings where the person picked something other than the suggestion.</summary>
    public Dictionary<string, string> OwnChoices { get; set; } = [];
    /// <summary>Pictures the person chose, by mod folder name.</summary>
    public Dictionary<string, string> Pictures { get; set; } = [];
    /// <summary>Where downloads from Get mods go. Null means the PC's own Downloads folder.</summary>
    public string? DownloadFolder { get; set; }
    /// <summary>File finished downloads in the library and delete the archive.</summary>
    public bool OrganisesDownloads { get; set; } = true;
    /// <summary>The first-start setup was finished or skipped.</summary>
    public bool IsSetUp { get; set; }
    public Look Look { get; set; }
    /// <summary>File mods in a folder for each kind.</summary>
    public bool SortsMods { get; set; } = true;
    public bool ChecksUpdates { get; set; } = true;
    /// <summary>Looks for newer versions of Feather itself.</summary>
    public bool ChecksSelf { get; set; } = true;
    /// <summary>The newer Feather that was announced, so it happens once.</summary>
    public string? ToldVersion { get; set; }
    /// <summary>The version that ran last, to notice an update.</summary>
    public string? RanVersion { get; set; }
    public Dictionary<string, ModChoice> Mods { get; set; } = [];
    public Dictionary<string, ToolChoice> Tools { get; set; } = [];
    /// <summary>Tools added with a link, by id.</summary>
    public Dictionary<string, LinkedTool> LinkedTools { get; set; } = [];
    public bool BlocksAds { get; set; } = true;
    /// <summary>Sites the person wants to see ads on.</summary>
    public List<string> AdsAllowedOn { get; set; } = [];
    /// <summary>Skips the sim's logos and intro video.</summary>
    public bool QuickStart { get; set; } = true;
    /// <summary>Closing the window leaves Feather by the clock, so tools can still follow the sim.</summary>
    public bool RunsInBackground { get; set; } = true;
    public bool ToldAboutBackground { get; set; }
    /// <summary>Counts frames while flying, to show whether a change helped.</summary>
    public bool WatchesFrames { get; set; } = true;
    /// <summary>Keeps the version an update replaces.</summary>
    public bool KeepsPrevious { get; set; } = true;
    public string? SimBriefName { get; set; }
    /// <summary>Lets the colours of pictures fall over the window.</summary>
    public bool TakesColours { get; set; } = true;
    /// <summary>The page Feather opens on: Home, Library or Get mods.</summary>
    public int OpensOn { get; set; }
    /// <summary>Says things by the clock while the window is closed.</summary>
    public bool TellsByClock { get; set; } = true;
    /// <summary>When everything was last saved in a backup file.</summary>
    public DateTime? BackedUp { get; set; }
    public TextSize TextSize { get; set; }
    /// <summary>The mods to put back after one flight without any.</summary>
    public List<string>? Parked { get; set; }
    /// <summary>Studio apps the person pointed out, by studio.</summary>
    public Dictionary<string, string> Studios { get; set; } = [];
    /// <summary>The crash whose note was put away.</summary>
    public DateTime? SeenCrash { get; set; }
    /// <summary>The search for a mod that crashes the sim, while one is going on.</summary>
    public Hunt? Hunt { get; set; }
    public string? DriverVersion { get; set; }
    public DateTime? DriverSince { get; set; }

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static State Load(Env env)
    {
        var file = FileFor(env);
        var last = file + ".last";
        if (Read(file) is { } state)
        {
            // The last one that could be read, for when a power cut or a full drive spoils the next.
            try { File.Copy(file, last, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Only a spare. */ }
            return state;
        }
        // Keep the unreadable file for recovery rather than overwriting it.
        if (File.Exists(file)) File.Move(file, file + ".unreadable", overwrite: true);
        return Read(last) ?? new State();
    }

    private static State? Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<State>(File.ReadAllText(file), Json)?.Whole() : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>Lists that are missing in the file become empty ones, so the rest of Feather needn't ask.</summary>
    internal State Whole()
    {
        static List<T> All<T>(List<T>? list) where T : class => list is null ? [] : list.Contains(null!) ? [.. list.Where(i => i is not null)] : list;
        static Dictionary<string, T> Each<T>(Dictionary<string, T>? map) where T : class => map is null ? [] : map.ContainsValue(null!) ? map.Where(p => p.Value is not null).ToDictionary() : map;
        (Presets, Elsewhere, AdsAllowedOn) = (All(Presets), All(Elsewhere), All(AdsAllowedOn));
        (OwnChoices, Pictures, Studios) = (Each(OwnChoices), Each(Pictures), Each(Studios));
        (Mods, Tools, LinkedTools) = (Each(Mods), Each(Tools), Each(LinkedTools));
        foreach (var preset in Presets) (preset.Id, preset.Name, preset.Addons, preset.Tools, preset.Settings) = (preset.Id ?? Guid.NewGuid().ToString("N"), preset.Name ?? "", All(preset.Addons), All(preset.Tools), Each(preset.Settings));
        foreach (var tool in LinkedTools.Values) (tool.Repo, tool.Name, tool.What, tool.Asset, tool.InstalledName) = (tool.Repo ?? "", tool.Name ?? "", tool.What ?? "", tool.Asset ?? "", tool.InstalledName ?? "");
        if (Hunt is { } hunt) (hunt.Before, hunt.Suspects, hunt.Trying, hunt.Cleared) = (All(hunt.Before), All(hunt.Suspects), All(hunt.Trying), All(hunt.Cleared));
        return this;
    }

    public void Save(Env env)
    {
        Directory.CreateDirectory(env.Data);
        var file = FileFor(env);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(this, Json));
        File.Move(file + ".tmp", file, overwrite: true);
    }

    private static string FileFor(Env env) => Path.Combine(env.Data, "state.json");
}
