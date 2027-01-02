// Puts Feather on a PC, updates it and takes it off again. Written for the compiler that comes with Windows
// (C# 5), so building the setup program needs nothing extra and it runs before .NET 10 is there.
//
//   Feather-Setup.exe                  asks, then installs
//   /quiet                             installs without a window
//   "/to:folder"                       where to. Without it: where it was before, or the person's own programs folder
//   /desktop /nostartmenu /startup     with /quiet: a desktop shortcut, no Start menu entry, start with Windows
//   /update /wait:1234 "/to:folder"    what Feather itself runs: waits for it to close, replaces it, opens it again
//   /uninstall                         takes Feather off. Mods, presets and settings stay
//   /test:folder                       keeps shortcuts in that folder and out of the real lists, for checks
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ComTypes = System.Runtime.InteropServices.ComTypes;
using Path = System.IO.Path;

internal sealed class SetupException : Exception
{
    public readonly int Code;
    public SetupException(int code, string message) : base(message) { Code = code; }
}

/// <summary>What the person ticked. Null keeps things as they are, or as they usually are on a first install.</summary>
internal sealed class Choices
{
    public bool? Menu, Desktop, Startup;
}

/// <summary>Where everything goes. A check uses places of its own.</summary>
internal sealed class Places
{
    public string Target, StartMenu, Desktop, Keys, Run, Test;
    /// <summary>The folder it is in now, when that is known.</summary>
    public readonly string Before;
    private const string Current = @"Software\Microsoft\Windows\CurrentVersion\";

    public Places(string target, string test)
    {
        Test = test;
        if (test != null)
        {
            StartMenu = Path.Combine(test, "Start menu");
            Desktop = Path.Combine(test, "Desktop");
            Keys = @"Software\FeatherSetupTest\Uninstall";
            Run = @"Software\FeatherSetupTest\Run";
        }
        else
        {
            StartMenu = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            Desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Keys = Current + "Uninstall";
            Run = Current + "Run";
        }
        Before = Known();
        Target = Path.GetFullPath(target ?? Before ?? Fit(test != null ? Path.Combine(test, "Programs") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"))).TrimEnd('\\');
    }

    public string Entry { get { return Keys + @"\Feather"; } }
    public string Link { get { return Path.Combine(StartMenu, "Feather.lnk"); } }
    public string DeskLink { get { return Path.Combine(Desktop, "Feather.lnk"); } }
    public string App { get { return Path.Combine(Target, "Feather.exe"); } }
    public string List { get { return Path.Combine(Target, "installed.txt"); } }
    public string Remover { get { return Path.Combine(Target, "Uninstall.exe"); } }

    public bool Moves { get { return Before != null && !string.Equals(Before, Target, StringComparison.OrdinalIgnoreCase); } }

    private string Known()
    {
        var folder = Said("InstallLocation");
        return string.IsNullOrEmpty(folder) || !File.Exists(Path.Combine(folder, "installed.txt")) ? null : Path.GetFullPath(folder).TrimEnd('\\');
    }

    /// <summary>What Windows' list of apps says about the copy that's there.</summary>
    public string Said(string name)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Entry)) return key == null ? null : key.GetValue(name) as string;
    }

    /// <summary>Whether Windows starts this copy, or the one it takes the place of.</summary>
    public bool Starts()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Run))
        {
            var starts = key == null ? null : key.GetValue("Feather") as string;
            return starts != null && new[] { Target, Before }.Any(f => f != null && starts.IndexOf(Path.Combine(f, "Feather.exe"), StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }

    // --- Choosing a folder ---

    /// <summary>A folder of its own inside the one that was picked, unless that one is already Feather's.</summary>
    public static string Fit(string picked)
    {
        var name = Path.GetFileName(picked.TrimEnd('\\'));
        if (IsOurs(picked) || (name.IndexOf("Feather", StringComparison.OrdinalIgnoreCase) >= 0 && !IsTaken(picked))) return picked;
        return new[] { "Feather", "Feather app" }.Select(n => Path.Combine(picked, n)).FirstOrDefault(f => !IsTaken(f)) ?? Path.Combine(picked, "Feather");
    }

    private static bool IsOurs(string folder) { return File.Exists(Path.Combine(folder, "installed.txt")) && File.Exists(Path.Combine(folder, "Feather.exe")); }

    /// <summary>True when a folder holds something that isn't Feather.</summary>
    private static bool IsTaken(string folder)
    {
        return File.Exists(folder) || (Directory.Exists(folder) && !IsOurs(folder) && !File.Exists(Path.Combine(folder, "installed.txt"))
            && Directory.EnumerateFileSystemEntries(folder).Any(f => Path.GetFileName(f) != ".new" && Path.GetFileName(f) != ".old"));
    }

    /// <summary>Why Feather can't go in a folder. Null when it can.</summary>
    public static string Problem(string folder)
    {
        try
        {
            if (folder.Length < 3 || folder[1] != ':' || folder[2] != '\\' || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || folder.IndexOfAny(new[] { '*', '?', '/', '"' }) >= 0 || folder.IndexOf(':', 2) >= 0) return "Type a full folder, such as D:\\Feather.";
            var full = Path.GetFullPath(folder).TrimEnd('\\');
            if (full.Length < 4) return "Choose a folder on that drive, such as " + full + "\\Feather.";
            if (full.Length > 160) return "That folder's path is too long.";
            var drive = new DriveInfo(full.Substring(0, 1));
            if (!drive.IsReady) return "There is no drive " + full.Substring(0, 2) + " right now.";
            if (drive.DriveType == DriveType.CDRom) return "That drive can't be written to.";
            foreach (var kept in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows }.Select(Environment.GetFolderPath).Where(f => f.Length > 0))
                if ((full + "\\").StartsWith(kept + "\\", StringComparison.OrdinalIgnoreCase)) return "Only an administrator can change that folder. Choose another one.";
            if (IsTaken(full)) return "That folder already holds other files. Choose an empty one.";
            if (drive.AvailableFreeSpace < 30L << 20) return "There is too little room on " + full.Substring(0, 2) + ".";
            return null;
        }
        catch (Exception e)
        {
            if (!(e is ArgumentException || e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)) throw;
            return "Windows can't open that folder. Choose another one.";
        }
    }
}

