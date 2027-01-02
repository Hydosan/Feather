using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;

namespace Feather.Core;

public static partial class Files
{
    public static void Recycle(string path)
    {
        if (Directory.Exists(path))
            FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else if (File.Exists(path))
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }

    /// <summary>
    /// Deletes a folder. Links inside it are removed without touching what they point to.
    /// Directory.Delete can't do this: it reports "access denied" on junctions without admin rights.
    /// </summary>
    public static void DeleteTree(string path)
    {
        var folder = new DirectoryInfo(path);
        if (folder.Exists && folder.LinkTarget is not null)
        {
            folder.Delete(); // A link goes by itself. What it points to belongs to someone else.
            return;
        }
        foreach (var entry in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0 }))
        {
            if (entry is DirectoryInfo && !entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                DeleteTree(entry.FullName);
                continue;
            }
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly)) entry.Attributes &= ~FileAttributes.ReadOnly;
            entry.Delete();
        }
        if (folder.Attributes.HasFlag(FileAttributes.ReadOnly)) folder.Attributes &= ~FileAttributes.ReadOnly;
        folder.Delete();
    }

    /// <summary>
    /// Moves a folder. Across drives it copies, checks the copy, and only then removes the original.
    /// </summary>
    public static void Move(string source, string destination, IProgress<double>? progress)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (Paths.SameVolume(source, destination))
        {
            Directory.Move(source, destination);
            return;
        }

        EnsureWhole(source);
        var partial = destination + ".moving";
        if (Directory.Exists(partial)) DeleteTree(partial);
        try
        {
            Copy(source, partial, progress);
            Directory.Move(partial, destination);
        }
        catch
        {
            if (Directory.Exists(partial)) DeleteTree(partial);
            throw;
        }
        DeleteTree(source);
    }

    /// <summary>A copy leaves out links, and what Windows won't let anyone read. So with any of those inside, the original has to stay.</summary>
    internal static void EnsureWhole(string folder)
    {
        if (new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Everything).Any(e => e.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException($"{Path.GetFileName(folder)} has links or online-only files in it, so Feather can't move it to another drive without losing them. Move it yourself.");
    }

    public static void Copy(string source, string destination, IProgress<double>? progress)
    {
        var files = new DirectoryInfo(source).EnumerateFiles("*", Walk).ToList();
        var total = Math.Max(1, files.Sum(f => f.Length));
        EnsureSpace(destination, total);

        long done = 0;
        foreach (var dir in new DirectoryInfo(source).EnumerateDirectories("*", Walk))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir.FullName)));
        Directory.CreateDirectory(destination);
        foreach (var file in files)
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file.FullName));
            file.CopyTo(target, overwrite: true);
            if (new FileInfo(target).Length != file.Length) throw new IOException($"{file.Name} didn't copy completely.");
            done += file.Length;
            progress?.Report(done / (double)total);
        }
    }

    /// <summary>Recursive listing that includes hidden files but never follows links.</summary>
    public static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
    };

    /// <summary>The same with everything in it. Stops with an error at anything Windows won't let Feather look at.</summary>
    private static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Writes a file in one go, so a crash leaves either the old one or the new one and never half of it.</summary>
    public static void Save(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var partial = $"{file}.{Guid.NewGuid().ToString("N")[..8]}.new";
        try
        {
            File.WriteAllText(partial, text);
            File.Move(partial, file, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    /// <summary>Clears what has been in a folder of downloads for longer than this. Files keep the date their makers gave them, so it goes by when they came here.</summary>
    public static void ClearOlder(string folder, TimeSpan age)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList())
        {
            try
            {
                var came = entry is DirectoryInfo inner ? inner.EnumerateFiles("*", Walk).Select(f => f.CreationTimeUtc).Append(inner.CreationTimeUtc).Max() : entry.CreationTimeUtc;
                if (DateTime.UtcNow - came < age) continue;
                if (entry is DirectoryInfo) DeleteTree(entry.FullName);
                else entry.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Still in use. Next time. */ }
        }
    }

    /// <summary>Unpacks a zip, if there's room for it. Entries that would land outside the folder are refused.</summary>
    public static async Task Unzip(string zip, string folder, CancellationToken cancel = default)
    {
        long needed;
        using (var packed = System.IO.Compression.ZipFile.OpenRead(zip)) needed = packed.Entries.Sum(e => e.Length);
        EnsureSpace(folder, needed);
        await System.IO.Compression.ZipFile.ExtractToDirectoryAsync(zip, folder, overwriteFiles: true, cancel);
    }

    public static void EnsureSpace(string folder, long needed)
    {
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        if (free < needed) throw new IOException($"Not enough space. This needs {Size(needed)} and the drive has {Size(free)} free.");
    }

    /// <summary>Puts new files over old ones of the same name and leaves the rest. If one can't be replaced, everything goes back to how it was.</summary>
    public static void Overlay(string from, string folder)
    {
        Directory.CreateDirectory(folder);
        var aside = Path.Combine(folder, ".before");
        if (Directory.Exists(aside)) DeleteTree(aside);
        var (moved, placed) = (new List<string>(), new List<string>());
        void Place(string source, string target)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Move(source, target);
        }
        try
        {
            foreach (var file in Directory.EnumerateFiles(from, "*", Walk).ToList())
            {
                var name = Path.GetRelativePath(from, file);
                var target = Path.Combine(folder, name);
                if (File.Exists(target))
                {
                    Place(target, Path.Combine(aside, name));
                    moved.Add(name);
                }
                Place(file, target);
                placed.Add(name);
            }
        }
        catch
        {
            foreach (var name in placed) File.Delete(Path.Combine(folder, name));
            foreach (var name in moved) Place(Path.Combine(aside, name), Path.Combine(folder, name));
            if (Directory.Exists(aside)) DeleteTree(aside);
            throw;
        }
        if (Directory.Exists(aside)) DeleteTree(aside);
    }

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1000 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value.ToString(value < 10 ? "0.0" : "0")} {units[unit]}";
    }

    /// <summary>A file with a length but almost no disk use, for the tests.</summary>
    public static void CreateSparse(string path, long length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write);
        DeviceIoControl(file.SafeFileHandle, 0x000900C4, 0, 0, 0, 0, out _, 0);
        file.SetLength(length);
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle device, uint code, nint input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);
}
