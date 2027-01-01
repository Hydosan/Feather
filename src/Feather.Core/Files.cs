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

    public static void Copy(string source, string destination, IProgress<double>? progress)
    {
        var files = new DirectoryInfo(source).EnumerateFiles("*", Walk).ToList();
        var total = Math.Max(1, files.Sum(f => f.Length));
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(destination))!).AvailableFreeSpace;
        if (free < total) throw new IOException($"Not enough space. This needs {Size(total)} and the drive has {Size(free)} free.");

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
