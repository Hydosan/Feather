using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Feather.Core;

public sealed record Release(string Version, DateTime Published, string File, string Url, long Size, string Sha256)
{
    private const int Most = 20_000;

    /// <summary>What the makers wrote about it.</summary>
    public string News { get; init; } = "";

    /// <summary>The first lines of that as plain text, without links and lists of names.</summary>
    public string ShortNews
    {
        get
        {
            // Anyone can write these, so they're read in a way that no text can make slow.
            var lines = Regex.Replace(News.Length > Most ? News[..Most] : News, @"<!--.*?-->|!\[[^\]]*\]\([^)]*\)|<[^>]+>", "", RegexOptions.Singleline | RegexOptions.NonBacktracking).Split('\n')
                .Select(l => Regex.Replace(Regex.Replace(l, @"\[([^\]]+)\]\([^)]*\)", "$1", RegexOptions.NonBacktracking), @"(\s+by\s+@\S+)?(\s+in)?\s+https?://\S+|\*\*|__|`", "", RegexOptions.NonBacktracking).Trim())
                .Where(l => l.Length > 2 && !l.StartsWith('#') && l.Any(char.IsLetter) && !l.Contains("Full Changelog"))
                .Select(l => l is ['*' or '-' or '+', ' ', ..] ? "\u2022 " + l[2..].Trim() : l).Take(8).ToList();
            var text = string.Join("\n", lines);
            // Something without any spaces is just cut off.
            return text.Length > 700 ? text[..(text.LastIndexOf(' ', 700) is > 0 and var space ? space : 700)] + "\u2026" : text;
        }
    }
}

/// <param name="At">When GitHub gave this answer.</param>
/// <param name="Problem">Why GitHub couldn't be asked just now, when this is an older answer.</param>
public sealed record Answer(string Json, DateTime At, string? Problem = null);

/// <summary>
/// Reads GitHub's public lists. Answers are kept on disk, because GitHub allows only 60 anonymous
/// lookups an hour, and an older answer is used when GitHub can't be reached.
/// </summary>
public sealed partial class GitHub(Env env)
{
    /// <summary>The one connection everything uses. Checks put their own in its place, so they never go online.</summary>
    public static HttpClient Http { get; set; } = CreateClient();
    private const string Api = "https://api.github.com/";
    private readonly Lock _writing = new();

    /// <summary>When GitHub takes lookups again. Until then nothing is asked, because every try would be turned down.</summary>
    public DateTime? LimitedUntil { get => field > DateTime.UtcNow ? field : null; private set; }

    public async Task<string> Read(string path, string name, TimeSpan keep, CancellationToken cancel = default) => (await Ask(Api + path, name, keep, cancel)).Json;

