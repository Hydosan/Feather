using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Feather.Core;

public enum AddonKind { Aircraft, Airport, Scenery, Livery, Other }

public enum Place
{
    /// <summary>In the Feather library, linked into Community when on.</summary>
    Library,
    /// <summary>A real folder sitting in Community.</summary>
    Community,
    /// <summary>Linked from some other folder, usually by another mod linker.</summary>
    Elsewhere,
    /// <summary>Bought or downloaded in the sim itself. Feather shows these and never changes them.</summary>
    Marketplace,
}

public enum ProblemKind { BrokenLink, Nested, NoLayout, BadManifest, Conflict, NeedsMissing, NeedsOff }

public sealed record Problem(ProblemKind Kind, string Text, IReadOnlyList<string> Others)
{
    public Problem(ProblemKind kind, string text) : this(kind, text, []) { }
}

public sealed class Addon
{
    /// <summary>Folder name, which is how the sim identifies a package.</summary>
    public required string Id { get; init; }
    public required string Path { get; init; }
    public required Place Place { get; init; }
    public bool Enabled { get; set; }
    public AddonKind Kind { get; init; }
    public required string Title { get; init; }
    /// <summary>What the package itself says, when the person chose something else.</summary>
    public AddonKind OwnKind { get; init; }
    public string OwnTitle { get; init; } = "";
    public string Creator { get; init; } = "";
    public string Version { get; init; } = "";
    public string MinSim { get; init; } = "";
    public BuiltFor For { get; init; }
    /// <summary>It has a manifest.json, but not one from a flight simulator.</summary>
    public bool IsForeign { get; init; }
    public long Size { get; init; }
    public int Files { get; init; }
    public DateTime Modified { get; init; }
    public string? Thumb { get; init; }
    /// <summary>Its place in one of the sim's two Community folders while it's on.</summary>
    public string? Entry { get; init; }
    /// <summary>Other packages it says it can't work without.</summary>
    public IReadOnlyList<string> Needs { get; init; } = [];
    /// <summary>The aircraft folders it holds, which is what liveries refer to.</summary>
    public IReadOnlyList<string> Airframes { get; init; } = [];
    /// <summary>For a livery, the aircraft folder it paints.</summary>
    public string? Paints { get; init; }
    public List<Problem> Problems { get; } = [];
    /// <summary>One number for each file the sim loads from it. The names themselves would fill the memory in a large library.</summary>
    internal ulong[] Marks { get; init; } = [];

    /// <summary>A fresh copy, without problems found by comparing mods with each other.</summary>
    internal Addon As(Place place, bool enabled, ModChoice? choice, string? entry = null)
    {
        var copy = new Addon
        {
            Id = Id, Path = Path, Place = place, Enabled = enabled, Creator = Creator, Version = Version,
            Kind = choice?.Kind ?? Kind, Title = choice?.Name is { Length: > 0 } name ? name : Title, OwnKind = Kind, OwnTitle = Title,
            MinSim = MinSim, For = For, IsForeign = IsForeign, Size = Size, Files = Files, Modified = Modified, Thumb = Thumb, Marks = Marks, Entry = entry, Needs = Needs, Airframes = Airframes, Paints = Paints,
        };
        copy.Problems.AddRange(Problems);
        return copy;
    }
}

/// <summary>A removed mod that can still come back. Held is where its files wait, Entry where it was linked.</summary>
public sealed record Aside(string Id, string Path, string? Held, string? Entry);

/// <summary>Reads packages and switches them on and off with links in the Community folder.</summary>
public sealed partial class Library(SimInstall? install, string root, State state, Action<string> recycle)
{
    private const int MaxDepth = 4;
    private readonly ConcurrentDictionary<string, (DateTime Manifest, DateTime Layout, Addon Addon)> _read = new(StringComparer.OrdinalIgnoreCase);

    public string Root { get; } = root;
    /// <summary>Null when the sim isn't on this PC. Mods can still be collected, but not switched on.</summary>
    public string? Community { get; } = install?.Community;

    /// <summary>The older folder that both sims share, and the one only FS2024 reads, when it's there.</summary>
    private IEnumerable<string> Communities => install is null ? [] : Directory.Exists(install.Community2024) ? [install.Community, install.Community2024] : [install.Community];

    /// <summary>Where a mod is switched on: the place it has now, else the folder it came from.</summary>
    internal string EntryFor(string id) => Communities.Select(c => System.IO.Path.Combine(c, id)).FirstOrDefault(System.IO.Path.Exists)
        ?? System.IO.Path.Combine(state.Mods.GetValueOrDefault(id)?.For2024 == true ? Communities.Last() : Community!, id);

    /// <summary>Where a mod is filed: one folder for each kind, so the library is easy to look through.</summary>
    public string HomeFor(Addon addon) => HomeFor(addon.Id, addon.Kind);
    private string HomeFor(string id, AddonKind kind) => state.SortsMods ? System.IO.Path.Combine(Root, FolderName(kind), id) : System.IO.Path.Combine(Root, id);

