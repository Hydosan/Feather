using System.Globalization;

namespace Feather.Core;

public enum Goal { Smoother, Balanced, Sharper }

public enum Load { Processor, GraphicsCard, VideoMemory, Both }

public sealed record Choice(string Value, string Label);

public sealed record Setting(string Id, string Label, Load Load, string Why, string Path, Choice[] Choices);

public sealed record TuneRow(Setting Setting, string Current, string Recommended)
{
    public bool Changed => !Tuner.SameValue(Current, Recommended);
    public string CurrentLabel => Tuner.Label(Setting, Current);
}

public sealed record TunePlan(Goal Goal, IReadOnlyList<TuneRow> Rows, IReadOnlyList<Setting> Missing);

public sealed record Backup(string File, DateTime At);

/// <summary>
/// Picks FS2024 graphics settings for a PC and writes them to UserCfg.opt.
/// Key names and value scales come from real FS2024 files. Costs quoted in the
/// explanations come from published community benchmarks, not from Feather.
/// </summary>
public sealed class Tuner(Env env, SimInstall install)
{
    private readonly string _config = install.ConfigPath ?? throw new InvalidOperationException("Feather doesn't know where the sim keeps its settings.");
    private static readonly Choice[] Levels = [new("0", "Low"), new("1", "Medium"), new("2", "High"), new("3", "Ultra")];
    private static readonly Choice[] ThreeLevels = Levels[..3];
    private static readonly Choice[] LevelsOrOff = [new("-1", "Off"), .. ThreeLevels];
    private static readonly Choice[] Switch = [new("0", "Off"), new("1", "On")];
    private static readonly Choice[] Detail = [.. new[] { 50, 75, 100, 125, 150, 200, 250, 300, 400 }.Select(n =>
        new Choice((n / 100.0).ToString("0.00", CultureInfo.InvariantCulture), n.ToString(CultureInfo.InvariantCulture)))];

    private static Choice[] Sizes(params int[] sizes) => [.. sizes.Select(s => new Choice($"{s}", $"{s}"))];

    public static readonly Setting[] Catalog =
    [
        new("dlss", "DLSS mode", Load.GraphicsCard, "Draws fewer pixels and rebuilds the rest. The biggest single gain on an RTX card.", "Video/DLSSMode",
            [new("AUTO", "Auto"), new("PERFORMANCE", "Performance"), new("BALANCED", "Balanced"), new("QUALITY", "Quality"), new("DLAA", "DLAA")]),
        new("tlod", "Terrain detail distance", Load.Both, "The heaviest setting in the sim. Above 250 it also fills video memory and RAM.", "Graphics/Terrain/LoDFactor", Detail),
        new("olod", "Object detail distance", Load.Processor, "How far away buildings and airport objects stay detailed.", "Graphics/ObjectsLoD/LoDFactor", Detail),
        // The sim stores texture quality upside down: 0 is Ultra.
        new("textures", "Texture resolution", Load.VideoMemory, "Ultra needs about 2 GB more video memory than Medium. Running out causes stutter.", "Graphics/Texture/Quality",
            [new("3", "Low"), new("2", "Medium"), new("1", "High"), new("0", "Ultra")]),
        new("clouds", "Clouds", Load.GraphicsCard, "Ultra costs about 5% more than Medium, and far more inside thick cloud.", "Graphics/VolumetricClouds/Quality", Levels),
        new("rtshadows", "Ray-traced shadows", Load.GraphicsCard, "Costs about 12% of your frame rate.", "Graphics/RaytracedShadows/Enabled", Switch),
        new("displacement", "Ground displacement", Load.Both, "Adds bumps to rocks and soil close up. Costs about 10% of your frame rate.", "Graphics/DisplacementMapping/Enabled", Switch),
        new("windshield", "Windshield effects", Load.Both, "High costs about 7% more than Medium.", "Graphics/WindShield/Quality", ThreeLevels),
        new("trees", "Trees", Load.Both, "Ultra costs about 5% more than Medium, and more over dense forest.", "Graphics/Procedural/TreesQuality", Levels),
        new("grass", "Grass and bushes", Load.GraphicsCard, "Ultra costs about 3% more than Medium.", "Graphics/Procedural/GrassQuality", Levels),
        new("water", "Water waves", Load.GraphicsCard, "High costs about 3% more than Medium.", "Graphics/Water/FFTSize", [new("128", "Low"), new("256", "Medium"), new("512", "High")]),
        new("ao", "Ambient occlusion", Load.GraphicsCard, "Soft shading in corners and around the cockpit. Ultra costs about 4% more than Medium.", "Graphics/SSAO/Quality", Levels),
        new("cubemaps", "Reflection detail", Load.GraphicsCard, "The largest size costs about 4% more than the smallest.", "Graphics/ReflectionProbe/Size", Sizes(128, 192, 256, 384)),
        new("shadowmaps", "Shadow sharpness", Load.GraphicsCard, "Barely affects frame rate, so it can stay fairly high.", "Graphics/Shadows/Size", Sizes(768, 1024, 1536, 2048)),
        new("terrainshadows", "Mountain shadows", Load.VideoMemory, "Uses up to 0.4 GB of video memory.", "Graphics/HeightFieldShadows/Size", Sizes(256, 512, 1024)),
        new("precache", "Terrain loaded behind you", Load.VideoMemory, "Ultra holds about 0.7 GB more than Medium. Lower means a brief blur when you look around quickly.", "Graphics/OffscreenTerrainPreCaching/Quality", Levels),
        new("anisotropy", "Runway and road sharpness", Load.GraphicsCard, "Keeps surfaces sharp at shallow angles at almost no cost.", "Graphics/Texture/MaxAnisotropy",
            [new("1", "Off"), new("2", "2x"), new("4", "4x"), new("8", "8x"), new("16", "16x")]),
        new("aitraffic", "Aircraft traffic", Load.Processor, "Every aircraft nearby adds work for the processor.", "Graphics/Traffic/AircraftTrafficQuantity", LevelsOrOff),
        new("parked", "Parked aircraft", Load.Processor, "Mostly felt at large airports.", "Graphics/Traffic/ParkedAircraftQuantity", LevelsOrOff),
        new("roads", "Road traffic", Load.Processor, "Moving cars. Easy to miss from the air.", "Graphics/Traffic/RoadQuality", LevelsOrOff),
        new("fauna", "Animals", Load.Processor, "Some pilots report stutter near herds.", "Graphics/Fauna/Quantity", LevelsOrOff),
        new("glass", "Cockpit screen refresh", Load.Processor, "High costs about 1.5% more than Medium.", "Graphics/GlassCockpitsRefreshRate/Quality", ThreeLevels),
    ];

