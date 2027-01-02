using System.Text.Json;
using System.Text.RegularExpressions;

namespace Feather.Core;

/// <summary>
/// Something worth having. A Repo with an Asset installs in one click, a Tool installs from the Tools list,
/// and the rest open their own page.
/// </summary>
/// <param name="Photo">A large picture of exactly this mod, from its makers' own pages.</param>
/// <param name="Team">Made by an organisation, whose picture is a logo and not someone's face.</param>
public sealed record Pick(string Id, string Name, string By, string What, string Page, string? Repo = null, string? Asset = null, string? Package = null, string? Tool = null, string Note = "", bool Team = false, string? Tag = null, string? Photo = null)
{
    public bool Installs => Asset is not null || Tool is not null;
}

/// <summary>What a project shows of itself.</summary>
public sealed record Front(string? Picture, string? Title, string? What);

/// <summary>What's active now. Limited says why some entries can only open their page, or is null.</summary>
public sealed record LiveList(List<Pick> Picks, string? Limited);

/// <summary>Recommended mods: a short list people agree on, and a live one from GitHub that changes.</summary>
public sealed partial class Picks(Env env, GitHub github)
{
    // FlyByWire's newest release may be the one for FS2020. This one always holds the files for FS2024.
    private const string For2024 = "assets/msfs2024/stable";

    /// <summary>
    /// Free add-ons that current FS2024 guides name most, plus the largest open source aircraft.
    /// Nothing here is paid, and nothing the sim now includes by itself is listed.
    /// </summary>
    public static readonly Pick[] Essentials =
    [
        new("a32nx", "FlyByWire A32NX", "FlyByWire Simulations", "A detailed Airbus A320neo, and the free airliner most guides start with.", "https://github.com/flybywiresim/aircraft",
            "flybywiresim/aircraft", @"^A32NX-stable\.7z$", "flybywire-aircraft-a320-neo", Team: true, Tag: For2024, Photo: "https://flybywiresim.com/pages/index/bg.png"),
        new("a380x", "FlyByWire A380X", "FlyByWire Simulations", "The four-engine A380 for long flights, by the same team.", "https://github.com/flybywiresim/aircraft",
            "flybywiresim/aircraft", @"^A380X-stable-4K\.7z$", "flybywire-aircraft-a380-842", Team: true, Tag: For2024, Photo: "https://raw.githubusercontent.com/flybywiresim/docs/primary/docs/assets/hero-image.png"),
        new("navmap", "Little Navmap", "Alexander Barthel", "Plan a route, then watch your aircraft move along it.", "https://github.com/albar965/littlenavmap", "albar965/littlenavmap", Tool: "little-navmap"),
        new("fsltl", "FS Live Traffic Liveries", "FSLTL", "Real airline traffic at your airports. It has its own installer.", "https://github.com/FSLiveTrafficLiveries/base", "FSLiveTrafficLiveries/base", Team: true),
        new("c17", "C-17 Globemaster III", "Delta Simulations", "A free military transport with a large cargo bay.", "https://github.com/Delta-Simulations/MSFS-C-17",
            "Delta-Simulations/MSFS-C-17", @"^deltasimulations-c17\.zip$", Team: true),
        new("uh60", "UH-60M Black Hawk", "Delta Simulations", "A free helicopter with a full cockpit.", "https://github.com/Delta-Simulations/MSFS-H-60M",
            "Delta-Simulations/MSFS-H-60M", @"^deltasimulations-uh60\.zip$", Team: true),
        new("kln90b", "KLN 90B GPS", "falcon71", "A faithful classic GPS for older cockpits.", "https://github.com/falcon71/kln90b", "falcon71/kln90b", @"kln90b.*\.zip$"),
        new("discus", "Discus-2c", "Got Friends", "A free glider for soaring on ridges and thermals. Free account needed.", "https://www.got-friends.com/products/discus-2c-standard", Photo: "https://cdn.shopify.com/s/files/1/0689/9469/5471/products/Discus.png?v=1677186235&width=1600"),
    ];

    // Mods tell people to copy them into the Community folder, and tools mostly don't.
    private const string Mods = "%22community+folder%22+msfs+in:readme";
    // Projects often release painting kits and sources beside the mod itself.
    private const string NotPaint = "^(?!.*(paint|source|src|template|sdk|debug))";
    private static readonly string[] Topics = ["msfs2024", "msfs2020"];

