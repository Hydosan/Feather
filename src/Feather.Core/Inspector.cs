using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Feather.Core;

/// <summary>Which sim a package was built for, as far as its manifest tells.</summary>
public enum BuiltFor { Unsaid, Fs2024, Fs2020 }

/// <summary>A mod inside a file or folder. Inside is its place there, with forward slashes.</summary>
public sealed record Found(string Inside, Addon Mod);

/// <summary>What a file or folder holds, found out before anything is installed.</summary>
/// <param name="Refusal">Why it can't be installed, or null when it can.</param>
/// <param name="IsSure">False for archives that only show what's in them once they're unpacked.</param>
public sealed record Inspection(string Source, IReadOnlyList<Found> Mods, string? Refusal, bool IsSure = true)
{
    public string Name => Inspector.NameOf(Source);
    public bool CanInstall => Refusal is null;
}

public enum Fit { Good, Unsaid, Older, Unusable }

/// <summary>How well a mod fits FS2024, in words.</summary>
public sealed record Verdict(Fit Fit, string Title, string Text)
{
    public static Verdict On(Addon mod)
    {
        if (mod.Problems.FirstOrDefault(p => p.Kind is ProblemKind.BadManifest or ProblemKind.NoLayout or ProblemKind.Nested) is { } problem) return new(Fit.Unusable, "Something is missing", problem.Text);
        return mod.For switch
        {
            BuiltFor.Fs2024 => new(Fit.Good, "Made for FS2024", ""),
            BuiltFor.Fs2020 => new(Fit.Older, "Made for FS2020", mod.Kind switch
            {
                AddonKind.Aircraft => "Many FS2020 aircraft work in FS2024, but not all of them. Its page usually says.",
                AddonKind.Livery => "It only shows up if the aircraft it was painted for works in FS2024.",
                _ => "Most FS2020 mods like this also work in FS2024. Its page usually says.",
            }),
            _ => new(Fit.Unsaid, "Doesn't say which sim it's for", "Look at its page if you're not sure it works in FS2024."),
        };
    }
}

/// <summary>
/// Looks inside what someone drags in, without unpacking or copying it, and says whether it's a mod for the sim.
/// Only the few small files that describe a mod are read.
/// </summary>
/// <param name="room">A folder of Feather's own, where pictures from archives are kept while they're shown.</param>
public sealed partial class Inspector(string room, string? library, string? community)
{
    private const int MostArchives = 10;
    /// <summary>Anything with more folders than this, and no mod in them, was dragged in by accident.</summary>
    internal int MostFolders { get; init; } = 4000;
    private const string NeedsPassword = "It needs a password. Unpack it yourself, then drop the folder here.";
    private const string Broken = "It's damaged or only partly downloaded. Download it again.";

    public static string NameOf(string source) => Path.GetFileName(Path.TrimEndingDirectorySeparator(source)) is { Length: > 0 } name ? name : source;

