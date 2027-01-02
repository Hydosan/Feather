using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Feather.Core;

namespace Feather.Controls;

/// <summary>
/// Holds another program's window inside this one. The program keeps running as itself, with its own sign-in and
/// licences. It only loses its frame while it's here, and gets it back when it leaves.
/// </summary>
public sealed partial class AppDock : HwndHost
{
    private nint _frame, _guest, _style;
    private Rect _was;

    private const int StyleIndex = -16;
    private const nint Child = 0x40000000, Framed = 0x00CF0000;
    private static readonly nint Popup = unchecked((nint)0x80000000L);
    private const uint FrameChanged = 0x0020, NoOrder = 0x0004, NoActivate = 0x0010, Show = 0x0040, DontWait = 0x4000;

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        // Older programs scale themselves differently, and Windows only lets them in where that's allowed.
        var was = SetThreadDpiHostingBehavior(1);
        // Visible, clipping its children, and nothing else.
        _frame = CreateWindow(0, "static", "", 0x40000000 | 0x10000000 | 0x02000000, 0, 0, 1, 1, parent.Handle, 0, 0, 0);
        SetThreadDpiHostingBehavior(was);
        return new HandleRef(this, _frame);
    }

    protected override void DestroyWindowCore(HandleRef window)
    {
        Release();
        DestroyWindow(window.Handle);
    }

    protected override void OnWindowPositionChanged(Rect bounds)
    {
        base.OnWindowPositionChanged(bounds);
        Fit();
    }

    /// <summary>The program's window is still in here. It can also close or leave by itself.</summary>
    internal nint Guest => _guest;
    public bool HasGuest => _guest != 0 && IsWindow(_guest) && GetAncestor(_guest, 1) == _frame;

    /// <summary>Brings a window in. False when Windows doesn't allow it, which is the case for programs that run as administrator.</summary>
    public bool Take(nint window)
    {
        if (_frame == 0) return false;
        Release();
        GetWindowRect(window, out var at);
        _was = new Rect(at.Left, at.Top, Math.Max(1, at.Right - at.Left), Math.Max(1, at.Bottom - at.Top));
        _style = GetWindowLongPtr(window, StyleIndex);
        if (IsZoomed(window) || IsIconic(window)) ShowWindow(window, 9);
        SetWindowLongPtr(window, StyleIndex, (_style & ~Popup & ~Framed) | Child);
        SetParent(window, _frame);
        if (GetAncestor(window, 1) != _frame)
        {
            SetWindowLongPtr(window, StyleIndex, _style);
            return false;
        }
        _guest = window;
        Fit();
        return true;
    }

    /// <summary>Lets the window out again, with the frame, size and place it had.</summary>
    public void Release()
    {
        var guest = _guest;
        _guest = 0;
        if (guest == 0 || !IsWindow(guest) || GetAncestor(guest, 1) != _frame) return;
        SetParent(guest, 0);
        SetWindowLongPtr(guest, StyleIndex, _style);
        SetWindowPos(guest, 0, (int)_was.X, (int)_was.Y, (int)_was.Width, (int)_was.Height, FrameChanged | NoOrder | Show | DontWait);
    }

    /// <summary>Asks the program to close, as its own close button would.</summary>
    public void CloseGuest()
    {
        if (HasGuest) PostMessage(_guest, 0x0010, 0, 0);
    }

    private void Fit()
    {
        if (!HasGuest) return;
        GetClientRect(_frame, out var space);
        SetWindowPos(_guest, 0, 0, 0, space.Right, space.Bottom, FrameChanged | NoOrder | NoActivate | Show | DontWait);
    }

    /// <summary>
    /// The main window of a program. Launchers often hand over to another program next to them, so anything
    /// running from the same folder counts too.
    /// </summary>
    public static nint WindowOf(string program)
    {
        var folder = Path.GetDirectoryName(program)!;
        nint exact = 0, near = 0;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || GetWindow(window, 4) != 0) return true;
            GetWindowRect(window, out var at);
            if (at.Right - at.Left < 160 || at.Bottom - at.Top < 90) return true;
            GetWindowThreadProcessId(window, out var id);
            if (id == Environment.ProcessId || ProgramOf(id) is not { } file) return true;
            if (Paths.Same(file, program)) exact = window;
            else if (near == 0 && Paths.Inside(folder, file)) near = window;
            return exact == 0;
        }, 0);
        return exact != 0 ? exact : near;
    }

    /// <summary>Also works for programs that run as administrator.</summary>
    private static string? ProgramOf(uint id)
    {
        var process = OpenProcess(0x1000, false, id);
        if (process == 0) return null;
        try
        {
            Span<char> name = stackalloc char[1024];
            var length = name.Length;
            return QueryFullProcessImageName(process, 0, ref MemoryMarshal.GetReference(name), ref length) ? new string(name[..length]) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left, Top, Right, Bottom; }
    private delegate bool EachWindow(nint window, nint data);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindow(uint extended, string type, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint window);
    [LibraryImport("user32.dll")] private static partial int SetThreadDpiHostingBehavior(int how);
    [LibraryImport("user32.dll")] private static partial nint SetParent(nint window, nint parent);
    [LibraryImport("user32.dll")] private static partial nint GetAncestor(nint window, uint which);
    [LibraryImport("user32.dll")] private static partial nint GetWindow(nint window, uint which);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetWindowLongPtr(nint window, int index);
    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static partial nint SetWindowLongPtr(nint window, int index, nint value);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Box box);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetClientRect(nint window, out Box box);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindow(nint window);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsZoomed(nint window);
    [LibraryImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint window, int how);
    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool PostMessage(nint window, uint message, nint a, nint b);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EachWindow each, nint data);
    [LibraryImport("kernel32.dll")] private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint id);
    [LibraryImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint handle);
    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint process, uint flags, ref char name, ref int size);
}
