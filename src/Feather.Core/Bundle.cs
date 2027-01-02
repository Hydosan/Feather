using System.IO.Compression;
using System.Text.Json;

namespace Feather.Core;

public sealed record BundleMod(string Id, string Title, string Version, string? Page, bool On);

/// <summary>What a backup file holds.</summary>
public sealed class Bundle
{
    public int Format { get; set; } = 1;
    public DateTime Made { get; set; } = DateTime.UtcNow;
    public State State { get; set; } = new();
    public Dictionary<string, string> Graphics { get; set; } = [];
    /// <summary>The mods themselves stay out, because they can be huge. This says which ones there were and where from.</summary>
    public List<BundleMod> Mods { get; set; } = [];

    private const string Main = "feather.json";
    private const string PictureFolder = "pictures/";

    public void Save(string file, string pictures)
    {
        var partial = file + ".part";
        using (var zip = new ZipArchive(File.Create(partial), ZipArchiveMode.Create))
        {
            using (var text = zip.CreateEntry(Main).Open()) JsonSerializer.Serialize(text, this, Feather.Core.State.Json);
            foreach (var name in State.Pictures.Values.Select(n => Path.GetFileName(n)).Distinct(StringComparer.OrdinalIgnoreCase))
                if (File.Exists(Path.Combine(pictures, name))) zip.CreateEntryFromFile(Path.Combine(pictures, name), PictureFolder + name);
        }
        File.Move(partial, file, overwrite: true);
    }

    public static Bundle Read(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            var entry = zip.GetEntry(Main);
            if (entry is null || entry.Length > 64 << 20) throw new InvalidDataException();
            using var text = entry.Open();
            var bundle = JsonSerializer.Deserialize<Bundle>(text, Feather.Core.State.Json) ?? throw new InvalidDataException();
            if (bundle.Format != 1) throw new NotSupportedException();
            (bundle.State, bundle.Graphics) = ((bundle.State ?? new()).Whole(), bundle.Graphics ?? []);
            bundle.Mods = [.. (bundle.Mods ?? []).Where(m => m is { Id: not null, Title: not null }).Take(20_000)];
            return bundle;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException)
        {
            throw new InvalidDataException($"{Path.GetFileName(file)} isn't a Feather backup.");
        }
        catch (NotSupportedException)
        {
            throw new InvalidDataException("This backup was made by a newer Feather. Update Feather, then try again.");
        }
    }

    /// <summary>
    /// The settings to use here. Anything about the other PC's drives is left out unless it exists on this one too.
    /// A backup can come from someone else, so it never makes a program start by itself.
    /// </summary>
    public State For(State here)
    {
        var state = State;
        // Only asking whether something is there already contacts the other computer a network path names.
        static bool IsHere(string? path) => path is not null && Path.IsPathFullyQualified(path) && !path.Replace('/', '\\').StartsWith(@"\\");
        static bool IsPage(string? page) => Uri.TryCreate(page, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http";
        foreach (var choice in state.Mods.Values.Where(c => c.Page is not null && !IsPage(c.Page))) choice.Page = null;
        foreach (var (id, tool) in state.Tools.ToList())
        {
            if (tool.Path is null) continue;
            if (!IsHere(tool.Path) || !File.Exists(tool.Path)) state.Tools.Remove(id);
            else tool.Starts = false;
        }
        foreach (var (id, linked) in state.LinkedTools.ToList())
        {
            if (here.LinkedTools.GetValueOrDefault(id) is { } mine)
            {
                state.LinkedTools[id] = mine;
                continue;
            }
            if (id != Feather.Core.Tools.IdFor(linked.Repo) || GitHub.RepoOf($"https://github.com/{linked.Repo}") != linked.Repo)
            {
                state.LinkedTools.Remove(id);
                state.Tools.Remove(id);
                continue;
            }
            // Which program that is gets found out again, once it's installed here.
            (linked.InstalledName, linked.Before, linked.Release, linked.Program) = ("", null, null, null);
            if (state.Tools.GetValueOrDefault(id) is { } follows) follows.Starts = false;
        }
        foreach (var (mod, name) in state.Pictures.ToList())
            if (!Paths.SafeName(name) || !IsPicture(name)) state.Pictures.Remove(mod);
        (state.CustomConfig, state.PackagesPath, state.LibraryPath, state.Elsewhere) = (here.CustomConfig, here.PackagesPath, here.LibraryPath, here.Elsewhere);
        foreach (var (id, program) in state.Studios.ToList())
        {
            if (here.Studios.GetValueOrDefault(id) == program) continue;
            if (!IsHere(program) || !File.Exists(program)) state.Studios.Remove(id);
            else if (state.Tools.GetValueOrDefault(id) is { } follows) follows.Starts = false;
        }
        if (!IsHere(state.DownloadFolder) || !Directory.Exists(state.DownloadFolder)) state.DownloadFolder = here.DownloadFolder;
        (state.DriverVersion, state.DriverSince, state.Hunt, state.IsSetUp) = (here.DriverVersion, here.DriverSince, null, true);
        state.Parked = null;
        return state;
    }

    private static bool IsPicture(string name) => Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp";

    public static void UnpackPictures(string file, string pictures)
    {
        using var zip = ZipFile.OpenRead(file);
        Directory.CreateDirectory(pictures);
        foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(PictureFolder) && e.FullName == PictureFolder + e.Name && Paths.SafeName(e.Name) && IsPicture(e.Name) && e.Length < 40 << 20))
            entry.ExtractToFile(Path.Combine(pictures, entry.Name), overwrite: true);
    }
}
