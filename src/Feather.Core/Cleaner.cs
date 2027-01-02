namespace Feather.Core;

public enum CleanScope { Old, All }

public sealed record CleanItem(
    string Id, string Label, string What, string After,
    long Total, long Old, bool CanSplit, bool Suggested, string Reason);

public sealed record CleanResult(long Freed, int Skipped);

/// <summary>
/// Clears caches the sim or graphics driver rebuilds on its own. It only ever touches the
/// folders listed in Targets, never follows links, and leaves anything in use alone.
/// </summary>
public sealed class Cleaner(Env env, SimInstall? install, State state)
{
    /// <summary>The Feather folder, for the earlier mod versions kept there.</summary>
    public string? Library { get; set; }
    private const int OldAfterDays = 30;
    private const long WorthIt = 200L << 20;

    private sealed record Target(string Id, string Label, string What, string After, bool Shaders, bool SimFiles, string[] Places, Func<string, bool>? Keep = null);

    private IEnumerable<Target> Targets()
    {
        yield return new("nvidia", "NVIDIA shader cache", "Compiled graphics code from every game on this PC.",
            "Games rebuild what they need, so the first launch after this is slower.", true, false,
            [
                Path.Combine(env.Local, "NVIDIA", "DXCache"),
                Path.Combine(env.Local, "NVIDIA", "GLCache"),
                Path.Combine(env.LocalLow, "NVIDIA", "PerDriverVersion", "DXCache"),
            ]);
        yield return new("amd", "AMD shader cache", "Compiled graphics code from every game on this PC.",
            "Games rebuild what they need, so the first launch after this is slower.", true, false,
            [Path.Combine(env.Local, "AMD", "DxCache"), Path.Combine(env.Local, "AMD", "DxcCache")]);
        yield return new("directx", "DirectX shader cache", "Windows' own copy of compiled graphics code.",
            "Windows rebuilds it as you use your PC.", true, false, [Path.Combine(env.Local, "D3DSCache")]);

        if (Library is not null)
            yield return new("previous", "Earlier mod versions", "The version each of your mods had before its last update.",
                "You can't go back to those versions any more. Your mods stay as they are.", false, false, [Path.Combine(Library, Feather.Core.Library.PreviousFolder)]);
        if (install?.DataDir is { } data)
        {
            yield return new("rolling", "Rolling cache", "Scenery the sim has already streamed.",
                "The sim streams it again as you fly, so your usual routes load slower at first.", false, true,
                [Path.Combine(data, "ROLLINGCACHE.CCC")]);
            yield return new("indexes", "Scenery indexes", "The sim's list of installed scenery.",
                "The next start takes a few minutes longer.", false, true, [Path.Combine(data, "SceneryIndexes")]);
            yield return new("wasm", "Compiled aircraft systems", "Aircraft code compiled for this PC. Saved aircraft data is kept.",
                "Each complex aircraft takes longer to load the first time.", false, true,
                [Path.Combine(data, "WASM"), Path.Combine(Path.GetDirectoryName(data)!, "LocalState", "WASM")],
                // Aircraft keep their own saves, such as airframe hours and options, in "work".
                path => Paths.Has(path, "work"));
        }
        if (install is null) yield break;
        yield return new("streamed", "Streamed aircraft and airports", "Content the sim downloaded while you flew.",
            "The sim downloads it again when you use it.", false, true, [Path.Combine(install.PackagesPath, "StreamedPackages")]);
    }

    public List<CleanItem> Scan() => [.. Targets().AsParallel().AsOrdered().Select(Measure).Where(i => i.Total > 0)];

    /// <summary>Remembers when the graphics driver last changed, so stale shaders can be told apart.</summary>
    public bool NoteDriver(string version)
    {
        if (version.Length == 0 || state.DriverVersion == version) return false;
        // The first run can't know when the current driver arrived.
        state.DriverSince = state.DriverVersion is null ? null : DateTime.UtcNow;
        state.DriverVersion = version;
        return true;
    }

    private CleanItem Measure(Target target)
    {
        long total = 0, old = 0;
        foreach (var file in FilesOf(target))
        {
            total += file.Length;
            if (target.Shaders && IsOld(file)) old += file.Length;
        }

        var suggested = target.Shaders && old >= WorthIt;
        var reason = suggested
            ? state.DriverSince is { } since && since > DateTime.UtcNow.AddDays(-OldAfterDays)
                ? $"{Files.Size(old)} is from before your last driver update or hasn't been used for a month."
                : $"{Files.Size(old)} hasn't been used for a month."
            : target.Id switch
            {
                "rolling" => "Clear it if scenery looks wrong after a sim update.",
                "indexes" => "Clear it if mod scenery is missing.",
                "wasm" => "Clear it if an aircraft stops loading after an update.",
                "streamed" or "previous" => "Clear it if you need the space.",
                _ => "Nothing worth clearing. Most of it is in use.",
            };
        return new CleanItem(target.Id, target.Label, target.What, target.After, total, old, target.Shaders, suggested, reason);
    }

    private bool IsOld(FileInfo file)
    {
        var used = file.LastWriteTimeUtc > file.LastAccessTimeUtc ? file.LastWriteTimeUtc : file.LastAccessTimeUtc;
        return used < DateTime.UtcNow.AddDays(-OldAfterDays) || state.DriverSince is { } since && file.LastWriteTimeUtc < since;
    }

    private static IEnumerable<FileInfo> FilesOf(Target target)
    {
        foreach (var place in target.Places)
        {
            if (Junction.Is(place)) continue;
            if (File.Exists(place))
            {
                yield return new FileInfo(place);
            }
            else if (Directory.Exists(place))
            {
                foreach (var file in new DirectoryInfo(place).EnumerateFiles("*", Files.Walk))
                    if (target.Keep?.Invoke(Path.GetRelativePath(place, file.FullName)) != true) yield return file;
            }
        }
    }

    public CleanResult Clean(string id, CleanScope scope, IProgress<double>? progress = null)
    {
        var target = Targets().Single(t => t.Id == id);
        if (target.SimFiles && !env.IsTest && Sim.IsRunning())
            throw new InvalidOperationException($"Close the sim before clearing its {target.Label.ToLowerInvariant()}.");

        var files = FilesOf(target).Where(f => scope == CleanScope.All || IsOld(f)).ToList();
        long freed = 0;
        int skipped = 0, done = 0;
        foreach (var file in files)
        {
            var size = file.Length;
            try
            {
                file.Delete();
                freed += size;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skipped++; // Open in a running game or the driver. It is cleared next time.
            }
            progress?.Report(++done / (double)files.Count);
        }
        if (id == "previous" && skipped == 0 && Directory.Exists(target.Places[0])) Files.DeleteTree(target.Places[0]);
        return new CleanResult(freed, skipped);
    }
}
