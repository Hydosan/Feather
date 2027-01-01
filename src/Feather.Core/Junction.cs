using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Feather.Core;

/// <summary>
/// Directory junctions. Unlike symbolic links they need no admin rights or developer
/// mode, which is why mod linkers use them for the Community folder.
/// </summary>
public static partial class Junction
{
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint SetReparsePoint = 0x000900A4;
    private const uint MountPointTag = 0xA0000003;

    public static bool Is(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    public static string? Target(string path) => Is(path) ? new DirectoryInfo(path).LinkTarget : null;

    public static void Create(string link, string target)
    {
        target = Path.GetFullPath(target);
        if (!Directory.Exists(target)) throw new DirectoryNotFoundException($"{target} doesn't exist.");
        if (target.StartsWith(@"\\")) throw new IOException("Mods on a network drive can't be linked. Keep the library on a drive in this PC.");
        if (Path.Exists(link) || Is(link)) throw new IOException($"Community already has something called {Path.GetFileName(link)}.");

        Directory.CreateDirectory(link);
        try
        {
            Write(link, target);
        }
        catch
        {
            Directory.Delete(link, recursive: false);
            throw;
        }
    }

    /// <summary>Removes the link itself. Refuses anything that is a real folder.</summary>
    public static void Remove(string link)
    {
        if (!Is(link)) throw new IOException($"{link} is a real folder, not a link, so it was left alone.");
        Directory.Delete(link, recursive: false);
    }

    private static void Write(string link, string target)
    {
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var print = Encoding.Unicode.GetBytes(target);
        var pathBytes = substitute.Length + 2 + print.Length + 2;

        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(MountPointTag);
        w.Write((ushort)(8 + pathBytes));
        w.Write((ushort)0);
        w.Write((ushort)0);
        w.Write((ushort)substitute.Length);
        w.Write((ushort)(substitute.Length + 2));
        w.Write((ushort)print.Length);
        w.Write(substitute);
        w.Write((ushort)0);
        w.Write(print);
        w.Write((ushort)0);
        var buffer = stream.ToArray();

        using var handle = CreateFile(link, GenericWrite, 0, 0, OpenExisting, BackupSemantics | OpenReparsePoint, 0);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (!DeviceIoControl(handle, SetReparsePoint, buffer, buffer.Length, 0, 0, out _, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, nint output, int outputSize, out int returned, nint overlapped);
}
