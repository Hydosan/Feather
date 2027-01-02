using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Feather.Core;

public enum ToolKind
{
    /// <summary>A setup program that is downloaded and opened.</summary>
    Setup,
    /// <summary>A zip that holds a setup program.</summary>
    ZippedSetup,
    /// <summary>A zip that runs from its own folder.</summary>
    Portable,
    /// <summary>A program the person added themselves.</summary>
    Own,
}

public enum ToolGroup { Flying, Performance, Aircraft, Hardware, Linked, Own }

public sealed record Tool(
    string Id, string Name, string Repo, ToolGroup Group, string What, string Licence, ToolKind Kind,
    string Asset, string InstalledName, Func<Hardware, string?> Suggest, string? Program = null, string? Icon = null)
{
    public string Page => $"https://github.com/{Repo}";
}

/// <summary>A tool found on this PC. Program is null when it has nothing to open by itself.</summary>
public sealed record InstalledTool(string Version, string? Program, string? Uninstall);

/// <summary>Installs, opens and removes companion tools. Everything comes from the tools' own GitHub releases.</summary>
public sealed partial class Tools(Env env, GitHub github)
{
    public static readonly Tool[] Catalog =
    [
        new("little-navmap", "Little Navmap", "albar965/littlenavmap", ToolGroup.Flying, "Flight planner and moving map that follows your aircraft.", "GPL-3.0",
            ToolKind.Setup, @"win64-.*-Install\.exe$", "Little Navmap", _ => "Useful on every flight.", "littlenavmap.exe", Icon: "resources/icons/littlenavmap1024.png"),
        new("openkneeboard", "OpenKneeboard", "OpenKneeboard/OpenKneeboard", ToolGroup.Flying, "Shows charts and notes inside the cockpit, in VR or on a screen.", "OpenKneeboard Public License",
            ToolKind.Setup, @"^OpenKneeboard-v[\d.]+\.msi$", "OpenKneeboard", _ => null, "OpenKneeboardApp.exe"),
        new("dlss-swapper", "DLSS Swapper", "beeradmoore/dlss-swapper", ToolGroup.Performance, "Updates the DLSS version a game uses, and puts the old one back.", "GPL-3.0",
            ToolKind.Setup, @"-installer\.exe$", "DLSS Swapper", hw => hw.Rtx ? $"Your {hw.Gpu} supports DLSS." : null, "DLSS Swapper.exe", Icon: "src/Assets/icon_256.png"),
        new("capframex", "CapFrameX", "CXWorld/CapFrameX", ToolGroup.Performance, "Records frame times, so you can see whether a change really helped.", "MIT",
            ToolKind.ZippedSetup, @"_installer\.zip$", "CapFrameX", _ => null, "CapFrameX.exe"),
        new("nvidia-inspector", "NVIDIA Profile Inspector", "Orbmu2k/nvidiaProfileInspector", ToolGroup.Performance, "Edits hidden driver settings for a single game.", "MIT",
            ToolKind.Portable, @"^nvidiaProfileInspector\.zip$", "", _ => null, "nvidiaProfileInspector.exe"),
        new("flybywire", "FlyByWire Installer", "flybywiresim/installer", ToolGroup.Aircraft, "Installs and updates the free FlyByWire airliners.", "GPL-3.0",
            ToolKind.Setup, @"^FlyByWire-Installer-.*-x64\.exe$", "FlyByWire Installer", _ => null, "FlyByWire Installer.exe"),
        new("any2gsx", "Any2GSX", "Fragtality/Any2GSX", ToolGroup.Aircraft, "Automates GSX Pro ground services. Needs GSX Pro, which is paid.", "MIT",
            ToolKind.Setup, @"^Any2GSX-Installer-latest\.exe$", "Any2GSX", _ => null, "Any2GSX.exe", Icon: "img/icon.png"),
        new("mobiflight", "MobiFlight Connector", "MobiFlight/MobiFlight-Connector", ToolGroup.Hardware, "Connects home-built cockpit hardware to the sim.", "MIT",
            ToolKind.Setup, @"^MobiFlight-Setup\.exe$", "MobiFlight", _ => null, "MFConnector.exe"),
        new("pilotsdeck", "PilotsDeck", "Fragtality/PilotsDeck", ToolGroup.Hardware, "Controls the sim from an Elgato Stream Deck.", "MIT",
            ToolKind.Setup, @"^PilotsDeck-Installer-latest\.exe$", "PilotsDeck", _ => null),
    ];

