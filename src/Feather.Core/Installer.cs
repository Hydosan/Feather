using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Feather.Core;

public sealed record StagedPackage(string Path, Addon Info, string? ReplacesVersion)
{
    public bool Replaces => ReplacesVersion is not null;
}

/// <summary>An unpacked download, waiting to be moved into the library.</summary>
public sealed record Staged(string Folder, string Source, IReadOnlyList<StagedPackage> Packages);

/// <summary>Installs mods from archives or folders, whatever shape they were packed in.</summary>
public sealed partial class Installer(Library library)
{
    private const string Damaged = "This archive is damaged or only partly downloaded. Download it again.";
    private static readonly string[] Archives = [".zip", ".rar", ".7z", ".tar", ".gz", ".tgz"];
    private string StagingRoot => Path.Combine(library.Root, ".staging");

    public static bool IsArchive(string path) => Archives.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Unpacks into the library's own drive and lists the packages found inside.</summary>
    public Staged Stage(string source, IReadOnlyList<Addon> current, IProgress<double>? progress = null)
    {
        var folder = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            if (Directory.Exists(source))
                Files.Copy(source, Path.Combine(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(source))), progress);
            else if (IsArchive(source))
                Unpack(source, folder, progress);
            else
                throw new InvalidDataException($"{Path.GetFileName(source)} isn't a mod archive. Feather can install zip, 7z and rar files, or a folder.");

            if (Library.IsPackage(folder))
            {
                // The files were packed without their folder, so the archive's name has to do.
                var wrapped = Path.Combine(StagingRoot, Path.GetFileName(folder) + "w");
                Directory.Move(folder, wrapped);
                Directory.CreateDirectory(folder);
                Directory.Move(wrapped, Path.Combine(folder, Path.GetFileNameWithoutExtension(source)));
            }
            else if (Directory.GetFileSystemEntries(folder) is [var only] && Library.IsPackage(only) && OwnName(Path.GetFileName(only), source) is var name && name != Path.GetFileName(only))
            {
                Directory.Move(only, Path.Combine(folder, name));
            }
            var found = Library.FindPackages(folder, 8).ToList();
            if (found.Count == 0)
            {
                // Some downloads wrap each variant in its own archive.
                foreach (var inner in Directory.EnumerateFiles(folder, "*", Files.Walk).Where(IsArchive).ToList())
                {
                    Unpack(inner, inner + ".contents", null);
                    File.Delete(inner);
                }
                found = [.. Library.FindPackages(folder, 8)];
            }
            if (found.Count == 0)
                throw new InvalidDataException($"There's no mod in {Path.GetFileName(source)}. It may be a program or a document. Open it to check.");

