using System.Text.Json;
using System.Text.RegularExpressions;

namespace Feather.Core;

/// <summary>What a pasted GitHub address points at.</summary>
/// <param name="Repo">The project, as owner/name.</param>
/// <param name="Tag">One release, or null for the newest.</param>
/// <param name="File">One file of it, or null when Feather picks.</param>
/// <param name="Branch">One branch of the project's own files.</param>
public sealed partial record RepoLink(string Repo, string? Tag = null, string? File = null, string? Branch = null)
{
    public string Page => $"https://github.com/{Repo}";

    /// <summary>Reads an address as people copy it: a project, one of its releases, or a file in one. Null when it's something else.</summary>
    public static RepoLink? Read(string? text)
    {
        text = text?.Trim().Trim('<', '>', '"', '\'');
        if (text is not { Length: > 0 and < 2000 } || text.Any(char.IsWhiteSpace) || Address().Match(text) is not { Success: true } found) return null;
        var parts = found.Groups[1].Value.Split('?', '#')[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).SelectMany(p => p.Split('/')).ToArray();
        if (parts is ["repos", .. var rest] && text.Contains("api.github.com")) parts = rest;
        if (parts.Length < 2 || NotOwners.Contains(parts[0]) || !Owner().IsMatch(parts[0])) return null;
        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        if (!Name().IsMatch(name) || name is "." or "..") return null;
        var repo = $"{parts[0]}/{name}";
        // A tag can have slashes in it, and a file can't.
        return parts[2..] switch
        {
            ["releases", "latest", "download", var file] => new(repo, File: file),
            ["releases", "download", .. { Length: > 1 } at] => new(repo, string.Join('/', at[..^1]), at[^1]),
            ["releases", "tag", .. { Length: > 0 } tag] => new(repo, string.Join('/', tag)),
            ["tree", var branch] => new(repo, Branch: branch),
            ["archive", "refs", "tags", .. { Length: > 0 } tag] => new(repo, WithoutEnd(string.Join('/', tag))),
            ["archive", "refs", "heads", .. { Length: > 0 } branch] => new(repo, Branch: WithoutEnd(string.Join('/', branch))),
            _ => new(repo),
        };
    }

    private static string WithoutEnd(string name) => ArchiveEnd().Replace(name, "");

    // GitHub's own pages, which look like someone's project.
    private static readonly HashSet<string> NotOwners = new(StringComparer.OrdinalIgnoreCase)
    {
        "about", "apps", "collections", "contact", "customer-stories", "enterprise", "events", "explore", "features", "issues", "join", "login", "marketplace", "new", "notifications",
        "orgs", "pricing", "pulls", "readme", "search", "security", "settings", "site", "sponsors", "stars", "topics", "trending", "users",
    };