    // One column per graphics card tier: under 6 GB, 6 GB, 8 to 12 GB, 16 GB, 24 GB.
    private static readonly Dictionary<string, string[]> Table = new()
    {
        ["tlod"] = ["0.50", "1.00", "1.50", "2.00", "3.00"],
        ["olod"] = ["0.50", "1.00", "1.00", "1.50", "2.00"],
        ["clouds"] = ["0", "1", "2", "2", "3"],
        ["rtshadows"] = ["0", "0", "0", "0", "1"],
        ["displacement"] = ["0", "0", "0", "0", "1"],
        ["windshield"] = ["1", "1", "1", "1", "2"],
        ["trees"] = ["0", "1", "1", "2", "3"],
        ["grass"] = ["0", "1", "1", "1", "2"],
        ["water"] = ["128", "256", "256", "256", "512"],
        ["ao"] = ["0", "1", "2", "2", "2"],
        ["cubemaps"] = ["128", "128", "192", "256", "384"],
        ["shadowmaps"] = ["1024", "1024", "1536", "2048", "2048"],
        ["terrainshadows"] = ["256", "256", "512", "512", "1024"],
        ["precache"] = ["0", "0", "1", "2", "3"],
        ["anisotropy"] = ["8", "16", "16", "16", "16"],
        ["aitraffic"] = ["-1", "0", "1", "2", "2"],
        ["parked"] = ["0", "0", "1", "2", "2"],
        ["roads"] = ["0", "0", "1", "1", "2"],
        ["fauna"] = ["-1", "-1", "-1", "0", "1"],
        ["glass"] = ["0", "1", "1", "2", "2"],
    };

    public static int Tier(Hardware hw) => hw.VramGB switch
    {
        // Cards report slightly less than the number on the box.
        >= 23 => 4,
        >= 15 => 3,
        >= 7.5 => 2,
        >= 5.5 => 1,
        _ => 0,
    };

    public static Dictionary<string, string> Recommend(Hardware hw, Goal goal)
    {
        var tier = Tier(hw);
        var shifted = Math.Clamp(tier + goal switch { Goal.Smoother => -1, Goal.Sharper => 1, _ => 0 }, 0, 4);
        var pick = Table.ToDictionary(t => t.Key, t => t.Value[shifted]);

        // Texture size follows the card's memory, never the goal alone: overflowing it always stutters.
        var textures = hw.VramGB switch { >= 15 => 0, >= 9.5 => 1, >= 5.5 => 2, _ => 3 };
        if (goal == Goal.Smoother) textures = Math.Min(3, textures + 1);
        pick["textures"] = $"{textures}";

        // Detail distance and traffic lean on the processor and RAM, whatever the graphics card.
        var tlod = double.Parse(pick["tlod"], CultureInfo.InvariantCulture);
        if (hw.RamGB < 20) tlod = Math.Min(tlod, 1.5);
        if (hw.Cores < 6)
        {
            tlod = Math.Min(tlod, 1.0);
            pick["aitraffic"] = "-1";
            pick["roads"] = "-1";
        }
        pick["tlod"] = tlod.ToString("0.00", CultureInfo.InvariantCulture);

        if (hw.Rtx)
        {
            string[] modes = ["PERFORMANCE", "BALANCED", "QUALITY", "DLAA"];
            var mode = tier switch { 0 or 1 => 1, 2 or 3 => 2, _ => 3 };
            if (hw.Height >= 2000) mode--;
            mode += goal switch { Goal.Smoother => -1, Goal.Sharper => 1, _ => 0 };
            pick["dlss"] = modes[Math.Clamp(mode, 0, 3)];
        }
        return pick;
    }