    /// <summary>
    /// What's active on GitHub now. The order mixes stars, how recently something changed and the date,
    /// so the list is different from day to day. Each entry was released as a file people can download.
    /// </summary>
    public async Task<LiveList> Live(DateOnly day, int shuffle = 0, CancellationToken cancel = default)
    {
        var since = day.AddDays(-90).ToString("yyyy-MM-dd");
        Task<string> Search(string what, string name) => github.Read($"search/repositories?q={what}+pushed:%3E{since}&sort=stars&per_page=60", name, TimeSpan.FromHours(12), cancel);
        var mods = Search(Mods, "popular-mods");
        var others = await Task.WhenAll(Topics.Select(topic => Search("topic:" + topic, "popular-" + topic)));
        var picks = new List<Pick>();
        IOException? limited = null;
        foreach (var repo in Rank([await mods], others, day, shuffle).Take(20))
        {
            if (limited is not null)
            {
                // GitHub allows a set number of lookups an hour. Past that, a project can still be shown with its page.
                picks.Add(repo);
                if (picks.Count == 12) break;
                continue;
            }
            try
            {
                var json = await github.LatestJson(repo.Repo!, cancel);
                if ((GitHub.Find(repo.Repo!, NotPaint + @".*2024.*\.zip$", json) ?? GitHub.Find(repo.Repo!, NotPaint + @".*\.zip$", json)) is { Sha256.Length: > 0 } zip && await HoldsMod(repo.Repo!, zip, cancel))
                    picks.Add(repo with { Asset = GitHub.PatternFor(zip.File) });
                else if (GitHub.Find(repo.Repo!, @"\.(zip|7z|exe|msi|msix)$", json) is not null)
                    picks.Add(repo);
            }
            catch (InvalidDataException) { /* Its download is hosted somewhere else, so leave it out. */ }
            catch (HttpRequestException e) when (e.StatusCode is not null) { /* Its download was taken down or replaced. Only this one is left out. */ }
            catch (Exception e) when (e is IOException or HttpRequestException)
            {
                // No more lookups for now, or no connection at all.
                limited = e as IOException ?? new IOException("Couldn't reach GitHub. Try again once you're online.", e);
                picks.Add(repo);
            }
            if (picks.Count == 12) break;
        }
        // Mods that install by themselves come first.
        return new([.. picks.OrderByDescending(p => p.Installs)], limited?.Message);
    }

    /// <summary>Looks inside a released file. A test uses one of its own.</summary>
    public Func<Release, CancellationToken, Task<bool>> Opens { get; init; } = GitHub.HoldsMod;

    /// <summary>Remembers the answer for each release, so the same file is only looked at once.</summary>
    private async Task<bool> HoldsMod(string repo, Release release, CancellationToken cancel)
    {
        var file = Path.Combine(env.Data, "releases", "mods.json");
        var known = new Dictionary<string, bool>();
        try { if (File.Exists(file)) known = JsonSerializer.Deserialize<Dictionary<string, bool>>(await File.ReadAllTextAsync(file, cancel)) ?? []; }
        catch (JsonException) { /* It was cut off, so they're looked at again. */ }
        var key = $"{repo} {release.Version} {release.File}";
        if (known.TryGetValue(key, out var holds)) return holds;
        known[key] = holds = await Opens(release, cancel);
        Files.Save(file, JsonSerializer.Serialize(known));
        return holds;
    }