    [GeneratedRegex(@"^(?:(?:https?://)?(?:www\.|api\.)?github\.com/|(?:https?://)?raw\.githubusercontent\.com/|git@github\.com:|ssh://git@github\.com/|git://github\.com/)(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9-]{0,38}\z")]
    private static partial Regex Owner();
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}\z")]
    private static partial Regex Name();
    [GeneratedRegex(@"\.(zip|tar\.gz)$", RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveEnd();
}

public enum OfferKind { Mod, Setup, ZippedSetup, Program }

/// <summary>A file in a project that Feather can install.</summary>
/// <param name="IsOwnFiles">It's the project's own files and not one its makers released.</param>
/// <param name="IsSure">Its list of contents was read. Otherwise the file is looked into once it's here.</param>
public sealed record Offer(Release File, OfferKind Kind, bool IsOwnFiles = false, bool IsSure = true)
{
    public bool HasChecksum => File.Sha256.Length > 0;
}

/// <summary>A project behind a pasted link, with what can be installed from it, the likeliest first.</summary>
/// <param name="Problem">Why there's nothing to install.</param>
/// <param name="Tag">Set when the files come from one release and not from the newest.</param>
public sealed record LinkedProject(string Repo, string Name, string What, bool Team, string? Tag, IReadOnlyList<Offer> Offers, string? Problem)
{
    public string By => Repo.Split('/')[0];
    public string Page => $"https://github.com/{Repo}";
}

/// <summary>Finds what can be installed from a GitHub project, going by its releases and then by its own files.</summary>
public sealed partial class Links(GitHub github)
{
    /// <summary>Someone who pastes a link wants what's there now, and not what was there this morning.</summary>
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);
    private const int Most = 8;

    /// <summary>The names of the files in a released zip, or null when they can't be read from here. A test uses its own.</summary>
    public Func<Release, CancellationToken, Task<IReadOnlyList<string>?>> Names { get; init; } = GitHub.NamesIn;

    /// <param name="forTools">The link was pasted among the tools, which settles it when a project has both.</param>
    public async Task<LinkedProject> Look(RepoLink link, bool forTools, CancellationToken cancel = default)
    {
        var (repo, name, what, team, pushed) = await Project(link.Repo, cancel);
        // Some makers keep the files for FS2024 in a release of their own, which isn't always the newest.
        var tag = link.Tag ?? (link.File is null ? Picks.Essentials.FirstOrDefault(p => p.Tag is not null && repo.Equals(p.Repo, StringComparison.OrdinalIgnoreCase))?.Tag : null);
        LinkedProject With(IReadOnlyList<Offer> offers, string? problem = null, string? from = null) => new(repo, name, what, team, from, offers, problem);

        if (link.Branch is { } branch)
            return await OwnFiles(repo, "refs/heads/" + branch, branch, pushed, cancel) is { } there ? With([there]) : With([], "That branch has no finished mod in it. Paste the link of the project itself to look at its releases.");

        var json = await github.ReleaseJson(repo, tag, cancel, Keep);
        if (link.File is { } wanted)
        {
            var file = GitHub.FilesOf(repo, json).FirstOrDefault(f => f.File.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (file is null) return With([], $"{wanted} isn't in that release any more. Paste the link of the project itself to see what there is now.");
            return await Judge(file, forTools, cancel) is { } one ? With([one], from: link.Tag) : With([], $"{wanted} isn't something Feather can install. It takes zip, 7z and rar files with a mod in them, and Windows programs.");
        }
        if (await Best(GitHub.FilesOf(repo, json), forTools, cancel) is { Count: > 0 } offers) return With(offers, from: link.Tag);

        // Some makers only mark a version, and the mod is in the project's own files.
        var version = tag ?? GitHub.TagOf(json);
        if (version is not null && await OwnFiles(repo, "refs/tags/" + version, version, pushed, cancel) is { } own) return With([own], from: link.Tag);
        if (tag is not null) return With([], "That release has nothing Feather can install. Paste the link of the project itself to look at its newest one.");

        // Nothing in the newest release, or only early versions, which GitHub doesn't count as newest.
        foreach (var older in GitHub.EachOf(await github.Read($"repos/{repo}/releases?per_page=10", $"{repo.Replace('/', '-')}-all", Keep, cancel)))
        {
            if (await Best(GitHub.FilesOf(repo, older), forTools, cancel) is { Count: > 0 } found) return With(found, from: GitHub.TagOf(older));
        }
        if (await OwnFiles(repo, "HEAD", null, pushed, cancel) is { } newest) return With([newest]);
        return With([], version is null
            ? "This project hasn't released anything, and its own files aren't a finished mod. Its page may say where to get it."
            : "There's nothing in this project's releases that Feather can install. Its page may say where to get it.");
    }

    private async Task<(string Repo, string Name, string What, bool Team, DateTime Pushed)> Project(string repo, CancellationToken cancel)
    {
        using var doc = JsonDocument.Parse(await github.Read($"repos/{repo}", "project-" + repo.Replace('/', '-'), Keep, cancel));
        var root = doc.RootElement;
        if (!root.TryGetProperty("full_name", out var full)) throw new InvalidDataException("There's no public project at that address. Check the link, or open it in your browser.");
        string Text(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
        // The name GitHub gives back is the one it goes by now, after a move too.
        return (full.GetString()!, Picks.Title(Text("name")) is { Length: > 0 } title ? char.ToUpperInvariant(title[0]) + title[1..] : repo, Text("description"), root.TryGetProperty("owner", out var owner) && owner.TryGetProperty("type", out var type) && type.GetString() == "Organization",
            DateTime.TryParse(Text("pushed_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var pushed) ? pushed : DateTime.UtcNow);
    }

    private async Task<IReadOnlyList<Offer>> Best(IEnumerable<Release> files, bool forTools, CancellationToken cancel)
    {
        var likely = files.Where(f => Usable().IsMatch(f.File) && !OtherSystem().IsMatch(f.File)).OrderBy(f => Extra().IsMatch(f.File)).Take(16).ToList();
        var judged = (await Task.WhenAll(likely.Select(f => Judge(f, forTools, cancel)))).OfType<Offer>().ToList();
        // A painting kit nobody could look into is most likely just that.
        if (judged.Any(o => !Extra().IsMatch(o.File.File))) judged.RemoveAll(o => !o.IsSure && Extra().IsMatch(o.File.File));
        return [.. judged.OrderByDescending(o => Worth(o, forTools)).Take(Most)];
    }

    /// <summary>How likely this is the file someone wants.</summary>
    private static int Worth(Offer offer, bool forTools)
    {
        var name = offer.File.File;
        return ((offer.Kind == OfferKind.Mod) == forTools ? 0 : 32) // What was asked for
            + (Extra().IsMatch(name) ? 0 : 16)
            + (offer.IsSure ? 8 : 0)
            + (name.Contains("2024") ? 4 : name.Contains("2020") ? -4 : 0)
            + (offer.Kind is OfferKind.Setup ? 2 : 0) // A setup also brings its updates and its place in the Start menu.
            + (SmallSystem().IsMatch(name) ? -1 : 0);
    }

    /// <summary>What a released file is, from its name and, for a zip, its list of contents. Null when it's of no use here.</summary>
    private async Task<Offer?> Judge(Release file, bool forTools, CancellationToken cancel)
    {
        switch (Path.GetExtension(file.File).ToLowerInvariant())
        {
            case ".msi": return new(file, OfferKind.Setup);
            case ".exe": return new(file, SetupName().IsMatch(file.File) ? OfferKind.Setup : OfferKind.Program);
            case ".7z" or ".rar": return new(file, OfferKind.Mod, IsSure: false);
            case ".zip": break;
            default: return null;
        }
        IReadOnlyList<string>? names;
        try { names = await Names(file, cancel); }
        catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException) { names = null; }
        if (names is null) return new(file, OfferKind.Mod, IsSure: false);
        return KindOf(names, forTools) is { } kind ? new(file, kind) : names.Any(Installer.IsArchive) ? new(file, OfferKind.Mod, IsSure: false) : null;
    }

    /// <summary>What a zip with these files holds, or null when that's neither a mod nor a program.</summary>
    public static OfferKind? KindOf(IReadOnlyCollection<string> names, bool forTools)
    {
        var mods = GitHub.ModsIn(names);
        var programs = names.Where(n => Path.GetExtension(n).ToLowerInvariant() is ".exe" or ".msi" && !mods.Any(m => n.StartsWith(m, StringComparison.OrdinalIgnoreCase))).ToList();
        // Some programs bring a mod along that they put in place themselves.
        if (mods.Count > 0 && (programs.Count == 0 || !forTools)) return OfferKind.Mod;
        if (programs.Count == 0) return null;
        var near = programs.Where(p => p.Count(c => c == '/') < 2).ToList();
        return near.Any(p => p.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) || programs.Count(p => !p.Contains("unins", StringComparison.OrdinalIgnoreCase)) <= 2 && near.Any(p => SetupName().IsMatch(Path.GetFileName(p)))
            ? OfferKind.ZippedSetup : OfferKind.Program;
    }

    /// <summary>The project's files themselves, when there's a finished mod among them.</summary>
    private async Task<Offer?> OwnFiles(string repo, string at, string? version, DateTime pushed, CancellationToken cancel)
    {
        var place = at.Contains('/') ? at[(at.IndexOf('/', 5) + 1)..] : at;
        using var doc = JsonDocument.Parse(await github.Read($"repos/{repo}/git/trees/{Uri.EscapeDataString(place)}?recursive=1", $"files-{repo.Replace('/', '-')}-{Safe().Replace(place, "-")}", Keep, cancel));
        if (!doc.RootElement.TryGetProperty("tree", out var tree)) return null;
        var files = tree.EnumerateArray().Where(f => f.TryGetProperty("size", out _)).Select(f => (Path: f.GetProperty("path").GetString()!, Size: f.GetProperty("size").GetInt64())).ToList();
        if (GitHub.ModsIn([.. files.Select(f => f.Path)]).Count == 0) return null;
        // Large files can be kept elsewhere, with a note of about 130 letters in their place. Such a mod would be broken.
        if (files.Any(f => Large().IsMatch(f.Path) && f.Size is > 120 and < 140)) return null;
        var release = new Release(at == "HEAD" || version is null ? pushed.ToString("yyyy-MM-dd") : GitHub.VersionOf(version), pushed, repo.Split('/')[1] + ".zip",
            $"https://codeload.github.com/{repo}/zip/{string.Join('/', at.Split('/').Select(Uri.EscapeDataString))}", files.Sum(f => f.Size), "");
        return new(release, OfferKind.Mod, IsOwnFiles: true);
    }

    [GeneratedRegex(@"\.(zip|7z|rar|exe|msi)$", RegexOptions.IgnoreCase)]
    private static partial Regex Usable();
    [GeneratedRegex(@"(?<![a-z])(linux|ubuntu|debian|fedora|macos|mac|osx|darwin|android|arm64|aarch64|xplane|x-plane|fsx|p3d)(?![a-z])|x-?plane", RegexOptions.IgnoreCase)]
    private static partial Regex OtherSystem();
    [GeneratedRegex(@"paint.?kit|source|(?<![a-z])(src|sdk|pdb|docs?|manual|handbook|checklists?|readme|template|sample|debug|symbols)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex Extra();
    [GeneratedRegex(@"(?<!\d)(x86|win32|32.?bit)(?!_?64|\d)", RegexOptions.IgnoreCase)]
    private static partial Regex SmallSystem();
    [GeneratedRegex(@"setup|install", RegexOptions.IgnoreCase)]
    internal static partial Regex SetupName();
    [GeneratedRegex(@"\.(dds|bgl|bin|wasm|wav|pc_pck|png|jpg)$", RegexOptions.IgnoreCase)]
    private static partial Regex Large();
    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex Safe();
}