    public Inspection Look(string source, CancellationToken cancel = default)
    {
        Inspection No(string why) => new(source, [], why);
        try
        {
            if (Directory.Exists(source)) return Folder(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)), cancel);
            if (!File.Exists(source)) return No("It isn't there any more.");
            var end = Path.GetExtension(source).ToLowerInvariant();
            if (Installer.IsArchive(source)) return end == ".zip" ? Zip(source, cancel) : Other(source, cancel);
            return No(end switch
            {
                ".exe" or ".msi" or ".bat" or ".cmd" => "It's a program, not a mod. If you trust where it's from, open it yourself.",
                ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp" => "It's a picture. To use it for a mod, open that mod in your library first.",
                _ => "It isn't a mod. Feather installs zip, 7z and rar files, and folders.",
            });
        }
        catch (InvalidDataException e)
        {
            return No(e.Message.Contains("password") ? NeedsPassword : Broken);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return No("Feather can't read it. Close any program that's using it and try again.");
        }
    }

    /// <summary>The same for something that had to be unpacked first.</summary>
    public static Inspection Of(Staged staged) => new(staged.Source,
        [.. staged.Packages.Select(p => new Found(Path.GetRelativePath(staged.Folder, p.Path).Replace('\\', '/'), p.Info))], null);

    /// <summary>Throws away the pictures of earlier looks.</summary>
    public void Forget()
    {
        try { if (Directory.Exists(room)) Files.DeleteTree(room); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* They're small, and the next time takes care of them. */ }
    }

    private Inspection Folder(string source, CancellationToken cancel)
    {
        Inspection No(string why) => new(source, [], why);
        if (Path.GetDirectoryName(source) is null) return No("That's a whole drive. Drop the mod's own folder.");
        foreach (var (home, itself, inside) in new[]
        {
            (library, "That's the Feather folder itself. Its mods are in your library.", "It's already in your library."),
            (community, "That's the sim's Community folder. Its mods are in your library.", "It's already in the sim's Community folder, so your library shows it too."),
        })
        {
            if (home is null) continue;
            if (Paths.Same(home, source) || Paths.Inside(source, home)) return No(itself);
            if (Paths.Inside(home, source)) return No(inside);
        }

        var name = Path.GetFileName(source);
        if (Library.IsPackage(source)) return Judge(source, [new Found(name, Library.Read(source, Place.Library, false))]);
        var (folders, packages, names, archives) = (0, new List<string>(), new List<string>(), 0);
        Walk(source, 8);
        if (packages.Count > 0) return Judge(source, [.. packages.Select(p => new Found($"{name}/{Path.GetRelativePath(source, p).Replace('\\', '/')}", Library.Read(p, Place.Library, false)))]);
        if (folders >= MostFolders) return No("It holds too much to be one mod. Drop the mod's own folder.");
        if (archives > MostArchives) return No($"It holds {archives} archives. Drop only the ones you want.");
        return archives > 0 ? new(source, [], null, IsSure: false) : No(WhyNot(names));

        void Walk(string dir, int depth)
        {
            cancel.ThrowIfCancellationRequested();
            if (++folders >= MostFolders) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*", Flat))
            {
                if (Installer.IsArchive(file)) archives++;
                if (names.Count < 20000) names.Add(Path.GetRelativePath(source, file).Replace('\\', '/'));
            }
            if (depth == 0) return;
            foreach (var inner in Directory.EnumerateDirectories(dir, "*", Flat))
            {
                if (folders >= MostFolders) return;
                if (Path.GetFileName(inner) is ['.', ..] or "__MACOSX" || Junction.Is(inner)) continue;
                if (Library.IsPackage(inner)) packages.Add(inner);
                else Walk(inner, depth - 1);
            }
        }
    }

    private static readonly EnumerationOptions Flat = new() { IgnoreInaccessible = true };

    private Inspection Zip(string source, CancellationToken cancel)
    {
        using var zip = OpenZip(source);
        if (zip is null) return Other(source, cancel); // Packed in a way .NET lacks. Windows' own unpacker knows more of them.
        var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).Select(e => (Name: e.FullName.Replace('\\', '/').TrimStart('/'), Entry: e)).ToList();
        var homes = Homes(entries.Select(e => e.Name));
        if (homes.Count == 0) return Without(source, entries.Select(e => e.Name));

        var shelf = Path.Combine(room, Guid.NewGuid().ToString("N")[..8]);
        var found = new List<Found>();
        foreach (var home in homes)
        {
            cancel.ThrowIfCancellationRequested();
            var inside = home.Length > 0 ? home : Path.GetFileNameWithoutExtension(source);
            if (home.Length > 0 && !home.Contains('/') && entries.All(e => e.Name.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase))) inside = Installer.OwnName(home, source);
            var id = inside[(inside.LastIndexOf('/') + 1)..];
            if (!Paths.SafeName(id)) continue;
            var folder = Path.Combine(shelf, found.Count.ToString(), id);
            var own = entries.Where(e => home.Length == 0 || e.Name.StartsWith(home + "/", StringComparison.OrdinalIgnoreCase)).Select(e => (Name: home.Length == 0 ? e.Name : e.Name[(home.Length + 1)..], e.Entry)).ToList();
            var wanted = own.Where(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) || e.Name.Equals("layout.json", StringComparison.OrdinalIgnoreCase))
                .Concat(own.Where(e => Library.IsThumb(e.Name)).OrderByDescending(e => e.Name.StartsWith("ContentInfo/", StringComparison.OrdinalIgnoreCase)).ThenBy(e => e.Name.Length).Take(2));
            foreach (var (name, entry) in wanted)
            {
                if (entry.Length > 64 << 20) continue;
                if (entry.IsEncrypted) return new(source, [], NeedsPassword);
                var target = Path.GetFullPath(Path.Combine(folder, name));
                if (!Paths.Inside(folder, target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
            found.Add(new Found(inside, Library.Read(folder, Place.Library, false)));
        }
        return Judge(source, found);
    }

    private static ZipArchive? OpenZip(string source)
    {
        try { return ZipFile.OpenRead(source); }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>Archives .NET can't open. Their list of names is enough to tell whether there's a mod in them.</summary>
    private static Inspection Other(string source, CancellationToken cancel)
    {
        var names = Installer.NamesIn(source, cancel).Select(n => n.Replace('\\', '/').TrimStart('/')).Where(n => !n.EndsWith('/')).ToList();
        return Homes(names).Count > 0 ? new(source, [], null, IsSure: false) : Without(source, names);
    }

    private static Inspection Without(string source, IEnumerable<string> names)
    {
        var all = names.ToList();
        var archives = all.Count(Installer.IsArchive);
        return archives is > 0 and <= MostArchives ? new(source, [], null, IsSure: false)
            : new(source, [], archives > 0 ? $"It holds {archives} archives. Unpack it and drop only the ones you want." : WhyNot(all));
    }

    /// <summary>The folders in an archive that hold a mod, leaving out folders within another mod.</summary>
    private static List<string> Homes(IEnumerable<string> names)
    {
        var homes = new List<string>();
        foreach (var home in names.Where(n => n.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) || n.EndsWith("/manifest.json", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Contains('/') ? n[..n.LastIndexOf('/')] : "").Where(h => !h.Split('/').Any(p => p.StartsWith('.') || p == "__MACOSX") && h.Count(c => c == '/') < 8).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(h => h.Length))
        {
            if (!homes.Any(h => h.Length == 0 || home.StartsWith(h + "/", StringComparison.OrdinalIgnoreCase))) homes.Add(home);
        }
        return homes;
    }

    /// <summary>A browser extension has a manifest.json too, so leave out what isn't from a flight simulator.</summary>
    private static Inspection Judge(string source, List<Found> found)
    {
        var mods = found.Where(f => !f.Mod.IsForeign).ToList();
        return mods.Count > 0 ? new(source, mods, null) : new(source, [], "There's a manifest.json in it, but not one from Flight Simulator.");
    }

    /// <summary>Why there's no mod in something, going by the names of its files.</summary>
    internal static string WhyNot(IReadOnlyList<string> names)
    {
        bool Any(Regex fits) => names.Any(n => fits.IsMatch(n));
        if (names.Count == 0) return "It's empty.";
        if (Any(XPlane())) return "It's made for X-Plane, so FS2024 can't use it.";
        if (Any(Source())) return "It's the source of a mod, not the finished mod. Look for a file under Releases on its page.";
        if (Any(OldSim())) return "It looks like an add-on for FSX or Prepar3D. FS2024 can't load those.";
        if (Any(Program())) return "It holds a program, not a mod. If you trust where it's from, unpack it and open it yourself.";
        return "There's no mod in it. Mods for Flight Simulator have a file called manifest.json.";
    }

    [GeneratedRegex(@"\.acf$|(^|/)Earth nav data/|\.xpl$", RegexOptions.IgnoreCase)]
    private static partial Regex XPlane();
    [GeneratedRegex(@"(^|/)Package(Definitions|Sources)/|\.csproj$|(^|/)package\.json$", RegexOptions.IgnoreCase)]
    private static partial Regex Source();
    [GeneratedRegex(@"\.(mdl|air|bgl|agn)$|(^|/)aircraft\.cfg$", RegexOptions.IgnoreCase)]
    private static partial Regex OldSim();
    [GeneratedRegex(@"\.(exe|msi)$", RegexOptions.IgnoreCase)]
    private static partial Regex Program();
}
