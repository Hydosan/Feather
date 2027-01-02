using System.Text.Json;
using System.Text.RegularExpressions;

namespace Feather.Core;

/// <summary>What a look for a newer Feather came to.</summary>
/// <param name="Release">The newest release, whichever version this is. Null when there's none with a setup program.</param>
/// <param name="At">When GitHub said so.</param>
/// <param name="Problem">Why it couldn't be asked just now, when this is what it said earlier.</param>
public sealed record Newest(Release? Release, DateTime At, string? Problem);

/// <summary>
/// Looks for a newer Feather in the releases of its own GitHub project. The project is named when Feather
/// is built. Without one there is nowhere to look, and the app says so.
/// </summary>
public sealed partial class SelfUpdate(Env env, GitHub github, string? repo, string version)
{
    public const string SetupName = "Feather-Setup.exe";
    /// <summary>A small file beside the setup program that says what it is. Unlike GitHub's lists, files can be read as often as needed.</summary>
    public const string InfoName = "feather.json";

    public bool IsSetUp => repo is { Length: > 0 };

    public string Page => $"https://github.com/{repo}";

    /// <param name="keep">How old an earlier answer may be.</param>
    public async Task<Newest> Look(TimeSpan? keep = null, CancellationToken cancel = default)
    {
        if (!IsSetUp) return new(null, DateTime.UtcNow, null);
        var age = keep ?? TimeSpan.FromHours(6);
        try
        {
            var info = await github.Ask($"{Page}/releases/latest/download/{InfoName}", repo!.Replace('/', '-') + "-self", age, cancel);
            if (Read(repo, info.Json) is { } release) return new(release, info.At, info.Problem);
        }
        catch (Exception e) when (!cancel.IsCancellationRequested && e is IOException or HttpRequestException or TaskCanceledException) { /* The list below may still answer. */ }
        // Releases up to 0.4.1 don't have that file, so those come from GitHub's list.
        var list = await github.Release(repo!, null, cancel, age);
        return new(GitHub.Find(repo!, $"^{Regex.Escape(SetupName)}$", list.Json), list.At, list.Problem);
    }

    /// <summary>Takes in the small file. Only a version, a size, a checksum and words come from it. The address of the setup program doesn't.</summary>
    internal static Release? Read(string repo, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            string Text(string name) => doc.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
            var (number, sum) = (Text("version"), Text("sha256"));
            if (!Number().IsMatch(number) || !Checksum().IsMatch(sum) || !doc.RootElement.GetProperty("size").TryGetInt64(out var size) || size is < 1 or > 1L << 30) return null;
            return new Release(number, doc.RootElement.GetProperty("published").GetDateTime(), SetupName, $"https://github.com/{repo}/releases/download/v{number}/{SetupName}", size, sum) { News = Text("news") };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return null; }
    }

    public bool IsNewer(Release release) => Versions.Newer(version, release.Version) == true;

    /// <summary>Downloads the setup program. It is only kept when it matches the checksum published with it.</summary>
    public async Task<string> Download(Release release, IProgress<double>? progress, CancellationToken cancel = default)
    {
        var file = Path.Combine(env.Data, "downloads", SetupName);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await GitHub.Download(release, file, progress, cancel);
        return file;
    }

    [GeneratedRegex(@"^\d{1,4}(\.\d{1,5}){1,3}\z")]
    private static partial Regex Number();
    [GeneratedRegex(@"^[0-9a-fA-F]{64}\z")]
    private static partial Regex Checksum();
}
