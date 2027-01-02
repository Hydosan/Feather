namespace Feather.Core;

/// <summary>
/// Looks for a newer Feather in the releases of its own GitHub project. The project is named when Feather
/// is built. Without one there is nowhere to look, and the app says so.
/// </summary>
public sealed class SelfUpdate(Env env, GitHub github, string? repo, string version)
{
    public const string SetupName = "Feather-Setup.exe";

    public bool IsSetUp => repo is { Length: > 0 };

    public string Page => $"https://github.com/{repo}";

    /// <summary>The newest release, whichever version this is. Null when there's none with a setup program.</summary>
    /// <param name="keep">How old an earlier answer may be.</param>
    public async Task<Release?> Newest(TimeSpan? keep = null, CancellationToken cancel = default) =>
        IsSetUp ? GitHub.Find(repo!, $"^{System.Text.RegularExpressions.Regex.Escape(SetupName)}$", await github.LatestJson(repo!, cancel, keep)) : null;

    public bool IsNewer(Release release) => Versions.Newer(version, release.Version) == true;

    /// <summary>The newest release when it's newer than this one, else null.</summary>
    public async Task<Release?> Newer(TimeSpan? keep = null, CancellationToken cancel = default) => await Newest(keep, cancel) is { } release && IsNewer(release) ? release : null;

    /// <summary>Downloads the setup program. It is only kept when it matches the checksum GitHub published.</summary>
    public async Task<string> Download(Release release, IProgress<double>? progress, CancellationToken cancel = default)
    {
        var file = Path.Combine(env.Data, "downloads", SetupName);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await GitHub.Download(release, file, progress, cancel);
        return file;
    }
}
