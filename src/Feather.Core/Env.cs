using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Feather.Core;

/// <summary>
/// Every folder the engine may touch hangs off this object. The tests pass their own,
/// so nothing in the engine reaches the real profile by accident.
/// </summary>
public sealed partial record Env(string Roaming, string Local, string LocalLow, string Home, string Data, bool IsTest)
{
    /// <summary>Where the PC keeps downloads, unless another folder is chosen in Feather.</summary>
    public string Downloads { get; init; } = Path.Combine(Home, "Downloads");
    public string Pictures { get; init; } = Path.Combine(Home, "Pictures");
    public string Videos { get; init; } = Path.Combine(Home, "Videos");

    public static Env Real(string? data = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new Env(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            local,
            Path.Combine(home, "AppData", "LocalLow"),
            home,
            data ?? Path.Combine(local, "Feather"),
            false)
        {
            Downloads = DownloadsFolder() ?? Path.Combine(home, "Downloads"),
            Pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        };
    }

    /// <summary>People move their Downloads folder to other drives, so ask Windows.</summary>
    private static string? DownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(id, 0, 0, out var text) != 0) return null;
        var path = Marshal.PtrToStringUni(text);
        Marshal.FreeCoTaskMem(text);
        return path;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);

    /// <summary>A self-contained profile under one folder, for the tests.</summary>
    public static Env Under(string root) => new(
        Path.Combine(root, "AppData", "Roaming"),
        Path.Combine(root, "AppData", "Local"),
        Path.Combine(root, "AppData", "LocalLow"),
        root,
        Path.Combine(root, "Feather"),
        true);
}

public enum Edition { Steam, Store, Custom }

/// <param name="ConfigPath">The sim's own settings file, or null when only its Community folder is known.</param>
public sealed record SimInstall(Edition Edition, string? ConfigPath, string PackagesPath)
{
    public string? DataDir => Path.GetDirectoryName(ConfigPath);
    public string Community => Path.Combine(PackagesPath, "Community");
    /// <summary>Only FS2024 reads this one. The older folder is shared with FS2020.</summary>
    public string Community2024 => Path.Combine(PackagesPath, "Community2024");
}

public static class Sim
{
    public const string StorePackage = "Microsoft.Limitless_8wekyb3d8bbwe";
    private const string OlderStorePackage = "Microsoft.FlightSimulator_8wekyb3d8bbwe";
    private const string SteamApp = "2537590";

    public static SimInstall Read(Edition edition, string configPath)
    {
        var packages = UserCfg.Load(configPath).Get("InstalledPackagesPath");
        if (string.IsNullOrWhiteSpace(packages))
            throw new InvalidDataException("This UserCfg.opt doesn't say where packages are installed. Start the sim once, then try again.");
        return new SimInstall(edition, configPath, Path.TrimEndingDirectorySeparator(packages));
    }

    /// <summary>Finds FS2024 installs, most recently used first.</summary>
    /// <param name="customConfig">A settings file the person pointed out. It comes first.</param>
    /// <param name="packages">Where the Community folder is that the person chose. Mods go there, whatever the settings say.</param>
    public static List<SimInstall> Find(Env env, string? customConfig = null, string? packages = null)
    {
        var found = FindByItself(env, customConfig);
        if (packages is null || !Directory.Exists(packages)) return found;
        // The sim keeps its settings beside the packages unless they were moved to another drive.
        var near = Path.Combine(Path.GetDirectoryName(packages) ?? packages, "UserCfg.opt");
        var chosen = found.FirstOrDefault(f => Paths.Same(f.PackagesPath, packages))
            ?? (File.Exists(near) ? new SimInstall(Edition.Custom, near, packages) : null)
            ?? (found.FirstOrDefault() is { } first ? first with { PackagesPath = packages } : new SimInstall(Edition.Custom, null, packages));
        return [chosen, .. found.Where(f => f.ConfigPath != chosen.ConfigPath)];
    }

    /// <summary>The Packages folder that holds the Community folder someone picked. They may also pick a folder just around it, or a mod in it.</summary>
    public static string PackagesAround(Env env, string picked)
    {
        picked = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
        var packages = new[] { picked, Path.Combine(picked, "Packages"), Path.Combine(picked, "LocalCache", "Packages") }.FirstOrDefault(p => Directory.Exists(Path.Combine(p, "Community")));
        for (var at = picked; at is not null && packages is null; at = Path.GetDirectoryName(at))
            if (Path.GetFileName(at).ToLowerInvariant() is "community" or "community2024") packages = Path.GetDirectoryName(at);
        if (packages is null) throw new InvalidDataException("There's no Community folder in there. Pick the folder named Community, inside the sim's Packages folder.");
        // Both sims have a folder with this name, and a mod in the wrong one just doesn't show up.
        var older = new[] { Path.Combine(env.Roaming, "Microsoft Flight Simulator", "UserCfg.opt"), Path.Combine(env.Local, "Packages", OlderStorePackage, "LocalCache", "UserCfg.opt") };
        if (older.Any(config => PackagesIn(config) is { } theirs && Paths.Same(theirs, packages)) && !FindByItself(env, null).Any(f => Paths.Same(f.PackagesPath, packages)))
            throw new InvalidDataException("That's the Community folder of FS2020. Pick the one FS2024 uses.");
        return packages;
    }