internal static class Work
{
    public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

    public static void WaitFor(int process)
    {
        if (process <= 0) return;
        try
        {
            using (var other = Process.GetProcessById(process))
                if (!other.WaitForExit(30000)) throw new SetupException(3, "Feather is still open. Close it, then try again.");
        }
        catch (ArgumentException) { } // It closed already.
    }

    public static bool HasRuntime()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64"))
        {
            var place = key == null ? null : key.GetValue("InstallLocation") as string;
            if (!string.IsNullOrEmpty(place)) root = place;
        }
        var folder = Path.Combine(root, "shared", "Microsoft.WindowsDesktop.App");
        return Directory.Exists(folder) && Directory.EnumerateDirectories(folder, "10.*").Any();
    }

    /// <summary>Every Feather that's open, whichever folder it runs from. A check only sees its own.</summary>
    public static List<Process> Open(Places places, int except)
    {
        return Process.GetProcessesByName("Feather").Where(process =>
        {
            if (process.Id == except) return false;
            try
            {
                var module = process.MainModule;
                return module.FileVersionInfo.ProductName == "Feather" && (places.Test == null || module.FileName.StartsWith(places.Test + "\\", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception e)
            {
                if (!(e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw;
                return false; // Someone else's, or just closed.
            }
        }).ToList();
    }

    private static void StopIfRunning(string app)
    {
        foreach (var process in Process.GetProcessesByName("Feather"))
            using (process)
            {
                string file = null;
                try { file = process.MainModule.FileName; }
                catch (Exception e) { if (!(e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw; }
                if (string.Equals(file, app, StringComparison.OrdinalIgnoreCase)) throw new SetupException(3, "Feather is open. Close it first. It may be waiting by the clock.");
            }
    }

    /// <summary>A file's place under a folder. Null when it would land anywhere else.</summary>
    private static string Under(string folder, string name)
    {
        var full = Path.GetFullPath(Path.Combine(folder, name));
        return full.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to));
        for (var tries = 0; ; tries++)
        {
            try { File.Move(from, to); return; }
            catch (Exception e) // A virus scanner may hold a new file for a moment.
            {
                if (tries >= 15 || !(e is IOException || e is UnauthorizedAccessException) || !File.Exists(from)) throw;
                Thread.Sleep(200);
            }
        }
    }

    private static void Clear(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; } // Left for next time.
    }

    private static string[] Listed(string folder)
    {
        var list = Path.Combine(folder, "installed.txt");
        return File.Exists(list) ? File.ReadAllLines(list).Where(l => l.Length > 0 && Under(folder, l) != null).ToArray() : new string[0];
    }

    /// <param name="update">Feather replaces itself. Another copy that Windows knows about is left alone then.</param>
    public static void Install(Places places, Choices choices, bool update, int wait, Action<double> progress)
    {
        WaitFor(wait);
        var moves = places.Moves && !update;
        StopIfRunning(places.App);
        if (moves) StopIfRunning(Path.Combine(places.Before, "Feather.exe"));
        var before = Listed(places.Target);
        var problem = before.Length > 0 ? null : Places.Problem(places.Target);
        if (problem != null) throw new SetupException(4, problem);
        try { Directory.CreateDirectory(places.Target); }
        catch (UnauthorizedAccessException) { throw new SetupException(7, "Windows doesn't let Feather write there. Choose another folder."); }

        string fresh = Path.Combine(places.Target, ".new"), old = Path.Combine(places.Target, ".old");
        Clear(fresh);
        Clear(old);
        var names = new List<string>();
        using (var packed = new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("payload")))
        {
            foreach (var entry in packed.Entries.Where(e => e.Name.Length > 0))
            {
                var name = entry.FullName.Replace('/', '\\');
                var file = Under(fresh, name);
                if (file == null) throw new SetupException(5, "This setup program is damaged. Download it again.");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                entry.ExtractToFile(file, true);
                names.Add(name);
                progress(0.75 * names.Count / packed.Entries.Count);
            }
        }
        var me = Assembly.GetExecutingAssembly().Location;
        File.Copy(me, Path.Combine(fresh, "Uninstall.exe"), true);
        names.Add("Uninstall.exe");

        // The old files step aside and only go once the new ones are all in place.
        var moved = new List<string>();
        var placed = new List<string>();
        try
        {
            foreach (var name in before.Union(names, StringComparer.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(places.Target, name))) continue;
                Move(Path.Combine(places.Target, name), Path.Combine(old, name));
                moved.Add(name);
            }
            foreach (var name in names)
            {
                Move(Path.Combine(fresh, name), Path.Combine(places.Target, name));
                placed.Add(name);
                progress(0.75 + 0.2 * placed.Count / names.Count);
            }
            File.WriteAllLines(places.List, names.Concat(new[] { "installed.txt" }));
        }
        catch
        {
            foreach (var name in placed) File.Delete(Path.Combine(places.Target, name));
            foreach (var name in moved) Move(Path.Combine(old, name), Path.Combine(places.Target, name));
            Clear(fresh);
            throw;
        }
        Clear(fresh);
        Clear(old);
        Tidy(places.Target);

        bool starts = choices.Startup ?? places.Starts(), started = places.Starts();
        Set(places.Link, choices.Menu ?? (places.Before == null || File.Exists(places.Link)), places);
        Set(places.DeskLink, choices.Desktop ?? File.Exists(places.DeskLink), places);
        if (starts) using (var key = Registry.CurrentUser.CreateSubKey(places.Run)) key.SetValue("Feather", "\"" + places.App + "\" --background");
        else if (started) using (var key = Registry.CurrentUser.OpenSubKey(places.Run, true)) key.DeleteValue("Feather", false);
        using (var key = Registry.CurrentUser.CreateSubKey(places.Entry))
        {
            key.SetValue("DisplayName", "Feather");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("Publisher", "Feather");
            key.SetValue("DisplayIcon", places.App);
            key.SetValue("InstallLocation", places.Target);
            key.SetValue("UninstallString", "\"" + places.Remover + "\" /uninstall");
            key.SetValue("EstimatedSize", (int)(names.Sum(n => new FileInfo(Path.Combine(places.Target, n)).Length) / 1024), RegistryValueKind.DWord);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        if (moves) Leave(places);
        progress(1);
    }

    /// <summary>After a move: presets on the desktop open the new copy, and the old one goes.</summary>
    private static void Leave(Places places)
    {
        var app = Path.Combine(places.Before, "Feather.exe");
        foreach (var link in new[] { places.Desktop, places.StartMenu }.Where(Directory.Exists).SelectMany(f => Directory.EnumerateFiles(f, "*.lnk")).ToList())
        {
            try { Links.Retarget(link, app, places.App); }
            catch (Exception e) { if (!(e is COMException || e is IOException || e is UnauthorizedAccessException)) throw; } // Someone else's shortcut that can't be read.
        }
        // The new copy works by now, so a file that won't go is no reason to call this a failure.
        try { Empty(places.Before); }
        catch (Exception e) { if (!(e is IOException || e is UnauthorizedAccessException)) throw; }
    }

    private static void Set(string link, bool wanted, Places places)
    {
        if (wanted) Shortcut(link, places);
        else Delete(link);
    }

    /// <summary>Removes only what setup put in a folder, so a file someone added stays.</summary>
    private static void Empty(string folder)
    {
        foreach (var name in Listed(folder).Where(n => n != "installed.txt")) Delete(Path.Combine(folder, name));
        Delete(Path.Combine(folder, "installed.txt"));
        Clear(Path.Combine(folder, ".old"));
        Tidy(folder);
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    public static void Remove(Places places, int wait)
    {
        WaitFor(wait);
        StopIfRunning(places.App);
        if (Listed(places.Target).Length == 0) throw new SetupException(6, "Feather isn't installed in " + places.Target + ".");
        Empty(places.Target);
        foreach (var link in new[] { places.Link, places.DeskLink }) Delete(link);
        Registry.CurrentUser.DeleteSubKeyTree(places.Entry, false);
        using (var key = Registry.CurrentUser.OpenSubKey(places.Run, true))
        {
            var starts = key == null ? null : key.GetValue("Feather") as string;
            if (starts != null && starts.IndexOf(places.App, StringComparison.OrdinalIgnoreCase) >= 0) key.DeleteValue("Feather");
        }
    }

    private static void Delete(string file)
    {
        for (var tries = 0; File.Exists(file); tries++)
        {
            try { File.Delete(file); }
            catch (Exception e)
            {
                if (tries >= 15 || !(e is IOException || e is UnauthorizedAccessException)) throw;
                Thread.Sleep(200);
            }
        }
    }

    private static void Tidy(string folder)
    {
        foreach (var inner in Directory.EnumerateDirectories(folder).ToList())
        {
            Tidy(inner);
            if (!Directory.EnumerateFileSystemEntries(inner).Any()) Directory.Delete(inner);
        }
    }

    private static void Shortcut(string link, Places places)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link));
        Links.Make(link, places.App, "Mods, graphics and tools for Flight Simulator 2024");
    }
}

