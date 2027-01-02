// Puts Feather on a PC, updates it and takes it off again. Written for the compiler that comes with Windows
// (C# 5), so building the setup program needs nothing extra and it runs before .NET 10 is there.
//
//   Feather-Setup.exe                  asks, then installs
//   /quiet                             installs without a window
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
using Path = System.IO.Path;

internal sealed class SetupException : Exception
{
    public readonly int Code;
    public SetupException(int code, string message) : base(message) { Code = code; }
}

/// <summary>Where everything goes. A check uses places of its own.</summary>
internal sealed class Places
{
    public string Target, StartMenu, Desktop, Keys, Run, Test;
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
        Target = Path.GetFullPath(target ?? Known() ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Feather")).TrimEnd('\\');
    }

    public string Entry { get { return Keys + @"\Feather"; } }
    public string Link { get { return Path.Combine(StartMenu, "Feather.lnk"); } }
    public string DeskLink { get { return Path.Combine(Desktop, "Feather.lnk"); } }
    public string App { get { return Path.Combine(Target, "Feather.exe"); } }
    public string List { get { return Path.Combine(Target, "installed.txt"); } }
    public string Remover { get { return Path.Combine(Target, "Uninstall.exe"); } }

    /// <summary>The folder it was installed in before.</summary>
    public string Known()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(Entry))
        {
            var folder = key == null ? null : key.GetValue("InstallLocation") as string;
            return string.IsNullOrEmpty(folder) || !Directory.Exists(folder) ? null : folder;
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

    private static void StopIfRunning(Places places)
    {
        foreach (var process in Process.GetProcessesByName("Feather"))
            using (process)
            {
                string file = null;
                try { file = process.MainModule.FileName; }
                catch (Exception e) { if (!(e is InvalidOperationException || e is System.ComponentModel.Win32Exception)) throw; }
                if (string.Equals(file, places.App, StringComparison.OrdinalIgnoreCase)) throw new SetupException(3, "Feather is open. Close it first. It may be waiting by the clock.");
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

    private static string[] Listed(Places places)
    {
        return File.Exists(places.List) ? File.ReadAllLines(places.List).Where(l => l.Length > 0 && Under(places.Target, l) != null).ToArray() : new string[0];
    }

    public static void Install(Places places, bool desktop, int wait, Action<double> progress)
    {
        WaitFor(wait);
        StopIfRunning(places);
        var before = Listed(places);
        if (before.Length == 0 && Directory.Exists(places.Target) && Directory.EnumerateFileSystemEntries(places.Target).Any(f => Path.GetFileName(f) != ".new" && Path.GetFileName(f) != ".old"))
            throw new SetupException(4, places.Target + " already holds other files. Choose an empty folder.");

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

        Shortcut(places.Link, places);
        if (desktop) Shortcut(places.DeskLink, places);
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
        progress(1);
    }

    /// <summary>Removes only what setup put there, so a file someone added stays.</summary>
    public static void Remove(Places places, int wait)
    {
        WaitFor(wait);
        StopIfRunning(places);
        var files = Listed(places);
        if (files.Length == 0) throw new SetupException(6, "Feather isn't installed in " + places.Target + ".");
        foreach (var name in files.Where(n => n != "installed.txt")) Delete(Path.Combine(places.Target, name));
        Delete(places.List);
        Clear(Path.Combine(places.Target, ".old"));
        Tidy(places.Target);
        if (!Directory.EnumerateFileSystemEntries(places.Target).Any()) Directory.Delete(places.Target);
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
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic made = shell.CreateShortcut(link);
        made.TargetPath = places.App;
        made.WorkingDirectory = places.Target;
        made.Description = "Mods, graphics and tools for Flight Simulator 2024";
        made.Save();
    }
}

internal static class Program
{
    private static Window _window;
    private static T Part<T>(string name) where T : class { return (T)_window.FindName(name); }

    [STAThread]
    private static int Main(string[] args)
    {
        Func<string, string> value = name => args.Where(a => a.StartsWith("/" + name + ":", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(name.Length + 2).Trim('"')).FirstOrDefault();
        Func<string, bool> has = name => args.Any(a => a.Equals("/" + name, StringComparison.OrdinalIgnoreCase));
        int wait;
        int.TryParse(value("wait") ?? "", out wait);
        var test = value("test");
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
                Work.Install(places, has("desktop"), wait, p => { });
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
            var light = !(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int) || (int)Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) != 0;
            Action<string, string, string> colour = (key, day, night) => _window.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(light ? day : night));
            colour("Bg", "#FFFFFF", "#15171B");
            colour("Ink", "#0B0D10", "#F7F8FA");
            colour("OnInk", "#FFFFFF", "#0B0D10");
            colour("Muted", "#565E69", "#AAB2BD");
            colour("Line", "#DCDFE4", "#343943");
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
        Part<CheckBox>("Desk").Visibility = Part<Button>("No").Visibility = Visibility.Collapsed;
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
        Part<CheckBox>("Desk").Visibility = Visibility.Collapsed;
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
        var had = places.Known() != null;
        Open(update ? "Updating Feather" : had ? "Update Feather to " + Work.Version : "Install Feather", "For Flight Simulator 2024. It installs only for you and needs no administrator.");
        Button yes = Part<Button>("Yes"), no = Part<Button>("No");
        var desk = Part<CheckBox>("Desk");
        if (places.Test != null) { _window.WindowStartupLocation = WindowStartupLocation.Manual; _window.Left = -4000; _window.ShowActivated = _window.ShowInTaskbar = false; }
        desk.Visibility = had ? Visibility.Collapsed : Visibility.Visible;
        yes.Content = had ? "Update" : "Install";

        Action missing = () =>
        {
            Open("One thing first", "Feather needs Microsoft's .NET 10 Desktop Runtime, which is free. Choose the x64 desktop runtime on the page that opens, install it, then come back here.");
            desk.Visibility = Visibility.Collapsed;
            yes.Content = "Open Microsoft's page";
        };
        Func<Task> install = async () =>
        {
            yes.IsEnabled = no.IsEnabled = false;
            desk.Visibility = Part<StackPanel>("Row").Visibility = Visibility.Collapsed;
            Border track = Part<Border>("Track"), fill = Part<Border>("Fill");
            track.Visibility = Visibility.Visible;
            Open(update || had ? "Updating Feather" : "Installing Feather", "This takes a few seconds.");
            _window.UpdateLayout();
            var wide = track.ActualWidth;
            Action<double> progress = p => _window.Dispatcher.BeginInvoke(new Action(() => fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(wide * p, TimeSpan.FromMilliseconds(160)))));
            var desktop = desk.IsChecked == true;
            try
            {
                await Task.Run(() => Work.Install(places, desktop, wait, progress));
                await Task.Delay(350);
                done = true;
                code = 0;
                if (update) { Start(places); _window.Close(); return; }
                Open("Feather is ready", "You'll find it in the Start menu.");
                yes.Content = "Open Feather";
                no.Content = "Close";
            }
            catch (Exception e)
            {
                var known = e as SetupException;
                code = known == null ? 1 : known.Code;
                Open("That didn't work", e.Message);
                yes.Content = "Try again";
            }
            track.Visibility = Visibility.Collapsed;
            Part<StackPanel>("Row").Visibility = Visibility.Visible;
            yes.IsEnabled = no.IsEnabled = true;
        };
        yes.Click += async (s, e) =>
        {
            if (done) { Start(places); _window.Close(); }
            else if (!Work.HasRuntime()) { if ((string)yes.Content == "Open Microsoft's page") Process.Start("https://dotnet.microsoft.com/download/dotnet/10.0"); else missing(); }
            else await install();
        };
        // Coming back from Microsoft's page.
        _window.Activated += (s, e) => { if ((string)yes.Content == "Open Microsoft's page" && Work.HasRuntime()) { Open("Install Feather", "The runtime is in place."); yes.Content = "Install"; } };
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