            return new Staged(folder, source, [.. found.Select(path =>
            {
                var info = Library.Read(path, Place.Library, false);
                var old = current.FirstOrDefault(a => a.Id.Equals(info.Id, StringComparison.OrdinalIgnoreCase));
                return new StagedPackage(path, info, old is null ? null : old.Version.Length > 0 ? old.Version : "an older copy");
            })]);
        }
        catch
        {
            Discard(folder);
            throw;
        }
    }

    /// <summary>
    /// GitHub packs a project's own files in a folder with the branch or version behind its name. The sim goes by
    /// that folder's name, so a mod would be another one with each version.
    /// </summary>
    internal static string OwnName(string folder, string archive)
    {
        var name = BranchBehind().Replace(folder, "");
        var packed = Path.GetFileNameWithoutExtension(archive);
        return name == folder && folder.StartsWith(packed + "-", StringComparison.OrdinalIgnoreCase) && VersionOnly().IsMatch(folder[(packed.Length + 1)..]) ? packed : name;
    }

    [GeneratedRegex(@"(?<=.)-(HEAD|main|master|[0-9a-f]{40})$")]
    private static partial Regex BranchBehind();
    [GeneratedRegex(@"^v?\d+(\.\d+)+[\w.-]*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionOnly();

    /// <summary>Files the chosen packages in the library and, when the sim is on this PC, turns them on.</summary>
    public List<string> Commit(Staged staged, IEnumerable<StagedPackage> chosen, IReadOnlyList<Addon> current)
    {
        var installed = new List<string>();
        foreach (var package in chosen)
        {
            var id = package.Info.Id;
            if (!Paths.SafeName(id)) throw new InvalidDataException($"{id} isn't a folder name Windows allows.");
            var old = current.FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (old is { Place: Place.Elsewhere } && Directory.Exists(old.Path))
                throw new IOException($"{old.Title} is managed from {old.Path}. Remove it there first, then install this version.");

            var destination = old is { Place: Place.Library } ? old.Path : library.HomeFor(library.Chosen(package.Info));
            var link = library.Community is null ? null : library.EntryFor(id);
            var aside = old is not null && Directory.Exists(old.Path) ? old.Path + ".replaced" : null;

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (link is not null && Junction.Is(link)) Junction.Remove(link);
            if (aside is not null) Directory.Move(old!.Path, aside);
            try
            {
                Directory.Move(package.Path, destination);
            }
            catch
            {
                if (aside is not null)
                {
                    Directory.Move(aside, old!.Path);
                    if (link is not null && old is { Place: Place.Library, Enabled: true }) Junction.Create(link, old.Path);
                }
                throw;
            }
            if (link is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                Junction.Create(link, destination);
            }
            if (aside is not null) library.KeepPrevious(aside, id);
            library.Forget(destination);
            installed.Add(id);
        }
        Discard(staged.Folder);
        return installed;
    }

    public void Discard(string folder)
    {
        if (!Paths.Inside(StagingRoot, folder) || !Directory.Exists(folder)) return;
        Files.DeleteTree(folder);
        if (!Directory.EnumerateFileSystemEntries(StagingRoot).Any()) Directory.Delete(StagingRoot);
    }

    private void Unpack(string archive, string folder, IProgress<double>? progress)
    {
        Directory.CreateDirectory(folder);
        if (Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Unzip(archive, folder, progress);
                return;
            }
            catch (InvalidDataException) when (HasZipHeader(archive))
            {
                // A compression method .NET lacks. Windows' own unpacker knows more of them.
            }
        }
        UnpackWithWindows(archive, folder, progress);
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("This archive contains links to other folders, which mods never need. It was not installed.");
        }
    }

    private static bool HasZipHeader(string archive)
    {
        using var file = File.OpenRead(archive);
        return file.ReadByte() == 'P' && file.ReadByte() == 'K';
    }

    private static void Unzip(string archive, string folder, IProgress<double>? progress)
    {
        using var zip = ZipFile.OpenRead(archive);
        var total = Math.Max(1, zip.Entries.Sum(e => e.Length));
        Files.EnsureSpace(folder, total);
        long done = 0;
        foreach (var entry in zip.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            if (!Paths.Inside(folder, target))
            {
                if (Paths.Same(folder, target)) continue;
                throw new IOException("This archive tries to write outside its own folder. It was not installed.");
            }
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            done += entry.Length;
            progress?.Report(done / (double)total);
        }
    }

    /// <summary>Windows 11 ships bsdtar, which reads 7z and rar and refuses paths that climb out of the folder.</summary>
    private void UnpackWithWindows(string archive, string folder, IProgress<double>? progress)
    {
        Files.EnsureSpace(folder, new FileInfo(archive).Length);
        var entries = Tar(["-tf", archive], null).Count;
        if (entries == 0) throw new InvalidDataException(Damaged);
        var done = 0;
        // Nothing says beforehand how much comes out, so the drive is watched while it's being written.
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
        Tar(["-xvf", archive, "-C", folder], () => progress?.Report(Math.Min(1, ++done / (double)Math.Max(1, entries))), mayGoOn: () => Free(drive) > Spare);
    }

    /// <summary>The names of the files in an archive, without unpacking it.</summary>
    internal static List<string> NamesIn(string archive, CancellationToken cancel) => Tar(["-tf", archive], null, cancel);

    /// <summary>What unpacking has to leave free on a drive.</summary>
    private const long Spare = 1L << 30;
    /// <summary>A test uses its own.</summary>
    internal Func<DriveInfo, long> Free { get; init; } = drive => drive.AvailableFreeSpace;

    private static List<string> Tar(string[] args, Action? onLine, CancellationToken cancel = default, Func<bool>? mayGoOn = null)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        const string Full = "Not enough space. What's in this archive doesn't fit on the drive, so it was not installed.";
        if (mayGoOn?.Invoke() == false) throw new IOException(Full);
        using var tar = Process.Start(info)!;
        var output = new List<string>();
        var messages = new List<string>();
        tar.OutputDataReceived += (_, e) => { if (e.Data is not null) output.Add(e.Data); };
        tar.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            if (e.Data.StartsWith("x ")) onLine?.Invoke();
            else messages.Add(e.Data);
        };
        tar.BeginOutputReadLine();
        tar.BeginErrorReadLine();
        void Stop() { try { tar.Kill(); } catch (InvalidOperationException) { /* It just finished. */ } }
        using (cancel.Register(Stop))
        {
            var full = false;
            while (mayGoOn is not null && !tar.WaitForExit(100))
            {
                if (full || mayGoOn()) continue;
                full = true;
                Stop();
            }
            tar.WaitForExit(); // Also waits for its last lines.
            if (full) throw new IOException(Full);
        }
        cancel.ThrowIfCancellationRequested();
        if (tar.ExitCode == 0) return output;
        var reason = messages.LastOrDefault(m => !m.Contains("Error exit delayed")) ?? "";
        throw new InvalidDataException(reason.Contains("encrypt", StringComparison.OrdinalIgnoreCase) || reason.Contains("passphrase", StringComparison.OrdinalIgnoreCase)
            ? "This archive needs a password. Unpack it yourself, then drop the folder here."
            : Damaged);
    }
}