internal static class Program
{
    private static Window _window;
    private static bool _night;
    private static T Part<T>(string name) where T : class { return (T)_window.FindName(name); }

    [STAThread]
    private static int Main(string[] args)
    {
        Func<string, string> value = name => args.Where(a => a.StartsWith("/" + name + ":", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(name.Length + 2).Trim('"')).FirstOrDefault();
        Func<string, bool> has = name => args.Any(a => a.Equals("/" + name, StringComparison.OrdinalIgnoreCase));
        int wait;
        int.TryParse(value("wait") ?? "", out wait);
        var test = value("test");
        _night = has("night"); // For pictures.
        try
        {
            var places = new Places(value("to"), test == null ? null : Path.GetFullPath(test));
            if (has("uninstall"))
            {
                // A program can't delete itself, so a copy outside the folder does it.
                var me = Assembly.GetExecutingAssembly().Location;
                if (me.StartsWith(places.Target + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    if (!has("quiet") && !Ask(places)) return 1;
                    var copy = Path.Combine(test ?? Path.GetTempPath(), "Feather-Uninstall.exe");
                    File.Copy(me, copy, true);
                    Process.Start(new ProcessStartInfo(copy, string.Format("/uninstall /asked {0} /wait:{1} \"/to:{2}\" {3}", has("quiet") ? "/quiet" : "", Process.GetCurrentProcess().Id, places.Target, test == null ? "" : "\"/test:" + test + "\"")) { UseShellExecute = false });
                    return 0;
                }
                if (!has("quiet") && !has("asked") && !Ask(places)) return 1;
                Work.Remove(places, wait);
                if (!has("quiet")) Tell("Feather is gone", "Your mods, presets and settings are still where they were.");
                return 0;
            }
            if (has("quiet"))
            {
                if (!Work.HasRuntime()) return 2;
                Work.Install(places, new Choices { Desktop = has("desktop") ? true : (bool?)null, Menu = has("nostartmenu") ? false : (bool?)null, Startup = has("startup") ? true : (bool?)null }, false, wait, p => { });
                return 0;
            }
            return Show(places, has("update"), wait, value("picture"));
        }
        catch (Exception e)
        {
            var known = e as SetupException;
            if (!has("quiet")) Tell("That didn't work", e.Message);
            else File.WriteAllText(Path.Combine(test ?? Path.GetTempPath(), "Feather-Setup.log"), e.ToString());
            return known == null ? 1 : known.Code;
        }
    }

    // --- The window ---

    private static void Open(string head, string words)
    {
        if (_window == null)
        {
            string layout, feather;
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("window"))) layout = reader.ReadToEnd();
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("feather"))) feather = reader.ReadToEnd();
            _window = (Window)XamlReader.Parse(layout);
            var theme = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            var light = !_night && !(theme is int && (int)theme == 0);
            Action<string, string, string> colour = (key, day, night) => _window.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? day : night));
            colour("Bg", "#FFFFFF", "#15171B");
            colour("Ink", "#0B0D10", "#F7F8FA");
            colour("OnInk", "#FFFFFF", "#0B0D10");
            colour("Muted", "#565E69", "#AAB2BD");
            colour("Line", "#DCDFE4", "#343943");
            colour("Field", "#F4F5F7", "#1E2126");
            colour("Wrong", "#B3261E", "#FF9A8F");
            Part<System.Windows.Shapes.Path>("Logo").Data = Geometry.Parse(feather);
            _window.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) _window.DragMove(); };
            Part<Button>("No").Click += (s, e) => _window.Close();
        }
        Part<TextBlock>("Head").Text = head;
        Part<TextBlock>("Words").Text = words;
    }

    private static void Tell(string head, string words)
    {
        _window = null;
        Open(head, words);
        Part<StackPanel>("Options").Visibility = Part<Button>("No").Visibility = Visibility.Collapsed;
        var yes = Part<Button>("Yes");
        yes.Content = "Close";
        yes.Click += (s, e) => _window.Close();
        _window.ShowDialog();
    }

    private static void Start(Places places)
    {
        Process.Start(new ProcessStartInfo(places.App, places.Test == null ? "" : "--data \"" + Path.Combine(places.Test, "data") + "\" --background") { WorkingDirectory = places.Target, UseShellExecute = false });
    }

    private static bool Ask(Places places)
    {
        Open("Take Feather off this PC?", "Your mods, presets and settings stay where they are, and mods that are on stay on in the sim.");
        Part<StackPanel>("Options").Visibility = Visibility.Collapsed;
        var yes = Part<Button>("Yes");
        var sure = false;
        yes.Content = "Uninstall";
        yes.Click += (s, e) => { sure = true; _window.Close(); };
        _window.ShowDialog();
        return sure;
    }

    private static int Show(Places places, bool update, int wait, string picture)
    {
        var code = 1;
        var done = false;
        var had = places.Before != null;
        var there = had ? places.Said("DisplayVersion") ?? "" : "";
        Version now, mine = new Version(Work.Version);
        var order = Version.TryParse(there, out now) ? now.CompareTo(mine) : -1;
        const string only = "For Flight Simulator 2024.\nInstalls only for you, no administrator needed.";
        var title = update ? "Updating Feather" : !had ? "Install Feather" : order < 0 ? "Update Feather to " + Work.Version : "Feather " + there + " is installed";
        Open(title, had && order >= 0 ? "Change where it is and how it opens, or put it back in order." : only);
        Button yes = Part<Button>("Yes"), no = Part<Button>("No");
        CheckBox menu = Part<CheckBox>("Menu"), desk = Part<CheckBox>("Desk"), startup = Part<CheckBox>("Startup");
        TextBox to = Part<TextBox>("To");
        var room = Part<TextBlock>("Room");
        var options = Part<StackPanel>("Options");
        if (places.Test != null) { _window.WindowStartupLocation = WindowStartupLocation.Manual; _window.Left = -4000; _window.ShowActivated = _window.ShowInTaskbar = false; }

        // What's ticked is how things are now.
        menu.IsChecked = !had || File.Exists(places.Link);
        desk.IsChecked = File.Exists(places.DeskLink);
        startup.IsChecked = places.Starts();
        options.Visibility = update ? Visibility.Collapsed : Visibility.Visible;

        // The line under the folder says what's wrong with it, and the button waits until it's right.
        Action look = () =>
        {
            var folder = to.Text.Trim().Trim('"').TrimEnd('\\');
            var problem = Places.Problem(folder.Length == 2 ? folder + "\\" : folder);
            yes.IsEnabled = problem == null;
            if (problem == null)
            {
                places.Target = Path.GetFullPath(folder);
                var free = new DriveInfo(places.Target.Substring(0, 1)).AvailableFreeSpace / (double)(1 << 30);
                room.Text = places.Moves ? "Feather moves here. Your mods, presets and settings stay where they are." : string.Format("Needs 4 MB. {0} GB free on {1}", free < 10 ? free.ToString("0.0") : free.ToString("#,0"), places.Target.Substring(0, 2));
            }
            else room.Text = problem;
            room.SetResourceReference(TextBlock.ForegroundProperty, problem == null ? "Muted" : "Wrong");
            yes.Content = !had ? "Install" : places.Moves ? "Move" : order < 0 ? "Update" : order == 0 ? "Apply" : "Go back to " + Work.Version;
        };
        to.Text = places.Target;
        to.TextChanged += (s, e) => look();
        Part<Button>("Browse").Click += (s, e) =>
        {
            var picked = Picker.Ask(_window, to.Text);
            if (picked != null) to.Text = Places.Fit(picked);
        };
        if (update) yes.Content = "Update";
        else look();

        Action missing = () =>
        {
            Open("One thing first", "Feather needs Microsoft's .NET 10 Desktop Runtime, which is free. Choose the x64 desktop runtime on the page that opens, install it, then come back here.");
            options.Visibility = Visibility.Collapsed;
            yes.Content = "Open Microsoft's page";
        };
        Func<Task> install = async () =>
        {
            yes.IsEnabled = no.IsEnabled = false;
            options.Visibility = Part<StackPanel>("Row").Visibility = Visibility.Collapsed;
            Border track = Part<Border>("Track"), fill = Part<Border>("Fill");
            track.Visibility = Visibility.Visible;
            Open(update ? "Updating Feather" : places.Moves ? "Moving Feather" : had && order < 0 ? "Updating Feather" : "Installing Feather", "This takes a few seconds.");
            _window.UpdateLayout();
            var wide = track.ActualWidth;
            Action<double> progress = p => _window.Dispatcher.BeginInvoke(new Action(() => fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(wide * p, TimeSpan.FromMilliseconds(160)))));
            var choices = update ? new Choices() : new Choices { Menu = menu.IsChecked == true, Desktop = desk.IsChecked == true, Startup = startup.IsChecked == true };
            try
            {
                await Task.Run(() => Work.Install(places, choices, update, wait, progress));
                await Task.Delay(350);
                done = true;
                code = 0;
                if (update) { Start(places); _window.Close(); return; }
                Open("Feather is ready", choices.Menu == true ? "You'll find it in the Start menu." : choices.Desktop == true ? "You'll find it on your desktop." : "It's in " + places.Target);
                yes.Content = "Open Feather";
                no.Content = "Close";
            }
            catch (Exception e)
            {
                var known = e as SetupException;
                code = known == null ? 1 : known.Code;
                Open("That didn't work", e.Message);
                // Another folder may be all it takes.
                if (!update) options.Visibility = Visibility.Visible;
                yes.Content = "Try again";
            }
            track.Visibility = Visibility.Collapsed;
            Part<StackPanel>("Row").Visibility = Visibility.Visible;
            yes.IsEnabled = no.IsEnabled = true;
        };
        // An open one would come back to the front instead of the new one, so it goes first. That's asked.
        var open = new List<Process>();
        yes.Click += async (s, e) =>
        {
            if (!done && !update && Work.HasRuntime())
            {
                if (open.Count == 0)
                {
                    open = Work.Open(places, wait);
                    if (open.Count > 0)
                    {
                        var file = open[0].MainModule.FileVersionInfo;
                        Open("Feather is still open", string.Format("Version {0}.{1}.{2} is running from {3}. Setup closes it first, and anything it's still doing stops.", file.FileMajorPart, file.FileMinorPart, file.FileBuildPart, Path.GetDirectoryName(file.FileName)));
                        options.Visibility = Visibility.Collapsed;
                        yes.Content = "Close it and continue";
                        return;
                    }
                }
                else
                {
                    yes.IsEnabled = no.IsEnabled = false;
                    var closed = await Task.Run(() => open.Select(Feather.OtherCopy.Close).ToList().All(c => c));
                    yes.IsEnabled = no.IsEnabled = true;
                    open.Clear();
                    if (!closed)
                    {
                        Open("Feather didn't close", "Right-click its icon by the clock and choose Quit, then try again.");
                        yes.Content = "Try again";
                        return;
                    }
                }
            }
            if (done) { Start(places); _window.Close(); }
            else if (!Work.HasRuntime()) { if ((string)yes.Content == "Open Microsoft's page") Process.Start("https://dotnet.microsoft.com/download/dotnet/10.0"); else missing(); }
            else await install();
        };
        // Coming back from Microsoft's page.
        _window.Activated += (s, e) =>
        {
            if ((string)yes.Content != "Open Microsoft's page" || !Work.HasRuntime()) return;
            Open(title, "The runtime is in place.");
            if (update) yes.Content = "Update";
            else { options.Visibility = Visibility.Visible; look(); }
        };
        _window.Loaded += async (s, e) =>
        {
            if (picture != null)
            {
                await Task.Delay(300);
                var root = (FrameworkElement)_window.Content;
                var shot = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                var back = new DrawingVisual();
                using (var dc = back.RenderOpen()) dc.DrawRectangle(_window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                shot.Render(back);
                shot.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
                using (var file = File.Create(picture)) png.Save(file);
                _window.Close();
            }
            else if (update && Work.HasRuntime()) await install();
        };
        _window.ShowDialog();
        return code;
    }
}