    /// <summary>Orders search results for a day, without code libraries, other mod managers or what's listed elsewhere.</summary>
    public static IEnumerable<Pick> Rank(IEnumerable<string> mods, IEnumerable<string> others, DateOnly day, int shuffle = 0)
    {
        var listed = Essentials.Select(p => p.Repo).Concat(Tools.Catalog.Select(t => t.Repo)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ranked = new List<(Pick Pick, double Score)>();
        foreach (var (page, isMod) in mods.Select(p => (p, true)).Concat(others.Select(p => (p, false))))
        {
            using var doc = JsonDocument.Parse(page);
            if (!doc.RootElement.TryGetProperty("items", out var items)) continue;
            foreach (var item in items.EnumerateArray())
            {
                var repo = item.GetProperty("full_name").GetString()!;
                var name = item.GetProperty("name").GetString()!;
                var what = item.GetProperty("description").GetString() ?? "";
                var stars = item.GetProperty("stargazers_count").GetInt32();
                if (stars < 3 || what.Length == 0 && !isMod || item.GetProperty("archived").GetBoolean() || NotForPilots().IsMatch(name.Replace('-', ' ') + " " + what) || !listed.Add(repo)) continue;
                var pushed = item.GetProperty("pushed_at").GetDateTime();
                var days = Math.Max(0, (day.ToDateTime(default) - pushed).TotalDays);
                // The same day always gives the same order, and the next day a different one.
                var turn = (uint)HashOf($"{repo}{day.DayNumber}{shuffle}") % 1000 / 1000.0;
                ranked.Add((new Pick(repo, Title(name), repo.Split('/')[0], what, $"https://github.com/{repo}", repo, Note: $"{stars} {(stars == 1 ? "star" : "stars")}, updated {pushed.ToLocalTime():d MMM}", Team: item.TryGetProperty("owner", out var owner) && owner.GetProperty("type").GetString() == "Organization"),
                    (isMod ? 1 : 0) + Math.Log10(stars + 1) + 1.2 / (1 + days / 14) + turn * 1.2));
            }
        }
        return ranked.OrderByDescending(r => r.Score).Select(r => r.Pick);
    }

    /// <summary>A number that changes completely when one letter does, and is the same on every PC.</summary>
    private static int HashOf(string text) => BitConverter.ToInt32(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    internal static string Title(string name) => Separators().Replace(name, " ").Trim();

    /// <summary>
    /// What a project's own front page shows: a real picture, its title and its first words.
    /// Without a picture there, the logo of the team behind it. Parts that aren't there are null.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _looking = [];

    public async Task<Front> Look(Pick pick, Func<string, bool> isPicture, CancellationToken cancel = default)
    {
        if (pick.Repo is null && pick.Photo is null) return new(null, null, null);
        var file = Path.Combine(env.Data, "pictures", "front", pick.Id.Replace('/', '-') + ".img");
        var readme = "";
        // Several pages can want the same picture at the same moment.
        var turn = _looking.GetOrAdd(file, _ => new SemaphoreSlim(1));
        await turn.WaitAsync(cancel);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var saved = Path.ChangeExtension(file, ".md");
            if (File.Exists(saved) && File.GetLastWriteTimeUtc(saved) > DateTime.UtcNow.AddDays(-7)) readme = await File.ReadAllTextAsync(saved, cancel);
            else if (pick.Repo is not null)
            {
                using var page = await GitHub.Http.GetAsync($"https://raw.githubusercontent.com/{pick.Repo}/HEAD/README.md", HttpCompletionOption.ResponseHeadersRead, cancel);
                // The beginning is enough, and some go on for megabytes.
                if (page.IsSuccessStatusCode) readme = System.Text.Encoding.UTF8.GetString(await GitHub.ReadUpTo(page.Content, 100_000, takesPart: true, cancel) ?? []);
                if (page.IsSuccessStatusCode || page.StatusCode == System.Net.HttpStatusCode.NotFound) Files.Save(saved, readme);
            }
            if (!File.Exists(file))
            {
                var urls = pick.Repo is null ? [] : PicturesIn(readme, pick.Repo).Take(4).ToList();
                if (pick.Photo is not null) urls.Insert(0, pick.Photo);
                var logo = pick.Team && pick.Repo is not null;
                if (logo) urls.Add($"https://github.com/{pick.Repo!.Split('/')[0]}.png?size=400");
                foreach (var url in urls)
                {
                    // Before settling for a logo, look at the picture inside the mod itself.
                    if (logo && url == urls[^1] && await Inside(pick, file, isPicture, cancel)) break;
                    using var response = await GitHub.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
                    if (!response.IsSuccessStatusCode || await GitHub.ReadUpTo(response.Content, 12 << 20, cancel: cancel) is not { } bytes) continue;
                    await File.WriteAllBytesAsync(file, bytes, cancel);
                    if (isPicture(file) || logo && url == urls[^1]) break;
                    File.Delete(file);
                }
                if (!logo && !File.Exists(file)) await Inside(pick, file, isPicture, cancel);
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException or JsonException) { /* The feather stands in. */ }
        finally { turn.Release(); }
        var (title, what) = Words(readme);
        return new(File.Exists(file) ? file : null, title, what);
    }

    /// <summary>The picture a mod carries of itself, from the file its makers released.</summary>
    private async Task<bool> Inside(Pick pick, string file, Func<string, bool> isPicture, CancellationToken cancel)
    {
        if (pick is not { Repo: { } repo, Asset: { } asset, Tool: null }) return false;
        try
        {
            if (GitHub.Find(repo, asset, await github.ReleaseJson(repo, pick.Tag, cancel)) is not { } release || await GitHub.Peek(release, Library.IsThumb, cancel) is not { } picture) return false;
            await File.WriteAllBytesAsync(file, picture, cancel);
            if (isPicture(file)) return true;
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or HttpRequestException or JsonException) { /* The next best picture will do. */ }
        return false;
    }

    /// <summary>A front page's title and first sentence, as plain text.</summary>
    public static (string? Title, string? What) Words(string readme)
    {
        string? title = null, first = null;
        var text = Regex.Replace(readme, Hidden, "", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            var heading = line.StartsWith('#') || line.StartsWith("<h1", StringComparison.OrdinalIgnoreCase);
            var plain = System.Net.WebUtility.HtmlDecode(Markup().Replace(Links().Replace(line, "$1"), "")).Trim(' ', '#', '*', '_', '`', '~', ':').Trim();
            if (plain.Length == 0 || !plain.Any(char.IsLetter)) continue;
            if (heading)
            {
                // Only the page's own title, without the little pictures some put in front.
                plain = plain[plain.TakeWhile(c => !char.IsLetterOrDigit(c)).Count()..];
                title ??= plain.Length is > 2 and <= 44 && (line.StartsWith("# ") || line[0] == '<') ? plain : "";
                continue;
            }
            if (plain.Length < 30 || line[0] is '|' or '>' or '-' or '[' or '!' or '=' || plain.Contains("://")) continue;
            var stop = SentenceEnd().Match(plain);
            if (stop.Success) plain = plain[..(stop.Index + 1)];
            first ??= plain;
            if (!Describes().IsMatch(plain)) continue;
            first = plain;
            break;
        }
        return (title is "" ? null : title, first);
    }

    /// <summary>Pictures on a project's front page, without badges. Only files on GitHub, or on the project's own GitHub site.</summary>
    public static IEnumerable<string> PicturesIn(string readme, string repo)
    {
        foreach (Match m in PictureLink().Matches(readme))
        {
            var link = (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.Trim();
            if (Badge().IsMatch(link)) continue;
            if (!link.Contains("://")) link = $"https://raw.githubusercontent.com/{repo}/HEAD/{link.TrimStart('.', '/')}";
            link = BlobLink().Replace(link, "https://raw.githubusercontent.com/$1/");
            if (Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri.Scheme == "https" && (uri.Host == "github.com" || uri.Host.EndsWith(".githubusercontent.com") || uri.Host.Equals(repo.Split('/')[0] + ".github.io", StringComparison.OrdinalIgnoreCase))) yield return link;
        }
    }

    [GeneratedRegex(@"\b(sdk|librar(y|ies)|wrappers?|bindings?|blender|template|tutorial|3d.?print\w*|node\.js|python|middleware|api|add-?ons? ?(manager|linker|downloader|monitor)|linux|macos|arduino|esp32|firmware|mcp|racing|driving|race|star citizen|bypass|crack(ed)?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NotForPilots();

    [GeneratedRegex(@"[-_]+")]
    private static partial Regex Separators();

    [GeneratedRegex(@"!\[[^\[\]]*\]\(\s*<?([^)\s>]+)|<img[^<>]+src\s*=\s*[""']([^""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex PictureLink();

    [GeneratedRegex(@"\.svg|badge|shields\.io|/workflows/|logo|icon|banner_small|contrib\.rocks|discord", RegexOptions.IgnoreCase)]
    private static partial Regex Badge();

    [GeneratedRegex(@"^https://github\.com/([^/]+/[^/]+)/(?:blob|raw)/")]
    private static partial Regex BlobLink();

    // Anyone can write a front page, so these are written in a way that no text can make slow.
    private const string Hidden = "<!--.*?-->|```.*?```|<style\\b.*?</style>|<script\\b.*?</script>|<details\\b.*?</details>|<table\\b.*?</table>";

    // Pictures go entirely, and links keep their words.
    [GeneratedRegex(@"!\[[^\[\]]*\]\([^()]*\)|<[^<>]+>|\*\*|__|`|\[\]\([^()]*\)")]
    private static partial Regex Markup();

    [GeneratedRegex(@"(?<!!)\[([^\[\]]+)\]\([^()]*\)")]
    private static partial Regex Links();

    // Prefers a sentence that says what it is over one about updating or thanks.
    [GeneratedRegex(@"\b(is an?|is the|adds|brings|replaces|lets you|for (MSFS|Microsoft Flight))\b", RegexOptions.IgnoreCase)]
    private static partial Regex Describes();

    [GeneratedRegex(@"[.!?](?=\s+[A-Z*])")]
    private static partial Regex SentenceEnd();
}