    public TunePlan Plan(Hardware hw, Goal goal)
    {
        var cfg = UserCfg.Load(_config);
        var pick = Recommend(hw, goal);
        var rows = new List<TuneRow>();
        var missing = new List<Setting>();
        foreach (var setting in Catalog)
        {
            if (!pick.TryGetValue(setting.Id, out var value)) continue;
            if (cfg.Get(setting.Path) is { } current) rows.Add(new TuneRow(setting, current, value));
            else missing.Add(setting);
        }
        return new TunePlan(goal, rows, missing);
    }

    /// <summary>The value the sim uses now for every setting Feather knows.</summary>
    public Dictionary<string, string> Current()
    {
        var cfg = UserCfg.Load(_config);
        return Catalog.Select(s => (s.Id, Value: cfg.Get(s.Path))).Where(s => s.Value is not null).ToDictionary(s => s.Id, s => s.Value!);
    }

    /// <summary>The ones in a saved set that differ from now, that this sim has, and that are real choices.</summary>
    public Dictionary<string, string> Differing(IReadOnlyDictionary<string, string> saved)
    {
        var now = Current();
        return saved.Where(s => now.TryGetValue(s.Key, out var value) && !SameValue(value, s.Value) && Catalog.Single(c => c.Id == s.Key).Choices.Any(c => SameValue(c.Value, s.Value))).ToDictionary();
    }

    /// <summary>Backs up the config, then writes the values. Returns the backup.</summary>
    public Backup Apply(IReadOnlyDictionary<string, string> values)
    {
        if (!env.IsTest && Sim.IsRunning())
            throw new InvalidOperationException("Close the sim first. It overwrites its settings file when it exits.");
        if (File.GetAttributes(_config).HasFlag(FileAttributes.ReadOnly))
            throw new InvalidOperationException("Your UserCfg.opt is marked read-only, so nothing was changed. Clear that in its file properties, then try again.");

        var cfg = UserCfg.Load(_config);
        foreach (var (id, value) in values)
        {
            var setting = Catalog.Single(s => s.Id == id);
            if (!setting.Choices.Any(c => SameValue(c.Value, value))) throw new ArgumentException($"{value} isn't a choice for {setting.Label}.");
            cfg.Set(setting.Path, value);
            // The mode is ignored unless DLSS is also the chosen method.
            if (id == "dlss") cfg.Set("Video/AntiAliasing", "DLSS");
        }
        if (values.Keys.Any(k => k != "dlss")) cfg.Set("Graphics/Preset", "Custom");

        var backup = MakeBackup();
        cfg.Save(_config);
        return backup;
    }

    private string BackupDir => Path.Combine(env.Data, "backups");

    private Backup MakeBackup()
    {
        Directory.CreateDirectory(BackupDir);
        var now = DateTime.Now;
        var file = Path.Combine(BackupDir, $"UserCfg {now:yyyy-MM-dd HH-mm-ss-fff}.opt");
        File.Copy(_config, file);
        return new Backup(file, now);
    }

    public List<Backup> Backups() => Directory.Exists(BackupDir)
        ? [.. new DirectoryInfo(BackupDir).EnumerateFiles("UserCfg *.opt").OrderByDescending(f => f.Name).Select(f => new Backup(f.FullName, f.CreationTime))]
        : [];

    /// <summary>Puts a backup in place. The current file is backed up first, so this can be undone too.</summary>
    public void Restore(Backup backup)
    {
        if (!env.IsTest && Sim.IsRunning())
            throw new InvalidOperationException("Close the sim first. It overwrites its settings file when it exits.");
        var cfg = UserCfg.Load(backup.File);
        MakeBackup();
        cfg.Save(_config);
    }

    public static bool SameValue(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
        double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
        double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && Math.Abs(x - y) < 0.0001;

    public static string Label(Setting setting, string value)
    {
        if (setting.Choices.FirstOrDefault(c => SameValue(c.Value, value)) is { } choice) return choice.Label;
        return setting.Choices == Detail && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            ? Math.Round(n * 100).ToString(CultureInfo.InvariantCulture)
            : value;
    }
}
