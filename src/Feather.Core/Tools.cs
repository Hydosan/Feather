using System.Diagnostics;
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

public enum ToolGroup { Flying, Performance, Aircraft, Hardware, Own }

public sealed record Tool(
    string Id, string Name, string Repo, ToolGroup Group, string What, string Licence, ToolKind Kind,
    string Asset, string InstalledName, Func<Hardware, string?> Suggest, string? Program = null, string? Icon = null)
{
    public string Page => $"https://github.com/{Repo}";
}

/// <summary>A tool found on this PC. Program is null when it has nothing to open by itself.</summary>
public sealed record InstalledTool(string Version, string? Program, string? Uninstall);

/// <summary>Installs, opens and removes companion tools. Everything comes from the tools' own GitHub releases.</summary>
public sealed class Tools(Env env, GitHub github)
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

    /// <summary>The Feather folder's own place for tools, set once the library is known.</summary>
    public string? Folder { get; set; }

    private string FolderFor(Tool tool) => Path.Combine(Folder ?? Path.Combine(env.Data, "tools"), tool.Id);

    public string? PortableProgram(Tool tool)
    {
        if (tool.Kind != ToolKind.Portable) return null;
        // Earlier versions kept tools with Feather's own files.
        return new[] { FolderFor(tool), Path.Combine(env.Data, "tools", tool.Id) }.Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, tool.Program!, Files.Walk)).FirstOrDefault();
    }

    /// <summary>The catalog tools that are on this PC, by id.</summary>
    public Dictionary<string, InstalledTool> Installed()
    {
        var found = new Dictionary<string, InstalledTool>();
        foreach (var tool in Catalog)
        {
            if (PortableProgram(tool) is { } portable) found[tool.Id] = new(FileVersion(portable), portable, null);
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
                string Value(string key) => program.GetValue(key) as string ?? "";
                foreach (var tool in Catalog.Where(t => t.InstalledName.Length > 0 && name.StartsWith(t.InstalledName, StringComparison.OrdinalIgnoreCase) && !found.ContainsKey(t.Id)))
                    found[tool.Id] = new(Value("DisplayVersion"), Locate(tool, Value("InstallLocation"), Value("DisplayIcon")), Value("UninstallString") is { Length: > 0 } remove ? remove : null);
            }
        }
        return found;
    }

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
        var release = await Latest(tool, cancel);
        var folder = Path.Combine(env.Data, "downloads", tool.Id);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Path.GetFileName(release.File));
        await GitHub.Download(release, file, progress, cancel);

        if (tool.Kind == ToolKind.Setup)
        {
            Open(file);
            return;
        }

        var target = tool.Kind == ToolKind.Portable ? FolderFor(tool) : Path.Combine(folder, "unpacked");
        if (Directory.Exists(target)) Files.DeleteTree(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        // ExtractToDirectory refuses entries that would land outside the folder.
        await System.IO.Compression.ZipFile.ExtractToDirectoryAsync(file, target, cancel);
        File.Delete(file);
        var program = tool.Kind == ToolKind.Portable
            ? PortableProgram(tool)
            : Directory.EnumerateFiles(target, "*", Files.Walk).FirstOrDefault(f => Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".msi");
        if (program is null) throw new InvalidDataException($"The {tool.Name} download doesn't contain the program it should.");
        if (tool.Kind == ToolKind.ZippedSetup) Open(program);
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
            var bytes = await GitHub.Http.GetByteArrayAsync(tool.Icon is null ? $"https://github.com/{tool.Repo.Split('/')[0]}.png?size=160" : $"https://raw.githubusercontent.com/{tool.Repo}/HEAD/{tool.Icon}", cancel);
            if (bytes.Length > 1 << 20) return null;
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