    /// <summary>The tools someone added with a link, by id. The app keeps the list.</summary>
    public IReadOnlyDictionary<string, LinkedTool> Linked { get; set; } = new Dictionary<string, LinkedTool>();

    public static string IdFor(string repo) => "github-" + repo.Replace('/', '-').ToLowerInvariant();

    public static Tool ToolFor(string id, LinkedTool linked) => new(id, linked.Name, linked.Repo, ToolGroup.Linked, linked.What, "", linked.Kind, linked.Asset, linked.InstalledName, _ => null, linked.Program);

    /// <summary>The Feather folder's own place for tools, set once the library is known.</summary>
    public string? Folder { get; set; }

    private string FolderFor(Tool tool) => Path.Combine(Folder ?? Path.Combine(env.Data, "tools"), tool.Id);

    public string? PortableProgram(Tool tool)
    {
        if (tool.Kind != ToolKind.Portable || tool.Program is null) return null;
        // Earlier versions kept tools with Feather's own files.
        return new[] { FolderFor(tool), Path.Combine(env.Data, "tools", tool.Id) }.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, tool.Program!, Files.Walk)).FirstOrDefault();
    }

    /// <summary>The tools that are on this PC, by id.</summary>
    public Dictionary<string, InstalledTool> Installed()
    {
        var found = new Dictionary<string, InstalledTool>();
        var all = Catalog.Concat(Linked.Select(l => ToolFor(l.Key, l.Value))).ToList();
        foreach (var tool in all)
        {
            // Small programs often don't say their version, so for a linked one the release counts.
            if (PortableProgram(tool) is { } portable) found[tool.Id] = new(Linked.GetValueOrDefault(tool.Id)?.Release ?? FileVersion(portable), portable, null);
        }
        foreach (var app in Apps())
        {
            foreach (var tool in all.Where(t => t.InstalledName.Length > 0 && app.Name.StartsWith(t.InstalledName, StringComparison.OrdinalIgnoreCase) && !found.ContainsKey(t.Id)))
                found[tool.Id] = new(app.Version, Locate(tool, app.Folder, app.Icon), app.Uninstall.Length > 0 ? app.Uninstall : null);
        }
        return found;
    }

    /// <summary>An entry in Windows' own list of installed apps.</summary>
    public sealed record App(string Name, string Version, string Folder, string Icon, string Uninstall);

    /// <summary>Windows' list of installed apps. A test uses its own.</summary>
    public Func<IReadOnlyList<App>> Apps { get; init; } = () => env.IsTest ? [] : InstalledApps();

    private static List<App> InstalledApps()
    {
        var apps = new List<App>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var programs = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var id in programs?.GetSubKeyNames() ?? [])
            {
                using var program = programs!.OpenSubKey(id);
                if (program?.GetValue("DisplayName") is not string name) continue;
                string Value(string key) => program.GetValue(key) as string ?? "";
                apps.Add(new(name, Value("DisplayVersion"), Value("InstallLocation"), Value("DisplayIcon"), Value("UninstallString")));
            }
        }
        return apps;
    }

    /// <summary>
    /// Finds out what Windows calls a linked tool, once its setup has run. Nobody says so beforehand, so this goes by
    /// what's new in the list of apps, or by its name. True when something was found.
    /// </summary>
    public bool Recognise()
    {
        var waiting = Linked.Values.Where(l => l.Kind is ToolKind.Setup or ToolKind.ZippedSetup && l.InstalledName.Length == 0).ToList();
        if (waiting.Count == 0) return false;
        var apps = Apps();
        var any = false;
        foreach (var tool in waiting)
        {
            var added = tool.Before is { } before ? apps.Where(a => !before.Contains(a.Name)).ToList() : [];
            var app = added.FirstOrDefault(a => Alike(a.Name, tool)) ?? (added.Count == 1 ? added[0] : null) ?? apps.FirstOrDefault(a => Alike(a.Name, tool));
            if (app is null) continue;
            (tool.InstalledName, tool.Before, any) = (VersionBehind().Replace(app.Name, "").Trim(), null, true);
            if (tool.InstalledName.Length == 0) tool.InstalledName = app.Name;
            tool.Program = MainProgram(app, tool);
        }
        return any;
    }

    private static string Letters(string text) => new([.. text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    private static bool Alike(string name, LinkedTool tool)
    {
        var app = Letters(VersionBehind().Replace(name, ""));
        return app.Length > 3 && new[] { Letters(tool.Name), Letters(tool.Repo.Split('/')[^1]) }.Any(own => own.Length > 3 && (app.StartsWith(own) || own.StartsWith(app)));
    }

    /// <summary>The program an installed app opens with, by file name. Null when that can't be told.</summary>
    private static string? MainProgram(App app, LinkedTool tool)
    {
        var icon = app.Icon.Split(',')[0].Trim('"', ' ');
        if (icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(icon) && !Helper().IsMatch(Path.GetFileName(icon))) return Path.GetFileName(icon);
        var folder = app.Folder.Trim('"', ' ');
        return Directory.Exists(folder) && ProgramIn(folder, tool.Name, tool.Repo.Split('/')[^1]) is { } program ? Path.GetFileName(program) : null;
    }

    /// <summary>The program someone would open in a folder: one named after the tool, or else the one nearest the top.</summary>
    public static string? ProgramIn(string folder, params string[] names)
    {
        var all = Directory.EnumerateFiles(folder, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
            .Where(f => !Helper().IsMatch(Path.GetFileName(f))).OrderBy(f => f.Count(c => c == Path.DirectorySeparatorChar)).ThenByDescending(f => new FileInfo(f).Length).ToList();
        var wanted = names.Select(Letters).Where(n => n.Length > 2).ToList();
        string Own(string file) => Letters(Path.GetFileNameWithoutExtension(file));
        return all.FirstOrDefault(f => wanted.Contains(Own(f))) ?? all.FirstOrDefault(f => wanted.Any(w => Own(f).StartsWith(w) || w.StartsWith(Own(f)))) ?? all.FirstOrDefault();
    }

    [GeneratedRegex(@"[\s_-]*(\(?(version|v|x64|x86|64-bit|user)?[\s.]*\d+(\.\d+)+\)?|\((x64|x86|64-bit|user)\)).*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionBehind();
    [GeneratedRegex(@"unins|uninstall|crash|update|helper|vcredist|vc_redist|dotnet|createdump|elevate|report", RegexOptions.IgnoreCase)]
    private static partial Regex Helper();

    private static string? Locate(Tool tool, string folder, string icon)
    {
        if (tool.Program is null) return null;
        icon = icon.Split(',')[0].Trim('"', ' ');
        folder = folder.Trim('"', ' ');
        foreach (var place in new[] { folder, icon.Length > 0 ? Path.GetDirectoryName(icon) : null })
        {
            if (!Directory.Exists(place)) continue;
            var found = Directory.EnumerateFiles(place, tool.Program, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).FirstOrDefault();
            if (found is not null) return found;
        }
        return Path.GetFileName(icon).Equals(tool.Program, StringComparison.OrdinalIgnoreCase) && File.Exists(icon) ? icon : null;
    }

    public static string FileVersion(string file)
    {
        var info = FileVersionInfo.GetVersionInfo(file);
        return info.FileMajorPart + info.FileMinorPart + info.FileBuildPart == 0 ? "" : $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
    }

    public async Task<Release> Latest(Tool tool, CancellationToken cancel = default) => ReadRelease(tool, await github.LatestJson(tool.Repo, cancel));

    public static Release ReadRelease(Tool tool, string json) =>
        GitHub.Find(tool.Repo, tool.Asset, json) ?? throw new InvalidDataException($"The newest {tool.Name} release has no Windows download.");

    /// <summary>Downloads a release, checks it against GitHub's checksum, then opens it.</summary>
    public async Task Install(Tool tool, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (Linked.TryGetValue(tool.Id, out var linked))
        {
            await Install(linked, await Latest(tool, cancel), progress, cancel);
            return;
        }
        if (tool.Kind == ToolKind.Portable && PortableProgram(tool) is { } open && Companions.IsRunning(open)) throw new IOException($"{tool.Name} is open. Close it, then try again.");
        var release = await Latest(tool, cancel);
        var folder = Path.Combine(env.Data, "downloads", tool.Id);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Path.GetFileName(release.File));
        await GitHub.Download(release, file, progress, cancel);

        if (tool.Kind == ToolKind.Setup)
        {
            FromTheWeb(file, release.Url);
            Opens(file);
            return;
        }

        var unpacked = Path.Combine(folder, "unpacked");
        if (Directory.Exists(unpacked)) Files.DeleteTree(unpacked);
        await Files.Unzip(file, unpacked, cancel);
        File.Delete(file);
        var program = Directory.EnumerateFiles(unpacked, "*", Files.Walk).FirstOrDefault(f => tool.Kind == ToolKind.Portable
            ? Path.GetFileName(f).Equals(tool.Program, StringComparison.OrdinalIgnoreCase)
            : Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".msi");
        if (program is null) throw new InvalidDataException($"The {tool.Name} download doesn't contain the program it should.");
        foreach (var each in Programs(unpacked)) FromTheWeb(each, release.Url);
        if (tool.Kind == ToolKind.ZippedSetup)
        {
            Opens(program);
            return;
        }
        // The new program goes where the old one is. What the tool keeps beside itself, such as its settings, stays.
        var (root, target) = (Inner(unpacked), FolderFor(tool));
        var place = Path.DirectorySeparatorChar + Path.GetRelativePath(root, program);
        if (PortableProgram(tool) is { } old && Paths.Inside(target, old) && old.EndsWith(place, StringComparison.OrdinalIgnoreCase)) target = old[..^place.Length];
        await Task.Run(() => Files.Overlay(root, target), cancel);
        Files.DeleteTree(unpacked);
    }

    /// <summary>Many zips have one folder with the version in its name around everything.</summary>
    private static string Inner(string folder)
    {
        while (Directory.GetFileSystemEntries(folder) is [var only] && Directory.Exists(only)) folder = only;
        return folder;
    }

    private static IEnumerable<string> Programs(string folder) => Directory.EnumerateFiles(folder, "*", Files.Walk).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".msi").ToList();

    /// <summary>Opens a setup program. A test only notes which.</summary>
    public Action<string> Opens { get; init; } = Open;

    /// <summary>
    /// The same for a tool someone added with a link. Nobody has looked at it before, so Windows is told where it's
    /// from and checks it when it opens. An update leaves the files the tool made itself where they are.
    /// </summary>
    public async Task Install(LinkedTool tool, Release release, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        var id = IdFor(tool.Repo);
        var target = FolderFor(ToolFor(id, tool));
        if (tool.Kind == ToolKind.Portable && PortableProgram(ToolFor(id, tool)) is { } open && Companions.IsRunning(open)) throw new IOException($"{tool.Name} is open. Close it, then try again.");
        var folder = Path.Combine(env.Data, "downloads", id);
        // What an earlier version left here.
        try { if (Directory.Exists(folder)) Files.DeleteTree(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Its setup may still be open. */ }
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Path.GetFileName(release.File));
        await GitHub.Download(release, file, progress, cancel, release.Size);

        var unpacked = Path.Combine(folder, "unpacked");
        // Not every setup program says so in its name.
        if (tool.Kind == ToolKind.Portable && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && IsSetup(file)) tool.Kind = ToolKind.Setup;
        if (tool.Kind is ToolKind.Setup or ToolKind.ZippedSetup)
        {
            var setup = file;
            if (tool.Kind == ToolKind.ZippedSetup)
            {
                await Files.Unzip(file, unpacked, cancel);
                File.Delete(file);
                var programs = Programs(unpacked).OrderByDescending(f => Links.SetupName().IsMatch(Path.GetFileName(f))).ThenByDescending(f => f.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)).ToList();
                setup = programs.FirstOrDefault() ?? throw new InvalidDataException($"The {tool.Name} download doesn't contain a setup program.");
            }
            if (tool.InstalledName.Length == 0) tool.Before = [.. Apps().Select(a => a.Name).Distinct()];
            FromTheWeb(setup, release.Url);
            Opens(setup);
            return;
        }

        Directory.CreateDirectory(target);
        if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await Files.Unzip(file, unpacked, cancel);
            File.Delete(file);
            await Task.Run(() => Files.Overlay(Inner(unpacked), target), cancel);
            Files.DeleteTree(unpacked);
            tool.Program = ProgramIn(target, tool.Name, tool.Repo.Split('/')[^1]) is { } found ? Path.GetFileName(found) : throw new InvalidDataException($"The {tool.Name} download doesn't contain a program.");
        }
        else
        {
            // Without the version in its name, the next one takes its place.
            var name = VersionBehind().Replace(Path.GetFileNameWithoutExtension(file), "") is { Length: > 0 } own ? own : tool.Repo.Split('/')[^1];
            tool.Program = name + ".exe";
            File.Move(file, Path.Combine(target, tool.Program), overwrite: true);
        }
        foreach (var program in Programs(target)) FromTheWeb(program, release.Url);
        tool.Release = release.Version;
    }

    /// <summary>Marks a file the way browsers do, so Windows checks it before it runs for the first time.</summary>
    private static void FromTheWeb(string file, string url)
    {
        try { File.WriteAllText(file + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nHostUrl={url}\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { /* Drives in other formats have no place for the mark. */ }
    }

    private static bool IsSetup(string file)
    {
        var info = FileVersionInfo.GetVersionInfo(file);
        return new[] { info.FileDescription, info.InternalName, info.OriginalFilename, info.Comments, info.ProductName }.Any(t => t is not null && Links.SetupName().IsMatch(t));
    }

    /// <summary>Removes a tool. Installed ones open their own uninstaller. Portable ones go to the Recycle Bin.</summary>
    public void Uninstall(Tool tool, InstalledTool installed)
    {
        if (tool.Kind == ToolKind.Portable)
        {
            foreach (var folder in new[] { FolderFor(tool), Path.Combine(env.Data, "tools", tool.Id) }.Where(Directory.Exists).Distinct())
                if (env.IsTest) Files.DeleteTree(folder); else Files.Recycle(folder);
            return;
        }
        if (installed.Uninstall is null) throw new InvalidOperationException($"{tool.Name} has no uninstaller listed. Remove it from Windows' own list of apps.");
        var (program, arguments) = SplitCommand(installed.Uninstall);
        using var _ = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = true });
    }

    /// <summary>Splits an uninstall command into its program and the rest.</summary>
    public static (string Program, string Arguments) SplitCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"') && command.IndexOf('"', 1) is > 0 and var end) return (command[1..end], command[(end + 1)..].Trim());
        var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        var (program, rest) = exe < 0 ? (command, "") : (command[..(exe + 4)], command[(exe + 4)..].Trim());
        // Windows Installer entries often open the "change" screen. /X goes straight to removing.
        if (Path.GetFileNameWithoutExtension(program).Equals("msiexec", StringComparison.OrdinalIgnoreCase)) rest = rest.Replace("/I{", "/X{", StringComparison.OrdinalIgnoreCase);
        return (program, rest);
    }

    /// <summary>The developer's own picture from GitHub, or null. Kept for next time.</summary>
    public async Task<string?> Picture(Tool tool, CancellationToken cancel = default)
    {
        var file = Path.Combine(env.Data, "pictures", "tools", tool.Id + ".img");
        if (File.Exists(file)) return file;
        try
        {
            using var answer = await GitHub.Http.GetAsync(tool.Icon is null ? $"https://github.com/{tool.Repo.Split('/')[0]}.png?size=160" : $"https://raw.githubusercontent.com/{tool.Repo}/HEAD/{tool.Icon}", HttpCompletionOption.ResponseHeadersRead, cancel);
            if (!answer.IsSuccessStatusCode || await GitHub.ReadUpTo(answer.Content, 1 << 20, cancel: cancel) is not { } bytes) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllBytesAsync(file, bytes, cancel);
            return file;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return null; // The feather stands in.
        }
    }

    public static void Open(string target)
    {
        using var _ = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }
}