    /// <summary>A package as the person set it up before, so an update keeps its name and place.</summary>
    public Addon Chosen(Addon addon) => addon.As(addon.Place, addon.Enabled, state.Mods.GetValueOrDefault(addon.Id), addon.Entry);

    public const string ToolsFolder = "Tools";

    public static string FolderName(AddonKind kind) => kind switch
    {
        AddonKind.Aircraft => "Aircraft",
        AddonKind.Airport => "Airports",
        AddonKind.Scenery => "Scenery",
        AddonKind.Livery => "Liveries",
        _ => "Extras",
    };

    /// <summary>Makes the Feather folder, with a place for each kind of mod and one for tools.</summary>
    public void MakeFolders()
    {
        Directory.CreateDirectory(Root);
        if (!state.SortsMods) return;
        foreach (var name in Enum.GetValues<AddonKind>().Select(FolderName).Append(ToolsFolder)) Directory.CreateDirectory(System.IO.Path.Combine(Root, name));
    }

    /// <summary>Moves library mods into the folder for their kind. Ones that are on stay on. Returns how many moved.</summary>
    public int Sort(IEnumerable<Addon> addons, IProgress<double>? progress = null)
    {
        var moves = addons.Where(a => a.Place == Place.Library && Directory.Exists(a.Path) && !Paths.Same(a.Path, HomeFor(a)) && !Path.Exists(HomeFor(a))).ToList();
        var done = 0;
        foreach (var addon in moves)
        {
            var home = HomeFor(addon);
            var link = Community is null ? null : EntryFor(addon.Id);
            var linked = link is not null && Junction.Is(link) && Junction.Target(link) is { } target && Paths.Same(target, addon.Path);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(home)!);
            if (linked) Junction.Remove(link!);
            try
            {
                Directory.Move(addon.Path, home);
            }
            catch
            {
                if (linked) Junction.Create(link!, addon.Path);
                throw;
            }
            if (linked) Junction.Create(link!, home);
            // The person's own grouping folders go once they're empty, but never one Feather made.
            for (var left = System.IO.Path.GetDirectoryName(addon.Path)!; Paths.Inside(Root, left) && !Paths.Same(Root, left) && !Directory.EnumerateFileSystemEntries(left).Any(); left = System.IO.Path.GetDirectoryName(left)!)
            {
                if (Paths.Same(System.IO.Path.GetDirectoryName(left)!, Root) && Enum.GetValues<AddonKind>().Select(FolderName).Contains(System.IO.Path.GetFileName(left), StringComparer.OrdinalIgnoreCase)) break;
                Directory.Delete(left);
            }
            done++;
            progress?.Report(done / (double)moves.Count);
        }
        return done;
    }

    /// <summary>Files inside a mod that hold its settings, closest to the top first.</summary>
    public static List<string> SettingsFiles(Addon addon) => !Directory.Exists(addon.Path) ? [] : [.. Directory.EnumerateFiles(addon.Path, "*", Files.Walk)
        .Where(f => SettingsFile().IsMatch(System.IO.Path.GetFileName(f)))
        .OrderBy(f => f.Count(c => c == '\\')).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).Take(60)];

    private bool Owns(string id) => Owned().Any(p => System.IO.Path.GetFileName(p).Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Packages in the library. Tools keep their own files, so their folder is skipped.</summary>
    private IEnumerable<string> Owned() => FindPackages(Root).Where(p => !Paths.Inside(System.IO.Path.Combine(Root, ToolsFolder), p));

    public List<Addon> Scan(IProgress<double>? progress = null)
    {
        var linked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var addons = new List<Addon>();
        var toRead = new List<(string Path, Place Place, string? Entry)>();

        foreach (var entry in Communities.SelectMany(Children))
        {
            var target = Junction.Target(entry);
            if (target is null)
            {
                toRead.Add((entry, Place.Community, entry));
            }
            else if (!Directory.Exists(target))
            {
                addons.Add(Broken(entry, target));
            }
            else
            {
                linked[System.IO.Path.GetFullPath(target)] = entry;
            }
        }

        var owned = Owned().ToList();
        foreach (var path in owned) toRead.Add((path, Place.Library, linked.Remove(path, out var entry) ? entry : null));
        foreach (var (path, entry) in linked) toRead.Add((path, Place.Elsewhere, entry));
        foreach (var path in state.Elsewhere.Where(p => !linked.ContainsKey(p) && !owned.Contains(p, StringComparer.OrdinalIgnoreCase) && Directory.Exists(p)))
            toRead.Add((path, Place.Elsewhere, null));

        var read = 0;
        addons.AddRange(toRead.AsParallel().Select(r =>
        {
            var addon = ReadCached(r.Path, r.Place, r.Entry is not null, r.Entry);
            progress?.Report(Interlocked.Increment(ref read) / (double)toRead.Count);
            return addon;
        }));
        MarkConflicts(addons);
        MarkNeeds(addons, OfficialNames());
        return [.. addons.OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Package folders below a root, without descending into packages or links.</summary>
    public static IEnumerable<string> FindPackages(string root, int depth = MaxDepth)
    {
        foreach (var dir in Children(root))
        {
            if (Junction.Is(dir)) continue;
            if (IsPackage(dir)) yield return dir;
            else if (depth > 1)
                foreach (var inner in FindPackages(dir, depth - 1)) yield return inner;
        }
    }

    public static bool IsPackage(string dir) => File.Exists(System.IO.Path.Combine(dir, "manifest.json"));

    // Everything in a folder, except what Windows won't let anyone look into.
    private static readonly EnumerationOptions Readable = new() { AttributesToSkip = 0, IgnoreInaccessible = true };

    private static IEnumerable<string> Children(string? dir) => Directory.Exists(dir)
        ? Directory.EnumerateDirectories(dir, "*", Readable).Where(d => System.IO.Path.GetFileName(d) is var name && !name.StartsWith('.') && name != "__MACOSX") // Macs leave a shadow copy in their zips.
            .Select(System.IO.Path.GetFullPath)
        : [];

    private static Addon Broken(string link, string target)
    {
        var id = System.IO.Path.GetFileName(link);
        var addon = new Addon { Id = id, Path = target, Place = Place.Elsewhere, Enabled = true, Title = id, Kind = AddonKind.Other, Entry = link };
        addon.Problems.Add(new Problem(ProblemKind.BrokenLink, $"Its files are gone. The link still points to {target}."));
        return addon;
    }

    /// <summary>Parsing every layout.json again on each switch would be slow in a large library.</summary>
    private Addon ReadCached(string path, Place place, bool enabled, string? entry = null)
    {
        var manifest = File.GetLastWriteTimeUtc(System.IO.Path.Combine(path, "manifest.json"));
        var layout = File.GetLastWriteTimeUtc(System.IO.Path.Combine(path, "layout.json"));
        if (!IsPackage(path) || !_read.TryGetValue(path, out var known) || known.Manifest != manifest || known.Layout != layout)
        {
            known = (manifest, layout, ReadOrSay(path, place, enabled, out var failed));
            if (!failed) _read[path] = known;
        }
        return known.Addon.As(place, enabled, state.Mods.GetValueOrDefault(known.Addon.Id), entry);
    }

    /// <summary>One mod that can't be read shouldn't keep the rest from showing.</summary>
    private static Addon ReadOrSay(string path, Place place, bool enabled, out bool failed)
    {
        failed = false;
        try { return Read(path, place, enabled); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            failed = true; // Not remembered, so the next look tries again.
            var id = System.IO.Path.GetFileName(path);
            var addon = new Addon { Id = id, Path = path, Place = place, Enabled = enabled, Title = id, Kind = AddonKind.Other };
            addon.Problems.Add(new Problem(ProblemKind.BadManifest, "Windows won't let Feather read its files. Another program may be using them, or they belong to another user of this PC."));
            return addon;
        }
    }

    public static Addon Read(string path, Place place, bool enabled)
    {
        var problems = new List<Problem>();
        var id = System.IO.Path.GetFileName(path);
        string title = id, creator = "", version = "", minSim = "", type = "";
        var built = BuiltFor.Unsaid;
        long size = 0;
        var needs = new List<string>();

        if (IsPackage(path))
        {
            try
            {
                using var doc = ReadJson(System.IO.Path.Combine(path, "manifest.json"));
                var m = doc.RootElement;
                title = Text(m, "title") is { Length: > 0 } t ? t : id;
                creator = Text(m, "creator") is { Length: > 0 } c ? c : Text(m, "manufacturer");
                version = Text(m, "package_version");
                minSim = Text(m, "minimum_game_version");
                type = Text(m, "content_type");
                built = SimOf(Text(m, "builder"), minSim, Text(m, "minimum_compatibility_version"));
                if (m.TryGetProperty("dependencies", out var list) && list.ValueKind == JsonValueKind.Array)
                    needs.AddRange(list.EnumerateArray().Select(d => Text(d, "name")).Where(n => n.Length > 0 && !n.Equals(id, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                problems.Add(new Problem(ProblemKind.BadManifest, "Its manifest.json can't be read, so the sim may skip it. Installing it again usually fixes this."));
            }
        }
        else
        {
            var inner = FindPackages(path).ToList();
            problems.Add(inner.Count > 0
                ? new Problem(ProblemKind.Nested, "It was unpacked one folder too deep, so the sim can't see it.")
                : new Problem(ProblemKind.BadManifest, "It has no manifest.json, so the sim ignores it."));
        }

        var contents = new List<string>();
        var layout = System.IO.Path.Combine(path, "layout.json");
        if (File.Exists(layout))
        {
            try
            {
                using var doc = ReadJson(layout);
                if (doc.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    foreach (var file in content.EnumerateArray())
                    {
                        contents.Add(Text(file, "path").Replace('\\', '/'));
                        if (file.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes)) size += bytes;
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                problems.Add(new Problem(ProblemKind.NoLayout, "Its layout.json can't be read, so the sim won't load its files."));
            }
        }
        else if (IsPackage(path))
        {
            problems.Add(new Problem(ProblemKind.NoLayout, "It has no layout.json, so the sim won't load its files."));
        }

        var name = Whitespace().Replace(title, " ").Trim();
        var kind = KindOf(type, contents, id, name);
        var addon = new Addon
        {
            Id = id,
            Path = path,
            Place = place,
            Enabled = enabled,
            Title = name,
            Creator = creator.Trim(),
            Version = version,
            MinSim = minSim,
            For = built,
            IsForeign = problems.Count > 0 && version.Length + minSim.Length + type.Length == 0 && IsPackage(path) && !File.Exists(layout) && problems.All(p => p.Kind != ProblemKind.BadManifest),
            Kind = kind,
            Size = size,
            Files = contents.Count,
            Modified = Directory.GetLastWriteTime(path),
            Marks = [.. contents.Select(Mark)],
            Thumb = FindThumb(path, contents),
            Needs = needs,
            Airframes = [.. contents.Select(c => Airframe().Match(c)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase)],
            Paints = kind == AddonKind.Livery ? PaintedBy(path, contents) : null,
        };
        addon.Problems.AddRange(problems);
        return addon;
    }

    /// <summary>
    /// The tools that come with FS2024 write their name in the manifest. FS2020's never did, but its versions ran from 1.7
    /// to 1.39, and FS2024 has yet to reach 1.10. In between nobody can tell, so that stays unsaid.
    /// </summary>
    internal static BuiltFor SimOf(string builder, string minSim, string compatible)
    {
        if (builder.Contains("2024") || compatible.Length > 0) return BuiltFor.Fs2024;
        if (builder.Contains("2020")) return BuiltFor.Fs2020;
        return System.Version.TryParse(minSim, out var version) && version.Major == 1 && version.Minor >= 10 ? BuiltFor.Fs2020 : BuiltFor.Unsaid;
    }

    /// <summary>Whether a file in a package is its preview picture.</summary>
    internal static bool IsThumb(string file) => Thumbnail().IsMatch(file);

    private static JsonDocument ReadJson(string path) => JsonDocument.Parse(
        File.ReadAllText(path), // ReadAllText strips the byte order mark many packages carry.
        new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static AddonKind KindOf(string type, List<string> contents, string id, string title)
    {
        switch (type.ToUpperInvariant())
        {
            case "LIVERY": return AddonKind.Livery;
            case "SCENERY": return Icao(id, title) is null && !AirportWord().IsMatch(id + " " + title) ? AddonKind.Scenery : AddonKind.Airport;
            case "AIRCRAFT":
                // Older liveries call themselves aircraft but ship textures without a 3D model.
                return contents.Count == 0 || contents.Any(c => c.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase) || c.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) || c.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
                    ? AddonKind.Aircraft
                    : AddonKind.Livery;
            default: return AddonKind.Other;
        }
    }

    private static string? FindThumb(string path, List<string> contents)
    {
        var best = contents
            .Where(c => Thumbnail().IsMatch(c))
            .OrderByDescending(c => c.StartsWith("ContentInfo/", StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.Length)
            .Select(c => System.IO.Path.GetFullPath(System.IO.Path.Combine(path, c)))
            .FirstOrDefault(full => Paths.Inside(path, full) && File.Exists(full));
        if (best is not null) return best;
        // ContentInfo images are often left out of layout.json.
        var info = System.IO.Path.Combine(path, "ContentInfo");
        return Directory.Exists(info)
            ? Directory.EnumerateFiles(info, "*", SearchOption.AllDirectories).FirstOrDefault(f => Thumbnail().IsMatch(f.Replace('\\', '/')))
            : null;
    }

    /// <summary>The same number for the same file, however its name is written. With 64 bits, two different ones never meet by chance.</summary>
    internal static ulong Mark(string file)
    {
        var mark = 14695981039346656037UL;
        foreach (var letter in file) mark = (mark ^ (letter == '\\' ? '/' : char.ToUpperInvariant(letter))) * 1099511628211UL;
        return mark;
    }

    private static void MarkConflicts(List<Addon> addons)
    {
        var on = addons.Where(a => a.Enabled).ToList();

        // Two packages that ship the same file: the sim loads only one of them.
        var owner = new Dictionary<ulong, Addon>(on.Sum(a => a.Marks.Length));
        var shared = new Dictionary<(Addon, Addon), int>();
        foreach (var addon in on)
        {
            foreach (var file in addon.Marks)
            {
                if (owner.TryGetValue(file, out var first))
                {
                    if (first != addon) shared[(first, addon)] = shared.GetValueOrDefault((first, addon)) + 1;
                }
                else
                {
                    owner[file] = addon;
                }
            }
        }
        foreach (var ((a, b), count) in shared)
        {
            var files = count == 1 ? "1 file" : $"{count} files";
            a.Problems.Add(new Problem(ProblemKind.Conflict, $"Replaces {files} that {b.Title} also replaces. Only one of them will show.", [b.Id]));
            b.Problems.Add(new Problem(ProblemKind.Conflict, $"Replaces {files} that {a.Title} also replaces. Only one of them will show.", [a.Id]));
        }

        // Two versions of one airport overlap even when no file name matches.
        foreach (var group in on.Where(a => a.Kind is AddonKind.Airport or AddonKind.Scenery).GroupBy(a => Icao(a.Id, a.OwnTitle.Length > 0 ? a.OwnTitle : a.Title)).Where(g => g.Key is not null && g.Count() > 1))
        {
            foreach (var addon in group)
            {
                var others = group.Where(o => o != addon).ToList();
                addon.Problems.Add(new Problem(ProblemKind.Conflict,
                    $"{group.Key} is also in {string.Join(" and ", others.Select(o => o.Title))}. Two versions of one airport overlap.",
                    [.. others.Select(o => o.Id)]));
            }
        }
    }

    /// <summary>An airport code, only when both the title and the folder name agree on it.</summary>
    internal static string? Icao(string id, string title)
    {
        var folder = id.Split('-', '_', ' ', '.').Select(p => p.ToUpperInvariant()).ToHashSet();
        return IcaoCode().Matches(title).Select(m => m.Value).FirstOrDefault(folder.Contains);
    }

    /// <summary>Whether a mod is still where it was read, and still on or off. Much quicker than looking at all of them again.</summary>
    public bool IsStill(Addon addon) => Community is not null && Directory.Exists(addon.Path)
        && (addon.Place == Place.Community ? !Junction.Is(addon.Path) : Junction.Target(addon.Entry ?? EntryFor(addon.Id)) is var target && (target is not null && Paths.Same(target, addon.Path)) == addon.Enabled);

    public void SetEnabled(Addon addon, bool on, IProgress<double>? progress = null)
    {
        if (Community is null) throw new InvalidOperationException("Mods can be turned on once Flight Simulator is on this PC.");
        if (addon.Place == Place.Marketplace) return;
        var link = addon.Entry ?? EntryFor(addon.Id);
        if (on)
        {
            if (addon.Enabled) return;
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(link)!);
            Junction.Create(link, addon.Path);
            state.Elsewhere.RemoveAll(p => Paths.Same(p, addon.Path));
        }
        else if (Junction.Is(link))
        {
            Junction.Remove(link);
            if (addon.Place == Place.Elsewhere && Directory.Exists(addon.Path) && !state.Elsewhere.Contains(addon.Path))
                state.Elsewhere.Add(addon.Path);
        }
        else if (addon.Place == Place.Community)
        {
            MoveToLibrary(addon, progress);
        }
    }

    /// <summary>Moves a real Community folder into the library so it can be switched like the rest.</summary>
    public string MoveToLibrary(Addon addon, IProgress<double>? progress = null)
    {
        if (addon.Place != Place.Community) return addon.Path;
        var destination = HomeFor(addon);
        if (Owns(addon.Id) || Path.Exists(destination)) throw new IOException($"Your library already has a folder called {addon.Id}. Remove one of the two first.");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
        var for2024 = install is not null && Paths.Inside(install.Community2024, addon.Path);
        Files.Move(addon.Path, destination, progress);
        if (for2024) Remember(addon.Id, c => c.For2024 = true);
        return destination;
    }

    /// <summary>Fixes what can be fixed without a decision. Returns the mods it fixed.</summary>
    public List<string> Repair(IEnumerable<Addon> addons)
    {
        var done = new List<string>();
        if (Community is null) return done;
        foreach (var addon in addons)
        {
            var link = addon.Entry ?? EntryFor(addon.Id);
            if (addon.Problems.Any(p => p.Kind == ProblemKind.BrokenLink) && Junction.Is(link))
            {
                Junction.Remove(link);
                done.Add(addon.Id);
            }
            else if (addon.Problems.Any(p => p.Kind == ProblemKind.Nested) && addon.Place == Place.Community)
            {
                foreach (var inner in FindPackages(addon.Path).ToList())
                {
                    var id = System.IO.Path.GetFileName(inner);
                    var destination = HomeFor(Read(inner, Place.Library, false));
                    var innerLink = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(addon.Path)!, id);
                    // The wrapper often has the same name as the package inside it, so link only once it is gone.
                    if (Owns(id) || Path.Exists(destination) || (Path.Exists(innerLink) && !Paths.Same(innerLink, addon.Path))) continue;
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destination)!);
                    Files.Move(inner, destination, null);
                    if (!FindPackages(addon.Path).Any()) recycle(addon.Path);
                    if (!Path.Exists(innerLink)) Junction.Create(innerLink, destination);
                    done.Add(addon.Id);
                }
            }
        }
        // Turning one on can show that it needs another in turn.
        for (var round = 0; round < 5; round++)
        {
            var now = Scan();
            var off = now.SelectMany(a => a.Problems).Where(p => p.Kind == ProblemKind.NeedsOff).SelectMany(p => p.Others).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = now.Where(a => !a.Enabled && off.Contains(a.Id)).ToList();
            if (wanted.Count == 0) break;
            foreach (var addon in wanted) SetEnabled(addon, true);
            done.AddRange(wanted.Select(a => a.Id));
        }
        return [.. done.Distinct()];
    }

    /// <summary>Takes a mod out of the sim and sends its files to the Recycle Bin.</summary>
    public void Delete(Addon addon)
    {
        Unlink(addon);
        // Files another program manages are only unlinked.
        if (addon.Place is Place.Library or Place.Community && Directory.Exists(addon.Path)) recycle(addon.Path);
    }

    private void Unlink(Addon addon)
    {
        var link = Community is null ? null : addon.Entry ?? EntryFor(addon.Id);
        if (link is not null && Junction.Is(link) && Junction.Target(link) is { } target && Paths.Same(target, addon.Path)) Junction.Remove(link);
        state.Elsewhere.RemoveAll(p => Paths.Same(p, addon.Path));
    }

    // --- Removing with a way back ---

    private string AsideRoot => System.IO.Path.Combine(Root, ".removed");

    /// <summary>
    /// Takes mods out at once but keeps their files beside the library for a while. Returns what's needed to put
    /// them back. Mods on another drive go straight to the Recycle Bin, because moving those takes long.
    /// </summary>
    public List<Aside> SetAside(IEnumerable<Addon> addons)
    {
        var aside = new List<Aside>();
        foreach (var addon in addons.Where(a => a.Place != Place.Marketplace))
        {
            var (path, on) = (addon.Path, addon.Enabled);
            if (addon.Place == Place.Elsewhere || !Directory.Exists(path))
            {
                Unlink(addon);
                aside.Add(new(addon.Id, path, null, on && addon.Place == Place.Elsewhere ? addon.Entry : null));
                continue;
            }
            if (!Paths.SameVolume(path, Root))
            {
                Delete(addon);
                continue;
            }
            Unlink(addon);
            var held = System.IO.Path.Combine(AsideRoot, $"{DateTime.Now:yyyyMMddHHmmssfff}-{aside.Count}", addon.Id);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(held)!);
            Directory.Move(path, held);
            aside.Add(new(addon.Id, path, held, on && addon.Place == Place.Library ? addon.Entry : null));
        }
        return aside;
    }

    public void PutBack(IEnumerable<Aside> aside)
    {
        foreach (var mod in aside)
        {
            if (mod.Held is not null)
            {
                if (Path.Exists(mod.Path)) throw new IOException($"{mod.Id} is already there again, so the removed copy stays in the Recycle Bin.");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(mod.Path)!);
                Directory.Move(mod.Held, mod.Path);
                Directory.Delete(System.IO.Path.GetDirectoryName(mod.Held)!);
            }
            if (mod.Entry is not null && Directory.Exists(mod.Path) && !Path.Exists(mod.Entry)) Junction.Create(mod.Entry, mod.Path);
        }
    }

    /// <summary>
    /// Puts right what was left when Feather or the PC stopped in the middle of something: half-unpacked downloads go,
    /// and a mod that was being replaced or swapped comes back.
    /// </summary>
    public void Recover()
    {
        var staging = System.IO.Path.Combine(Root, ".staging");
        if (Directory.Exists(staging)) Files.DeleteTree(staging);
        var places = Communities.Append(Root).Concat(Enum.GetValues<AddonKind>().Select(kind => System.IO.Path.Combine(Root, FolderName(kind))));
        foreach (var folder in places.SelectMany(Children).Where(f => !Junction.Is(f)).ToList())
        {
            var whole = System.IO.Path.ChangeExtension(folder, null);
            if (folder.EndsWith(".moving")) recycle(folder); // The original only goes once the copy is complete.
            else if (folder.EndsWith(".replaced") && IsPackage(folder))
            {
                if (Path.Exists(whole)) recycle(folder);
                else Directory.Move(folder, whole);
            }
        }
        foreach (var swap in Children(System.IO.Path.Combine(Root, PreviousFolder)).Where(f => f.EndsWith(".swap") && IsPackage(f)).ToList())
        {
            var earlier = System.IO.Path.ChangeExtension(swap, null);
            var id = System.IO.Path.GetFileName(earlier);
            // With the earlier one still kept, this is the one that was in use.
            var home = Path.Exists(earlier) ? HomeFor(id, state.Mods.GetValueOrDefault(id)?.Kind ?? ReadOrSay(swap, Place.Library, false, out _).Kind) : earlier;
            if (Path.Exists(home))
            {
                recycle(swap);
                continue;
            }
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(home)!);
            Directory.Move(swap, home);
        }
    }

    /// <summary>Sends what was set aside to the Recycle Bin.</summary>
    public void ClearAside()
    {
        if (!Directory.Exists(AsideRoot)) return;
        foreach (var mod in Directory.EnumerateDirectories(AsideRoot).SelectMany(Directory.EnumerateDirectories).ToList()) recycle(mod);
        Files.DeleteTree(AsideRoot);
    }

    // --- The version before ---

    private string PreviousOf(string id) => System.IO.Path.Combine(Root, PreviousFolder, id);
    public const string PreviousFolder = ".previous";

    /// <summary>Keeps the version an update replaced, and drops the one before that.</summary>
    internal void KeepPrevious(string folder, string id)
    {
        if (!state.KeepsPrevious || !Paths.SameVolume(folder, Root) || !IsPackage(folder))
        {
            recycle(folder);
            return;
        }
        if (Directory.Exists(PreviousOf(id))) recycle(PreviousOf(id));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PreviousOf(id))!);
        Directory.Move(folder, PreviousOf(id));
    }

    /// <summary>Reads a mod afresh next time. Another version can carry the very same file dates.</summary>
    internal void Forget(string path) => _read.TryRemove(path, out _);

    /// <summary>The version that can be brought back, or null.</summary>
    public string? PreviousVersion(string id) => !IsPackage(PreviousOf(id)) ? null : ReadOrSay(PreviousOf(id), Place.Library, false, out _).Version is { Length: > 0 } version ? version : "the older copy";

    /// <summary>Swaps a mod with the version before it. Doing it again goes forward.</summary>
    public void RollBack(Addon addon)
    {
        if (addon.Place != Place.Library || !IsPackage(PreviousOf(addon.Id))) throw new InvalidOperationException($"There's no earlier version of {addon.Title} to go back to.");
        var swap = PreviousOf(addon.Id) + ".swap";
        // The link in Community points at the folder by name, so a mod that's on stays on.
        Directory.Move(addon.Path, swap);
        try
        {
            Directory.Move(PreviousOf(addon.Id), addon.Path);
        }
        catch
        {
            Directory.Move(swap, addon.Path);
            throw;
        }
        Directory.Move(swap, PreviousOf(addon.Id));
        Forget(addon.Path);
    }

    // A scan may be reading the choices in the background, so hand it a new list instead of changing it.
    private void Remember(string id, Action<ModChoice> change)
    {
        var choice = state.Mods.GetValueOrDefault(id) ?? new ModChoice();
        change(choice);
        state.Mods = new(state.Mods) { [id] = choice };
    }

    // --- What came with the sim ---

    /// <summary>Folders the sim manages: one for each shop it was bought from, then the packages.</summary>
    private IEnumerable<string> OfficialFolders() => install is null ? [] : new[] { "Official2024", "Official2020", "Official" }
        .SelectMany(name => Children(System.IO.Path.Combine(install.PackagesPath, name)))
        .SelectMany(dir => IsPackage(dir) ? [dir] : Children(dir));

    private HashSet<string> OfficialNames() => install is null ? [] : OfficialFolders().Concat(Children(System.IO.Path.Combine(install.PackagesPath, "StreamedPackages")))
        .Select(dir => System.IO.Path.GetFileName(dir)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Add-ons from the sim's own Marketplace, without the hundreds of parts that make up the sim.</summary>
    public List<Addon> Marketplace() => [.. OfficialFolders().Where(dir => IsPackage(dir) && !PartOfSim().IsMatch(System.IO.Path.GetFileName(dir)))
        .AsParallel().Select(dir => ReadCached(dir, Place.Marketplace, true)).OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Which aircraft each livery belongs to, by folder name.</summary>
    public static Dictionary<string, string> Wardrobe(IReadOnlyCollection<Addon> addons)
    {
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var aircraft in addons.Where(a => a.OwnKind == AddonKind.Aircraft))
            foreach (var frame in aircraft.Airframes) owners.TryAdd(frame, aircraft.Id);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var livery in addons.Where(a => a.OwnKind == AddonKind.Livery && a.Paints is not null))
            if (owners.TryGetValue(livery.Paints!, out var owner)) found[livery.Id] = owner;
        return found;
    }

    /// <summary>Liveries name their aircraft in their folder, or in the line that says which aircraft they build on.</summary>
    private static string? PaintedBy(string path, List<string> contents)
    {
        if (contents.Select(c => LiveryFolder().Match(c)).FirstOrDefault(m => m.Success) is { } native) return native.Groups[1].Value;
        foreach (var file in contents.Where(c => c.EndsWith("/aircraft.cfg", StringComparison.OrdinalIgnoreCase)).Select(c => System.IO.Path.GetFullPath(System.IO.Path.Combine(path, c))))
        {
            if (!Paths.Inside(path, file) || !File.Exists(file) || new FileInfo(file).Length > 1 << 20) continue;
            try
            {
                if (BaseAircraft().Match(File.ReadAllText(file)) is { Success: true } older) return older.Groups[1].Value;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Then it's simply shown by itself. */ }
        }
        // Older ones only add pictures to the aircraft's own folder.
        var bare = contents.Any(c => c.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase)) ? [] : contents.Select(c => Airframe().Match(c)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return bare is [var only] ? only : null;
    }

    /// <summary>Warns about mods that are on without something they say they need.</summary>
    private static void MarkNeeds(List<Addon> addons, HashSet<string> official)
    {
        var here = addons.GroupBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var addon in addons.Where(a => a.Enabled))
        {
            // The sim streams its own parts when they're needed, so those are never on disk and never missing.
            foreach (var need in addon.Needs.Where(n => !official.Contains(n) && !PartOfSim().IsMatch(n)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!here.TryGetValue(need, out var found))
                    addon.Problems.Add(new Problem(ProblemKind.NeedsMissing, $"It needs {need}, which isn't in your mods. If you have that from the Marketplace, you can ignore this.", [need]));
                else if (!found.Any(f => f.Enabled))
                    addon.Problems.Add(new Problem(ProblemKind.NeedsOff, $"It needs {found[0].Title}, which is off.", [need]));
            }
        }
    }

    /// <summary>Turns on exactly the mods in a preset. Returns the ones it could not find.</summary>
    public List<string> Apply(Preset preset, IReadOnlyList<Addon> addons, IProgress<double>? progress = null)
    {
        var wanted = preset.Addons.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var off = addons.Where(a => a.Enabled && !wanted.Contains(a.Id)).ToList();
        var on = addons.Where(a => !a.Enabled && wanted.Contains(a.Id)).DistinctBy(a => a.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var step = 0;
        foreach (var addon in off.Concat(on))
        {
            SetEnabled(addon, wanted.Contains(addon.Id));
            progress?.Report(++step / (double)(off.Count + on.Count));
        }
        return [.. wanted.Except(addons.Select(a => a.Id), StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Checks that every file the package lists is there with the right size.</summary>
    public static (int Missing, int Changed) Verify(Addon addon)
    {
        int missing = 0, changed = 0;
        using var doc = ReadJson(System.IO.Path.Combine(addon.Path, "layout.json"));
        foreach (var file in doc.RootElement.GetProperty("content").EnumerateArray())
        {
            var info = new FileInfo(System.IO.Path.Combine(addon.Path, Text(file, "path")));
            if (!info.Exists) missing++;
            else if (file.TryGetProperty("size", out var s) && s.TryGetInt64(out var size) && size != info.Length) changed++;
        }
        return (missing, changed);
    }

    [GeneratedRegex(@"(^|/)thumbnail[^/]*\.(jpe?g|png)$", RegexOptions.IgnoreCase)]
    private static partial Regex Thumbnail();

    [GeneratedRegex(@"\b[A-Z][A-Z0-9]{3}\b")]
    private static partial Regex IcaoCode();

    [GeneratedRegex(@"\b(airports?|airfields?|airstrips?|aerodromes?|heliports?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex AirportWord();

    [GeneratedRegex(@"^(?!texture\.|model\.|manifest\.|layout\.).*\.(ini|cfg)$|(config|settings|options)[^/]*\.(json|xml|toml|ya?ml)$", RegexOptions.IgnoreCase)]
    private static partial Regex SettingsFile();

    [GeneratedRegex(@"^SimObjects/[^/]+/([^/]+)/", RegexOptions.IgnoreCase)]
    private static partial Regex Airframe();

    [GeneratedRegex(@"^SimObjects/[^/]+/([^/]+)/liveries/", RegexOptions.IgnoreCase)]
    private static partial Regex LiveryFolder();

    [GeneratedRegex(@"^\s*base_container\s*=\s*""?(?:\.\.[\\/])+([^""\\/\r\n;]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex BaseAircraft();

    [GeneratedRegex(@"^(asobo|microsoft|fs-|fs20|fs24|workingtitle-|blackbird-sim)", RegexOptions.IgnoreCase)]
    private static partial Regex PartOfSim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