/// <summary>Shortcuts, made the way Explorer makes them, so a folder can have any letters in its name.</summary>
internal static class Links
{
    public static void Make(string link, string program, string about)
    {
        var shell = (IShellLink)new ShellLink();
        shell.SetPath(program);
        shell.SetWorkingDirectory(Path.GetDirectoryName(program));
        shell.SetDescription(about);
        ((ComTypes.IPersistFile)shell).Save(link, true);
    }

    /// <summary>Points a shortcut to a program's new place. Shortcuts to anything else stay as they are.</summary>
    public static void Retarget(string link, string from, string to)
    {
        var shell = (IShellLink)new ShellLink();
        ((ComTypes.IPersistFile)shell).Load(link, 0);
        var text = new StringBuilder(1024);
        shell.GetPath(text, text.Capacity, IntPtr.Zero, 0);
        if (!string.Equals(text.ToString(), from, StringComparison.OrdinalIgnoreCase)) return;
        int index;
        shell.GetIconLocation(text, text.Capacity, out index);
        if (string.Equals(text.ToString(), from, StringComparison.OrdinalIgnoreCase)) shell.SetIconLocation(to, index);
        shell.SetPath(to);
        shell.SetWorkingDirectory(Path.GetDirectoryName(to));
        ((ComTypes.IPersistFile)shell).Save(link, true);
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    // Only as far as the last one used. Their order is what counts.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string folder, uint reserved);
        void Resolve(IntPtr owner, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}

/// <summary>Windows' own window for choosing a folder.</summary>
internal static class Picker
{
    public static string Ask(Window owner, string now)
    {
        var dialog = (IFileDialog)new FileOpenDialog();
        uint options;
        dialog.GetOptions(out options);
        dialog.SetOptions(options | 0x20 | 0x40); // Folders, and only real ones.
        dialog.SetTitle("Where should Feather go?");
        dialog.SetOkButtonLabel("Choose this folder");
        var start = now;
        while (!string.IsNullOrEmpty(start) && !Directory.Exists(start)) start = Parent(start);
        IShellItem item;
        var kind = typeof(IShellItem).GUID;
        if (!string.IsNullOrEmpty(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, ref kind, out item) == 0) dialog.SetFolder(item);
        if (dialog.Show(new System.Windows.Interop.WindowInteropHelper(owner).Handle) != 0) return null;
        dialog.GetResult(out item);
        string path;
        item.GetDisplayName(0x80058000, out path);
        return path;
    }

    private static string Parent(string folder)
    {
        try { return Path.GetDirectoryName(folder); }
        catch (ArgumentException) { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid kind, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialog { }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr context, ref Guid handler, ref Guid kind, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    // Only as far as the last one used. Their order is what counts.
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(uint count, IntPtr types);
        void SetFileTypeIndex(uint index);
        void GetFileTypeIndex(out uint index);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder(IShellItem item);
        void SetFolder(IShellItem item);
        void GetFolder(out IShellItem item);
        void GetCurrentSelection(out IShellItem item);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IShellItem item);
    }
}