/// <summary>Opens chosen programs when the sim starts and closes them when it ends.</summary>
public static class Companions
{
    /// <summary>Running copies of exactly this program. Ones Windows won't let Feather look at are left out.</summary>
    private static List<Process> Running(string program)
    {
        var found = new List<Process>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program)))
        {
            try
            {
                if (process.MainModule?.FileName is { } file && Paths.Same(file, program))
                {
                    found.Add(process);
                    continue;
                }
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { /* Runs as administrator, or just ended. */ }
            process.Dispose();
        }
        return found;
    }

    public static bool IsRunning(string program)
    {
        var running = Running(program);
        running.ForEach(p => p.Dispose());
        return running.Count > 0;
    }

    public static void Start(string program)
    {
        if (IsRunning(program)) return;
        using var _ = Process.Start(new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(program) });
    }

    /// <summary>Ends a program without asking it. Only for when the person chose that.</summary>
    public static void End(string program)
    {
        foreach (var process in Running(program))
        {
            using (process) process.Kill();
        }
    }

    /// <summary>Asks a program to close, as if its close button was pressed, so it can save first. True once it's gone.</summary>
    public static async Task<bool> Close(string program, TimeSpan patience)
    {
        var running = Running(program);
        try
        {
            using var limit = new CancellationTokenSource(patience);
            await Task.WhenAll(running.Select(async process =>
            {
                // One that's still starting has no window to ask yet. Each is asked only once.
                while (!process.HasExited && !process.CloseMainWindow())
                {
                    await Task.Delay(500, limit.Token);
                    process.Refresh();
                }
                await process.WaitForExitAsync(limit.Token);
            }));
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            running.ForEach(p => p.Dispose());
        }
    }
}