    /// <summary>The answer to a lookup: a saved one that's recent enough, a new one, or else an older one that says what went wrong.</summary>
    public async Task<Answer> Ask(string address, string name, TimeSpan keep, CancellationToken cancel = default)
    {
        var cache = Path.Combine(env.Data, "releases", name + ".json");
        var saved = await Saved(cache, cancel);
        if (saved is not null && DateTime.UtcNow - saved.At < keep) return saved;
        try
        {
            var json = await Fetch(address, cancel);
            lock (_writing)
            {
                try { Files.Save(cache, json); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* It's only asked again sooner. */ }
            }
            return new(json, DateTime.UtcNow);
        }
        catch (Exception e) when (saved is not null && !cancel.IsCancellationRequested && e is IOException or HttpRequestException or TaskCanceledException)
        {
            return saved with { Problem = e is IOException ? e.Message : "GitHub couldn't be reached. Check your connection." };
        }
    }

    /// <summary>An earlier answer. One that was cut off, by a crash for example, counts as none.</summary>
    private static async Task<Answer?> Saved(string cache, CancellationToken cancel)
    {
        try
        {
            if (!File.Exists(cache)) return null;
            var (at, json) = (File.GetLastWriteTimeUtc(cache), await File.ReadAllTextAsync(cache, cancel));
            return IsJson(json) ? new(json, at) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool IsJson(string text)
    {
        try { using var _ = JsonDocument.Parse(text); return true; }
        catch (JsonException) { return false; }
    }

    private async Task<string> Fetch(string address, CancellationToken cancel)
    {
        var counted = address.StartsWith(Api);
        if (counted && LimitedUntil is { } until) throw new IOException(LimitText(until));
        using var response = await Http.GetAsync(address, cancel);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            if (counted) LimitedUntil = LimitOf(response);
            throw new IOException(counted && LimitedUntil is { } again ? LimitText(again) : "GitHub turned that lookup down. Try again later.");
        }
        if (response.StatusCode == HttpStatusCode.NotFound) return "{}"; // A project without releases. Worth remembering too.
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancel);
        return IsJson(json) ? json : throw new IOException("GitHub sent an answer Feather can't read. Try again later.");
    }

    private static string LimitText(DateTime until) => $"GitHub only answers 60 lookups an hour for one network, and those are used up. Try again after {until.ToLocalTime():HH:mm}.";

    /// <summary>When a limit ends, going by GitHub's own clock because this PC's may be wrong. Null when it was turned down for another reason.</summary>
    internal static DateTime? LimitOf(HttpResponseMessage response)
    {
        double? Number(string header) => response.Headers.TryGetValues(header, out var values) && double.TryParse(values.First(), System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : null;
        var wait = Number("retry-after");
        if (wait is null && Number("x-ratelimit-remaining") == 0 && Number("x-ratelimit-reset") is { } reset)
            wait = reset - (response.Headers.Date ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        if (wait is null && response.StatusCode == HttpStatusCode.TooManyRequests) wait = 60;
        // A minute more, so the time that's named is surely late enough.
        return wait is { } seconds ? DateTime.UtcNow.AddSeconds(Math.Clamp(seconds, 0, 3600) + 60) : null;
    }

    /// <summary>At most this many bytes of an answer, so a wrong address can't fill the memory. Null when there's more and a part is of no use.</summary>
    internal static async Task<byte[]?> ReadUpTo(HttpContent content, int most, bool takesPart = false, CancellationToken cancel = default)
    {
        if (!takesPart && content.Headers.ContentLength > most) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        await using var source = await content.ReadAsStreamAsync(limit.Token);
        using var full = new MemoryStream();
        var buffer = new byte[1 << 16];
        for (int n; (n = await source.ReadAsync(buffer, limit.Token)) > 0;)
        {
            if (full.Length + n > most)
            {
                if (!takesPart) return null;
                full.Write(buffer, 0, most - (int)full.Length);
                break;
            }
            full.Write(buffer, 0, n);
        }
        return full.ToArray();
    }

    public Task<string> LatestJson(string repo, CancellationToken cancel = default, TimeSpan? keep = null) => ReleaseJson(repo, null, cancel, keep);

    /// <summary>One release by its tag, for projects that keep a separate one for each sim. Null means the newest.</summary>
    public async Task<string> ReleaseJson(string repo, string? tag, CancellationToken cancel = default, TimeSpan? keep = null) => (await Release(repo, tag, cancel, keep)).Json;

    /// <summary>The same, with how recent it is.</summary>
    public Task<Answer> Release(string repo, string? tag, CancellationToken cancel = default, TimeSpan? keep = null) => tag is null
        ? Ask($"{Api}repos/{repo}/releases/latest", repo.Replace('/', '-'), keep ?? TimeSpan.FromHours(6), cancel)
        : Ask($"{Api}repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}", FileName().Replace(repo + "-" + tag, "-"), keep ?? TimeSpan.FromHours(6), cancel);

    /// <summary>The first file in a release that fits, or null. Only files in the project's own releases count.</summary>
    public static Release? Find(string repo, string pattern, string json) => FilesOf(repo, json, pattern).FirstOrDefault();

    /// <summary>The files in a release, in the order GitHub gives them.</summary>
    public static IReadOnlyList<Release> FilesOf(string repo, string json, string pattern = "")
    {
        try { return ReadFiles(repo, json, pattern); }
        // A pattern can come from a saved choice or a backup, so it gets little time and no trust.
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or RegexMatchTimeoutException)
        {
            throw new InvalidDataException($"The list of files in {repo} can't be read.", e);
        }
    }

    private static List<Release> ReadFiles(string repo, string json, string pattern)
    {
        var files = new List<Release>();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("assets", out var assets)) return files;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString()!;
            if (!Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250))) continue;
            var url = asset.GetProperty("browser_download_url").GetString()!;
            if (!url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{name} isn't hosted in the project's own GitHub releases, so it was not used.");
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            var tag = root.GetProperty("tag_name").GetString()!;
            var published = root.GetProperty("published_at").GetDateTime();
            // A tag like "assets/msfs2024/stable" keeps its name and gets new files, so those go by the file's date.
            var rolling = tag.Contains('/') && asset.TryGetProperty("updated_at", out var changed) && changed.ValueKind == JsonValueKind.String;
            if (rolling) published = asset.GetProperty("updated_at").GetDateTime();
            files.Add(new Release(
                rolling ? published.ToString("yyyy-MM-dd") : VersionOf(tag),
                published,
                name, url, asset.GetProperty("size").GetInt64(),
                digest.StartsWith("sha256:") ? digest[7..] : "")
            {
                News = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
            });
        }
        return files;
    }

    public static string VersionOf(string tag) => CleanVersion().Replace(tag, "");

    /// <summary>The name of a release, or null when there is none.</summary>
    public static string? TagOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null;
    }

    /// <summary>The releases in a list of them, the newest first.</summary>
    public static IEnumerable<string> EachOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Array ? [.. doc.RootElement.EnumerateArray().Select(r => r.GetRawText())] : [];
    }

    /// <summary>A pattern that finds the same file in the next release, whatever its version number is.</summary>
    public static string PatternFor(string file) => "^" + VersionInName().Replace(Regex.Escape(file), @"\d+(\.\d+)*") + "$";

    /// <summary>How long a download may stand still before the connection counts as lost, and how long to wait before the next try.</summary>
    internal static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(45);
    internal static TimeSpan Breath { get; set; } = TimeSpan.FromSeconds(2);
    private const int Tries = 4;

    /// <summary>Downloads a file and keeps it only when it matches the checksum GitHub published. A lost connection is picked up where it broke off.</summary>
    /// <param name="known">How many bytes there have to be, for a file without a checksum that the person was told about. Below 0 when that isn't known either.</param>
    public static async Task Download(Release release, string file, IProgress<double>? progress, CancellationToken cancel, long? known = null)
    {
        if (release.Sha256.Length == 0 && known is null)
            throw new InvalidDataException($"GitHub has no checksum for {release.File}, so Feather can't confirm the download. Get it from its page instead.");
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(file))!);
        if (drive.AvailableFreeSpace < release.Size) throw new IOException($"Not enough space. The download is {Files.Size(release.Size)} and the drive has {Files.Size(drive.AvailableFreeSpace)} free.");
        var partial = file + ".part";
        try
        {
            await using (var target = File.Create(partial))
            {
                var reached = 0L;
                for (var tries = 1; ; tries++)
                {
                    try
                    {
                        await Fetch(release, target, known, drive, progress, cancel);
                        break;
                    }
                    catch (Exception e) when (!cancel.IsCancellationRequested && e is Lost or HttpIOException or HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError } or OperationCanceledException)
                    {
                        // Some mods are many gigabytes. As long as more of it comes in each time, it's worth going on.
                        if (target.Length - reached > 16 << 20) tries = 0;
                        reached = Math.Max(reached, target.Length);
                        if (tries == Tries) throw e is HttpRequestException ? e : new IOException("The download stopped coming in. Check your connection, then try again.", e);
                        await Task.Delay(Breath * Math.Max(1, tries), cancel);
                    }
                }
                if (known >= 0 && target.Length != known) throw new InvalidDataException("The download isn't the size GitHub says it is, so it was deleted. Try again.");
            }
            if (release.Sha256.Length > 0)
            {
                await using var check = File.OpenRead(partial);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(check, cancel));
                if (!hash.Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The download doesn't match the checksum GitHub published, so it was deleted. Try again.");
            }
            File.Move(partial, file, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private sealed class Lost(Exception cause) : IOException(cause.Message, cause);

    /// <summary>Gets what's still missing from a file, or all of it when the server can't send a part.</summary>
    private static async Task Fetch(Release release, FileStream target, long? known, DriveInfo drive, IProgress<double>? progress, CancellationToken cancel)
    {
        var sized = release.Size > 0 && !(known < 0);
        using var ask = new HttpRequestMessage(HttpMethod.Get, release.Url);
        // Only a file with a known size and checksum is pieced together, because only then a wrong piece is noticed.
        var from = sized && release.Sha256.Length > 0 ? target.Length : 0;
        if (from > 0 && from == release.Size) return; // It broke off after the last byte.
        if (from > 0) ask.Headers.Range = new(from, null);
        using var response = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.PartialContent || response.Content.Headers.ContentRange?.From != from) from = 0;
        target.SetLength(from);
        target.Position = from;
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
        var buffer = new byte[1 << 17];
        for (long done = from, looked = from; ;)
        {
            int read;
            stall.CancelAfter(Patience);
            try { read = await source.ReadAsync(buffer, stall.Token); }
            catch (Exception e) when (!cancel.IsCancellationRequested && e is IOException or OperationCanceledException) { throw new Lost(e); }
            if (read == 0) return;
            done += read;
            if (sized && done > release.Size) throw new InvalidDataException("The download isn't the size GitHub says it is, so it was deleted. Try again.");
            if (!sized && done - looked > 64 << 20)
            {
                // Nobody said how large it is, so keep an eye on the drive.
                looked = done;
                if (drive.AvailableFreeSpace < 1L << 30) throw new IOException($"Not enough space. The download is over {Files.Size(done)} and the drive has less than 1 GB free.");
            }
            await target.WriteAsync(buffer.AsMemory(0, read), cancel);
            progress?.Report(known < 0 ? -1 : Math.Min(1, done / (double)Math.Max(1, release.Size)));
        }
    }

    /// <summary>
    /// Whether a released zip is a mod that can be installed as it is. Reads only the list of names at the
    /// end of the file. Archives that come with their own installer are left to their own page.
    /// </summary>
    public static async Task<bool> HoldsMod(Release release, CancellationToken cancel = default) => await NamesIn(release, cancel) is { } names && IsMod(names);

    /// <summary>The names of the files in a released zip, or null when its list can't be read from here.</summary>
    public static async Task<IReadOnlyList<string>?> NamesIn(Release release, CancellationToken cancel = default) =>
        await ListOf(release, cancel) is { } list ? [.. FilesIn(list).Select(f => f.Name)] : null;

    /// <summary>
    /// The first file in a released zip that's wanted, without downloading the rest. Mods carry a picture of
    /// themselves, which is a few hundred kilobytes in a file of gigabytes.
    /// </summary>
    public static async Task<byte[]?> Peek(Release release, Func<string, bool> wanted, CancellationToken cancel = default)
    {
        if (!release.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || await ListOf(release, cancel) is not { } list) return null;
        if (FilesIn(list).FirstOrDefault(f => wanted(f.Name) && f.Packed is > 0 and < 8 << 20) is not { Name: not null } file) return null;
        // The file's own header repeats its name, and may hold more notes than the list does.
        var part = await Part(release, file.At, Math.Min(release.Size, file.At + 30 + 2048 + file.Packed), cancel);
        if (part.Length < 30 || !part.AsSpan(0, 4).SequenceEqual("PK\x03\x04"u8)) return null;
        var from = 30 + BitConverter.ToUInt16(part, 26) + BitConverter.ToUInt16(part, 28);
        if (from + file.Packed > part.Length) return null;
        var packed = new MemoryStream(part, from, (int)file.Packed);
        if (file.Method == 0) return packed.ToArray();
        if (file.Method != 8) return null;
        using var open = new System.IO.Compression.DeflateStream(packed, System.IO.Compression.CompressionMode.Decompress);
        var full = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; (n = await open.ReadAsync(buffer, cancel)) > 0;)
        {
            if (full.Length + n > 24 << 20) return null;
            full.Write(buffer, 0, n);
        }
        return full.ToArray();
    }

    /// <summary>A zip's own list of files, which is at its end.</summary>
    private static async Task<byte[]?> ListOf(Release release, CancellationToken cancel)
    {
        var tail = await Part(release, Math.Max(0, release.Size - (1 << 17)), release.Size, cancel);
        var end = tail.AsSpan().LastIndexOf("PK\x05\x06"u8);
        if (end < 0 || end + 20 > tail.Length) return null;
        long size = BitConverter.ToUInt32(tail, end + 12), start = BitConverter.ToUInt32(tail, end + 16);
        if (size > 16 << 20 || start + size > release.Size) return null; // Too long a list, or a kind of zip that keeps it elsewhere.
        var from = release.Size - tail.Length;
        return start >= from ? tail[(int)(start - from)..end] : await Part(release, start, start + size, cancel);
    }

    private static async Task<byte[]> Part(Release release, long from, long to, CancellationToken cancel)
    {
        using var ask = new HttpRequestMessage(HttpMethod.Get, release.Url);
        ask.Headers.Range = new RangeHeaderValue(from, to - 1);
        using var response = await Http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        // A server that ignores the range would send the whole file, which can be gigabytes.
        if (response.StatusCode != HttpStatusCode.PartialContent) throw new InvalidDataException("The server can't send part of a file.");
        return await ReadUpTo(response.Content, (int)(to - from), cancel: cancel) ?? throw new InvalidDataException("The server sent more than it was asked for.");
    }

    private readonly record struct Entry(string Name, int Method, long Packed, long At);

    private static List<Entry> FilesIn(byte[] list)
    {
        var files = new List<Entry>();
        for (var at = 0; at + 46 <= list.Length && list.AsSpan(at, 4).SequenceEqual("PK\x01\x02"u8);)
        {
            int name = BitConverter.ToUInt16(list, at + 28), extra = BitConverter.ToUInt16(list, at + 30), note = BitConverter.ToUInt16(list, at + 32);
            if (at + 46 + name > list.Length) break;
            files.Add(new(System.Text.Encoding.UTF8.GetString(list, at + 46, name).Replace('\\', '/'), BitConverter.ToUInt16(list, at + 10), BitConverter.ToUInt32(list, at + 20), BitConverter.ToUInt32(list, at + 42)));
            at += 46 + name + extra + note;
        }
        return files;
    }

    /// <summary>True when the files are one or more packages near the top, with no program beside them.</summary>
    public static bool IsMod(IReadOnlyCollection<string> names)
    {
        var packages = ModsIn(names);
        return packages.Count > 0
            && !names.Any(n => Path.GetExtension(n).ToLowerInvariant() is ".exe" or ".msi" or ".bat" or ".cmd" or ".ps1" && !packages.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The folders near the top that hold a finished package, each with a slash at its end. The top itself is an empty name.</summary>
    public static List<string> ModsIn(IReadOnlyCollection<string> names)
    {
        static string Folder(string name) => name[..(name.LastIndexOf('/') + 1)];
        static bool Named(string path, string name) => path.AsSpan(path.LastIndexOf('/') + 1).Equals(name, StringComparison.OrdinalIgnoreCase);
        var manifests = names.Where(n => Named(n, "manifest.json")).Select(Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packages = names.Where(n => Named(n, "layout.json")).Select(Folder).Where(manifests.Contains).ToList();
        return packages.Any(p => p.Count(c => c == '/') <= 3) ? packages : [];
    }

    /// <summary>The project a web address belongs to, as owner/name, or null.</summary>
    public static string? RepoOf(string? url) => url is not null && RepoAddress().Match(url) is { Success: true } m ? m.Groups[1].Value : null;

    internal static HttpClient CreateClient()
    {
        // Half a minute is for an answer, or for a download to begin. Downloads then have their own limit, for standing still.
        // It doesn't ask for anything packed, because then neither the size nor a part of a file would mean what it says.
        var http = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(10) }) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Feather", System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(2) ?? "0"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*", 0.5));
        return http;
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex FileName();

    [GeneratedRegex(@"^v(?=\d)", RegexOptions.IgnoreCase)]
    private static partial Regex CleanVersion();

    // Only numbers that read as a version. A lone 2020 or 2024 says which sim a file is for.
    [GeneratedRegex(@"(?<=[vV])\d+(\\\.\d+)*|\d+(\\\.\d+)+")]
    private static partial Regex VersionInName();

    [GeneratedRegex(@"^https://github\.com/([A-Za-z0-9-]+/(?!\.{1,2}(?:[/?#]|\z))[A-Za-z0-9._-]+?)(?:\.git)?(?:[/?#].*)?\z")]
    private static partial Regex RepoAddress();
}

public static partial class Versions
{
    /// <summary>Whether a release is newer than what's installed. Null when the two can't be compared fairly.</summary>
    public static bool? Newer(string installed, string latest)
    {
        var (have, get) = (Parts(installed), Parts(latest));
        if (have.Count == 0 || get.Count == 0) return null;
        // Some projects name releases by year and packages by number. Comparing those would always say "update".
        if (have[0] >= 1900 != get[0] >= 1900) return null;
        for (var i = 0; i < Math.Max(have.Count, get.Count); i++)
        {
            var (a, b) = (have.ElementAtOrDefault(i), get.ElementAtOrDefault(i));
            if (a != b) return b > a;
        }
        return false;
    }

    private static List<long> Parts(string text) => Number().Match(text) is { Success: true } m
        ? [.. m.Value.Split('.', '-').Select(p => long.TryParse(p, out var n) ? n : 0)]
        : [];

    [GeneratedRegex(@"\d{4}-\d\d-\d\d|\d+(\.\d+)*")]
    private static partial Regex Number();
}
