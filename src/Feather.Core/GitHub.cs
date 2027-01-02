using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Feather.Core;

public sealed record Release(string Version, DateTime Published, string File, string Url, long Size, string Sha256)
{
    /// <summary>What the makers wrote about it.</summary>
    public string News { get; init; } = "";

    /// <summary>The first lines of that as plain text, without links and lists of names.</summary>
    public string ShortNews
    {
        get
        {
            var lines = Regex.Replace(News, @"<!--.*?-->|!\[[^\]]*\]\([^)]*\)|<[^>]+>", "", RegexOptions.Singleline).Split('\n')
                .Select(l => Regex.Replace(Regex.Replace(l, @"\[([^\]]+)\]\([^)]*\)", "$1"), @"(\s+by\s+@\S+)?(\s+in)?\s+https?://\S+|\*\*|__|`", "").Trim())
                .Where(l => l.Length > 2 && !l.StartsWith('#') && l.Any(char.IsLetter) && !l.Contains("Full Changelog"))
                .Select(l => l is ['*' or '-' or '+', ' ', ..] ? "\u2022 " + l[2..].Trim() : l).Take(8).ToList();
            var text = string.Join("\n", lines);
            return text.Length > 700 ? text[..text.LastIndexOf(' ', 700)] + "\u2026" : text;
        }
    }
}

/// <summary>
/// Reads GitHub's public lists. Answers are kept on disk, because GitHub allows only 60 anonymous
/// lookups an hour, and an older answer is used when GitHub can't be reached.
/// </summary>
public sealed partial class GitHub(Env env)
{
    /// <summary>The one connection everything uses. Checks put their own in its place, so they never go online.</summary>
    public static HttpClient Http { get; set; } = CreateClient();
    private readonly Lock _writing = new();

    public async Task<string> Read(string path, string name, TimeSpan keep, CancellationToken cancel = default)
    {
        var cache = Path.Combine(env.Data, "releases", name + ".json");
        if (File.Exists(cache) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < keep) return await File.ReadAllTextAsync(cache, cancel);
        string json;
        try
        {
            using var response = await Http.GetAsync("https://api.github.com/" + path, cancel);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new IOException("GitHub is limiting lookups from your network. Try again in an hour.");
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                json = "{}"; // A project without releases. Worth remembering too.
            }
            else
            {
                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync(cancel);
            }
        }
        catch (Exception e) when (e is IOException or HttpRequestException && File.Exists(cache))
        {
            return await File.ReadAllTextAsync(cache, cancel);
        }
        lock (_writing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            File.WriteAllText(cache, json);
        }
        return json;
    }

    public Task<string> LatestJson(string repo, CancellationToken cancel = default, TimeSpan? keep = null) =>
        Read($"repos/{repo}/releases/latest", repo.Replace('/', '-'), keep ?? TimeSpan.FromHours(6), cancel);

    /// <summary>One release by its tag, for projects that keep a separate one for each sim. Null means the newest.</summary>
    public Task<string> ReleaseJson(string repo, string? tag, CancellationToken cancel = default, TimeSpan? keep = null) => tag is null ? LatestJson(repo, cancel, keep) :
        Read($"repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}", FileName().Replace(repo + "-" + tag, "-"), keep ?? TimeSpan.FromHours(6), cancel);

    /// <summary>The first file in a release that fits, or null. Only files in the project's own releases count.</summary>
    public static Release? Find(string repo, string pattern, string json) => FilesOf(repo, json, pattern).FirstOrDefault();

    /// <summary>The files in a release, in the order GitHub gives them.</summary>
    public static IEnumerable<Release> FilesOf(string repo, string json, string pattern = "")
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("assets", out var assets)) yield break;
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString()!;
            if (!Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase)) continue;
            var url = asset.GetProperty("browser_download_url").GetString()!;
            if (!url.StartsWith($"https://github.com/{repo}/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{name} isn't hosted in the project's own GitHub releases, so it was not used.");
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            var tag = root.GetProperty("tag_name").GetString()!;
            var published = root.GetProperty("published_at").GetDateTime();
            // A tag like "assets/msfs2024/stable" keeps its name and gets new files, so those go by the file's date.
            var rolling = tag.Contains('/') && asset.TryGetProperty("updated_at", out var changed) && changed.ValueKind == JsonValueKind.String;
            if (rolling) published = asset.GetProperty("updated_at").GetDateTime();
            yield return new Release(
                rolling ? published.ToString("yyyy-MM-dd") : VersionOf(tag),
                published,
                name, url, asset.GetProperty("size").GetInt64(),
                digest.StartsWith("sha256:") ? digest[7..] : "")
            {
                News = root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
            };
        }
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

    /// <summary>Downloads a file and keeps it only when it matches the checksum GitHub published.</summary>
    /// <param name="known">How many bytes there have to be, for a file without a checksum that the person was told about. Below 0 when that isn't known either.</param>
    public static async Task Download(Release release, string file, IProgress<double>? progress, CancellationToken cancel, long? known = null)
    {
        if (release.Sha256.Length == 0 && known is null)
            throw new InvalidDataException($"GitHub has no checksum for {release.File}, so Feather can't confirm the download. Get it from its page instead.");
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(file))!).AvailableFreeSpace;
        if (free < release.Size) throw new IOException($"Not enough space. The download is {Files.Size(release.Size)} and the drive has {Files.Size(free)} free.");
        var partial = file + ".part";
        try
        {
            using (var response = await Http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, cancel))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancel);
                await using var target = File.Create(partial);
                var buffer = new byte[1 << 17];
                long done = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                    done += read;
                    progress?.Report(known < 0 ? -1 : Math.Min(1, done / (double)Math.Max(1, release.Size)));
                }
                if (known >= 0 && done != known) throw new InvalidDataException("The download isn't the size GitHub says it is, so it was deleted. Try again.");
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
        return await response.Content.ReadAsByteArrayAsync(cancel);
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

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(60) };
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

    [GeneratedRegex(@"^https://github\.com/([A-Za-z0-9-]+/[A-Za-z0-9._-]+?)(?:\.git)?(?:[/?#].*)?$")]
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
