using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Feather.Core;

/// <summary>A company whose add-ons come with an app of their own, which handles the licence, installs and updates.</summary>
/// <param name="App">Words its Start menu entry or entry in Windows' list of apps begins with.</param>
/// <param name="Programs">File names to look for, the app itself before its helpers.</param>
/// <param name="Mods">Fits the folder names of this studio's mods.</param>
public sealed record Studio(string Id, string Name, string AppName, string What, string Page, string App, string[] Programs, string Mods, bool IsMain = false, string Note = "");

/// <summary>Finds the studios' own apps on this PC. They hold people's licences, so Feather opens them and never replaces them.</summary>
public sealed class Studios(Env env)
{
    public static readonly Studio[] Catalog =
    [
        new("inibuilds", "iniBuilds", "iniManager", "Airliners and airports", "https://inibuilds.com/", @"^(ini\s?manager|inibuilds)", ["iniManager.exe", "iniManager*.exe"], "^inibuilds", true),
        new("fenix", "Fenix Simulations", "Fenix app", "The A319, A320 and A321", "https://fenixsim.com/", "^fenix", ["Fenix.exe", "FenixApp.exe", "FenixBootstrapper.exe", "Fenix*.exe"], "^(fnx|fenix)", true,
            "Its aircraft only work while this app runs, so let it open with the sim."),
        new("pmdg", "PMDG", "Operations Center", "The 737, 777 and DC-6", "https://pmdg.com/operations-center/", @"^pmdg( operations| ops|$)", ["PMDG Operations Center.exe", "OperationsCenter.exe", "*Operations*Center*.exe"], "^pmdg", true),
        new("flybywire", "FlyByWire", "FlyByWire Installer", "The free A32NX and A380X", "https://flybywiresim.com/", "^flybywire", ["FlyByWire Installer.exe"], "^flybywire", true,
            "These are open source, so Feather installs and updates them by itself."),
        new("fsdt", "FSDreamTeam", "FSDT installer", "GSX Pro ground services", "https://www.fsdreamteam.com/", "^(fsdt|fsdreamteam|gsx)", ["*Installer*.exe", "couatl*.exe"], "^(fsdreamteam|virtuali)"),
        new("orbx", "Orbx", "Orbx Central", "Scenery and airports", "https://orbxdirect.com/central", "^orbx", ["Orbx Central.exe", "orbx*.exe"], "^orbx"),
        new("aerosoft", "Aerosoft", "Aerosoft One", "Aircraft and airports", "https://www.aerosoft.com/", "^aerosoft one", ["Aerosoft One.exe", "AerosoftOne.exe"], "^aerosoft"),
        new("navigraph", "Navigraph", "Navigraph Hub", "Charts and navigation data", "https://navigraph.com/downloads", "^navigraph", ["Navigraph Hub.exe", "Navigraph*.exe"], "^navigraph"),
    ];

    private IEnumerable<string> StartMenus => env.IsTest ? [Path.Combine(env.Roaming, "Microsoft", "Windows", "Start Menu", "Programs")]
        : [Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs)];

    /// <summary>The program of each studio's app, by studio id.</summary>
    public Dictionary<string, string> Find()
    {
        var found = new Dictionary<string, string>();
        // The Start menu is what people click themselves, so that's the surest place to look.
        foreach (var link in StartMenus.Where(Directory.Exists).SelectMany(menu => Directory.EnumerateFiles(menu, "*.lnk", Files.Walk)))
        {
            var name = Path.GetFileNameWithoutExtension(link);
            if (Helper().IsMatch(name)) continue;
            foreach (var studio in Catalog.Where(s => !found.ContainsKey(s.Id) && Regex.IsMatch(name, s.App, RegexOptions.IgnoreCase)))
                if (Target(link) is { } target && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) found[studio.Id] = target;
        }
        if (env.IsTest) return found;
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var programs = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var id in programs?.GetSubKeyNames() ?? [])
            {
                using var program = programs!.OpenSubKey(id);
                if (program?.GetValue("DisplayName") is not string name) continue;
                string Value(string key) => (program.GetValue(key) as string ?? "").Split(',')[0].Trim('"', ' ');
                foreach (var studio in Catalog.Where(s => !found.ContainsKey(s.Id) && Regex.IsMatch(name, s.App, RegexOptions.IgnoreCase)))
                    if ((In(studio, Value("InstallLocation")) ?? In(studio, Path.GetDirectoryName(Value("DisplayIcon")))) is { } file) found[studio.Id] = file;
            }
        }
        return found;
    }

    /// <summary>The studio's program in a folder, or null.</summary>
    internal static string? In(Studio studio, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) is null) return null;
        var look = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        return studio.Programs.SelectMany(name => Directory.EnumerateFiles(folder, name, look)).FirstOrDefault(f => !Helper().IsMatch(Path.GetFileNameWithoutExtension(f)));
    }

    private static Regex Helper() => new(@"unins|uninstall|remove|crash|report|manual|readme|website|support", RegexOptions.IgnoreCase);

    /// <summary>What a shortcut points to.</summary>
    internal static string? Target(string link)
    {
        var shell = (IShellLink)new ShellLink();
        try
        {
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shell).Load(link, 0);
            var path = new StringBuilder(1024);
            shell.GetPath(path, path.Capacity, 0, 0);
            return path.Length > 0 ? path.ToString() : null;
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }
    }

    /// <summary>Makes a shortcut that starts a program with arguments.</summary>
    public static void MakeShortcut(string link, string program, string arguments, string description, string icon)
    {
        var shell = (IShellLink)new ShellLink();
        try
        {
            shell.SetPath(program);
            shell.SetArguments(arguments);
            shell.SetDescription(description);
            shell.SetWorkingDirectory(Path.GetDirectoryName(program)!);
            shell.SetIconLocation(icon, 0);
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shell).Save(link, true);
        }
        finally
        {
            Marshal.ReleaseComObject(shell);
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLink
    {
        void GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, nint data, uint flags);
        void GetIDList(out nint list);
        void SetIDList(nint list);
        void GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(nint window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }
}