    private static string? PackagesIn(string config)
    {
        try { return File.Exists(config) ? Read(Edition.Custom, config).PackagesPath : null; }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    private static List<SimInstall> FindByItself(Env env, string? customConfig)
    {
        var places = new List<(Edition Edition, string Path)>
        {
            (Edition.Steam, Path.Combine(env.Roaming, "Microsoft Flight Simulator 2024", "UserCfg.opt")),
            (Edition.Store, Path.Combine(env.Local, "Packages", StorePackage, "LocalCache", "UserCfg.opt")),
        };
        if (customConfig is not null && !places.Any(p => Paths.Same(p.Path, customConfig)))
            places.Insert(0, (Edition.Custom, customConfig));

        var found = new List<(SimInstall Install, DateTime Used)>();
        foreach (var (edition, path) in places.Where(p => File.Exists(p.Path)))
        {
            try
            {
                found.Add((Read(edition, path), edition == Edition.Custom ? DateTime.MaxValue : File.GetLastWriteTimeUtc(path)));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // A config the sim hasn't finished writing. Treat it as not installed yet.
            }
        }
        return [.. found.OrderByDescending(f => f.Used).Select(f => f.Install)];
    }

    /// <summary>
    /// A library next to the packages makes moving a mod instant. AppData is avoided
    /// because uninstalling the Store version of the sim wipes its folder there.
    /// </summary>
    public static string DefaultLibrary(Env env, SimInstall? install)
    {
        var appData = Path.GetDirectoryName(env.Roaming)!;
        var parent = install is null ? null : Path.GetDirectoryName(install.PackagesPath);
        return parent is null || Paths.Inside(appData, install!.PackagesPath)
            ? Path.Combine(env.Home, "Feather Library")
            : Path.Combine(parent, "Feather Library");
    }

    public static bool IsRunning()
    {
        var processes = Process.GetProcessesByName("FlightSimulator2024");
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    public static void Launch(SimInstall install, bool quick)
    {
        using var _ = Process.Start(HowToStart(install, quick, SteamFolder() is { } steam ? Path.Combine(steam, "steam.exe") : null, StoreAppId));
    }

    /// <summary>
    /// The command that starts the sim. The quick one adds the sim's own switch that skips the logos and intro.
    /// Steam only passes that on without asking when its own program is given it.
    /// </summary>
    internal static ProcessStartInfo HowToStart(SimInstall install, bool quick, string? steam, Func<string> storeApp)
    {
        const string Quick = "-FastLaunch";
        if (install.Edition == Edition.Store || Paths.Has(install.ConfigPath ?? install.PackagesPath, StorePackage) || install.ConfigPath is null && steam is null)
            return quick ? new ProcessStartInfo($@"shell:AppsFolder\{storeApp()}") { Arguments = Quick, UseShellExecute = true } : new ProcessStartInfo("explorer.exe", $@"shell:AppsFolder\{storeApp()}");
        return quick && File.Exists(steam) ? new ProcessStartInfo(steam) { ArgumentList = { "-applaunch", SteamApp, Quick } } : new ProcessStartInfo($"steam://rungameid/{SteamApp}") { UseShellExecute = true };
    }

    private static string? SteamFolder() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string path && Directory.Exists(path) ? Path.GetFullPath(path) : null;

    /// <summary>Your own pictures of the sim, newest first: from Steam, the Game Bar, and the sim's own photo mode.</summary>
    public static List<string> Screenshots(Env env, SimInstall? install, int most)
    {
        var places = new List<(string Folder, bool OnlySim)>();
        if (!env.IsTest && SteamFolder() is { } steam && Directory.Exists(Path.Combine(steam, "userdata")))
            places.AddRange(Directory.EnumerateDirectories(Path.Combine(steam, "userdata")).Select(user => (Path.Combine(user, "760", "remote", SteamApp, "screenshots"), false)));
        // These folders are for every game, so only pictures named after the sim count.
        places.Add((Path.Combine(env.Videos, "Captures"), true));
        places.Add((env.Pictures, true));
        places.Add((Path.Combine(env.Pictures, "Screenshots"), true));
        if (install?.DataDir is { } data)
            foreach (var root in new[] { data, Path.Combine(Path.GetDirectoryName(data)!, "LocalState") })
                places.AddRange(new[] { "Screenshots", "Screenshot", "Photos", "PhotoMode" }.Select(name => (Path.Combine(root, name), false)));
        return [.. places.Where(p => Directory.Exists(p.Folder))
            .SelectMany(p => new DirectoryInfo(p.Folder).EnumerateFiles("*", new EnumerationOptions { IgnoreInaccessible = true })
                .Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" && (!p.OnlySim || f.Name.Contains("Flight Simulator", StringComparison.OrdinalIgnoreCase))))
            .DistinctBy(f => f.FullName).OrderByDescending(f => f.LastWriteTimeUtc).Take(most).Select(f => f.FullName)];
    }

    private static string StoreAppId()
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (var item in shell.NameSpace("shell:AppsFolder").Items())
            {
                string path = item.Path;
                if (path.StartsWith(StorePackage + "!", StringComparison.OrdinalIgnoreCase)) return path;
            }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // Fall back to the usual id.
        }
        return StorePackage + "!App";
    }
}

public static class Paths
{
    public static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when child is strictly below parent.</summary>
    public static bool Inside(string parent, string child)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(child).StartsWith(root, StringComparison.OrdinalIgnoreCase) && Path.GetFullPath(child).Length > root.Length;
    }

    public static bool Has(string path, string folder) =>
        path.Split(Path.DirectorySeparatorChar).Contains(folder, StringComparer.OrdinalIgnoreCase);

    public static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    /// <summary>Guards against names that would escape the folder they are placed in.</summary>
    public static bool SafeName(string name) =>
        name.Length is > 0 and < 200 && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith('.') && !name.EndsWith(' ');
}
