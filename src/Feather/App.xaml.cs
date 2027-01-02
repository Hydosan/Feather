using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Feather.Controls;
using Feather.Core;
using Microsoft.Win32;

namespace Feather;

/// <summary>
/// Options: --fly &lt;preset&gt; starts the sim with a preset, --background starts by the clock without a window,
/// --data &lt;folder&gt; keeps Feather's own files somewhere else.
/// </summary>
public partial class App : Application
{
    private Mutex? _single;
    private Tray? _tray;

    /// <summary>Set before the first window opens.</summary>
    public static AppModel Model { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if DEBUG
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "stand-in.txt")))
        {
            // A copy of this program that only shows an empty window, for checking that tools open and close with the sim.
            if (File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "stand-in.txt")) == "splash")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var start = new Window { Title = "Stand-in start", Width = 300, Height = 180, Left = SystemParameters.VirtualScreenLeft - 900, Top = 60, WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                start.Show();
                await Task.Delay(1200);
                start.Close();
                ShutdownMode = ShutdownMode.OnMainWindowClose;
            }
            MainWindow = new Window { Title = "Stand-in", Width = 420, Height = 300, Left = SystemParameters.VirtualScreenLeft - 900, Top = 60, Background = Brushes.SteelBlue, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            MainWindow.Show();
            return;
        }
#endif
        string? Option(string name) => e.Args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var data = Option("--data");
        var quietly = e.Args.Contains("--background");

        // Two copies would fight over the same library, so a second one passes on what it was asked and leaves.
        var name = "Feather.FS2024" + (data is null ? "" : "." + Path.GetFileName(data));
        _single = new Mutex(true, name, out var first);
        if (!first)
        {
            if (quietly || !await Pass(name, Option("--fly") is { } wanted ? "fly " + wanted : "show") || !IsFree(_single))
            {
                Shutdown();
                return;
            }
        }

        Resources["Fast"] = Motion.For(130);
        Resources["Move"] = Motion.For(220);
        var env = Env.Real(data);
#if DEBUG
        if (Option("--root") is { } root) env = Env.Under(root); // The window check never touches the real profile.
        AppModel.RepoInTest = Option("--repo");
        if (Option("--scale") is { } larger) AppModel.TextScaleInTest = double.Parse(larger, System.Globalization.CultureInfo.InvariantCulture);
        _contrast = Option("--theme") == "Contrast" ? true : null;
#endif
        _look = Option("--theme") switch { "Day" => Look.Light, "Night" => Look.Dark, _ => State.Load(env).Look };
        Resources.MergedDictionaries.Add(Colours());
        Resources.MergedDictionaries.Add(Dictionary("Controls"));
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(WindowsChanged);
        // Signing out must not be held up by a window that would rather stay by the clock.
        SessionEnding += (_, _) => _quitting = true;
        DispatcherUnhandledException += (_, error) =>
        {
            Directory.CreateDirectory(env.Data);
            var log = Path.Combine(env.Data, "errors.log");
            // The same error again and again shouldn't fill the drive.
            if (new FileInfo(log) is { Exists: true, Length: > 1 << 20 }) File.Move(log, log + ".old", overwrite: true);
            File.AppendAllText(log, $"{DateTime.Now:s} {error.Exception}\n\n");
            if (MainWindow is not Feather.MainWindow { IsLoaded: true })
            {
                MainWindow?.Hide();
                MessageBox.Show($"Feather couldn't start. Details are in {log}.\n\n{error.Exception.Message}", "Feather", MessageBoxButton.OK, MessageBoxImage.Error);
                return; // There is no main window to carry on in, so let it close.
            }
            Model.Say($"Something went wrong: {error.Exception.Message} Details are in {log}.", failed: true);
            error.Handled = true;
        };

        SplashWindow? splash = null;
        if (!quietly)
        {
            splash = new SplashWindow();
#if DEBUG
            OutOfTheWay(splash);
            if (Option("--probe") is { } pictures) Probe.Watch(splash, pictures);
#endif
            UseIcon(splash);
            splash.Show();
            await splash.Drawn;
        }
#if DEBUG
        void OutOfTheWay(Window window)
        {
            // Whoever is using the PC shouldn't be disturbed by a check.
            if (Option("--probe") is null) return;
            (window.ShowActivated, window.ShowInTaskbar, window.WindowStartupLocation) = (false, false, WindowStartupLocation.Manual);
            (window.Left, window.Top) = (SystemParameters.VirtualScreenLeft - 1400, 60);
        }
#endif

        splash?.Step(0.1, "Checking your PC");
        var (width, height) = ScreenSize();
        Model = new AppModel(env, await Task.Run(() => Hardware.Detect(width, height)));
        var ready = Model.Start((value, text) => splash?.Step(value, text));
        // A slow drive shouldn't keep anyone out. The screens fill in by themselves.
        await Task.WhenAny(ready, Task.Delay(8000));
        if (ready.IsCompleted) await ready;
        splash?.Step(0.9, "Opening");
        if (splash is not null) await splash.Settled;
        if (splash?.IsClosed == true) return; // Closed while loading, so the app is on its way out.

        var window = new MainWindow();
        if (splash is not null)
        {
            splash.Step(1, "Ready");
            await splash.Settled;
            if (Motion.Enabled) await Task.Delay(140); // Lets the bar reach the end.
            if (splash.IsClosed) return;
        }
        MainWindow = window;
#if DEBUG
        OutOfTheWay(window);
#endif
        UseIcon(window);
        if (Option("--probe") is null || !env.IsTest)
        {
            _tray = new Tray(window);
            _ = Hear(name);
        }
        if (splash is not null)
        {
            splash.Topmost = true; // Stays in front until there is something behind it to see.
            window.ContentRendered += (_, _) => splash.Close();
            window.Show();
            _ = window.Welcome();
        }
        if (Option("--fly") is { } flight) _ = FlyNamed(flight);
#if DEBUG
        if (Option("--probe") is { } folder) _ = e.Args.Contains("--shots") ? Probe.TakePictures(window, folder) : Option("--part") is { } part ? Probe.RunPart(part, window, folder) : Probe.Run(window, folder);
#endif
    }

    private static async Task FlyNamed(string idOrName)
    {
        if (Model.PresetNamed(idOrName) is { } preset) await Model.Fly(preset);
        else Model.Say("That preset is gone, so nothing was started. Make a new shortcut from the preset you want.", failed: true);
    }

    // --- Staying by the clock ---

    private static bool _quitting;

    /// <summary>Whether closing the window should only put it away.</summary>
    public static bool StaysOpen => !_quitting && Model.RunsInBackground && ((App)Current)._tray is not null;

    public static void Quit()
    {
        _quitting = true;
        if (Current.MainWindow is { } window) window.Close();
        else Current.Shutdown();
    }

    public static void ShowWindow()
    {
        if (Current.MainWindow is not Feather.MainWindow window) return;
        var first = !window.IsLoaded;
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        if (first) _ = window.Welcome();
    }

    public static bool IsShown => Current.MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized };

    /// <summary>Says something by the clock when the window isn't there to say it.</summary>
    public static void Announce(string title, string text, Action clicked)
    {
        if (Model.TellsByClock && Current.MainWindow is not { IsVisible: true }) ((App)Current)._tray?.Tell(title, text, clicked);
    }

    public static async void WentAway()
    {
        if (Model.NeedsTold()) ((App)Current)._tray?.Tell("Feather is still here", "It opens and closes your tools with the sim. Click the feather by the clock to come back, or right-click it to close.");
        await Task.Delay(3000);
        if (!IsShown) Settle();
    }

    /// <summary>Gives back the memory that only the window needed. It may be by the clock for the rest of the day.</summary>
    internal static void Settle()
    {
        Pictures.Forget();
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Listens for a second Feather that was started, from a shortcut for example.</summary>
    private async Task Hear(string name)
    {
        while (true)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe);
                using var limit = new CancellationTokenSource(2000);
                var wish = await reader.ReadLineAsync(limit.Token) ?? "";
                ShowWindow();
                if (wish.StartsWith("fly ")) _ = FlyNamed(wish[4..]);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                await Task.Delay(500);
            }
        }
    }

    /// <summary>Tells the Feather that's open what was asked. An older one would only bring itself back, so that one can be closed instead.</summary>
    /// <returns>Whether it closed, and this one can start.</returns>
    private static async Task<bool> Pass(string name, string wish, bool mayClose = true)
    {
        try
        {
            AllowSetForegroundWindow(uint.MaxValue);
            await using var pipe = new NamedPipeClientStream(".", name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(3000);
            if (mayClose && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var id))
            {
                using var other = Process.GetProcessById(id);
                var (file, mine) = (other.MainModule!.FileVersionInfo, typeof(App).Assembly.GetName().Version!);
                var version = new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart);
                if (version < new Version(mine.Major, mine.Minor, mine.Build))
                {
                    var question = $"Feather {version} is still open, from {Path.GetDirectoryName(file.FileName)}.\n\nClose it and open Feather {mine.ToString(3)}? Anything the old one is still doing stops.";
                    if (MessageBox.Show(question, "Feather", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return await Pass(name, wish, mayClose: false);
                    if (await Task.Run(() => OtherCopy.Close(other))) return true;
                    MessageBox.Show($"Feather {version} didn't close. Right-click its icon by the clock, choose Quit, and open this one again.", "Feather", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
            }
            await using var writer = new StreamWriter(pipe);
            await writer.WriteLineAsync(wish);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It's just starting or just closing. Nothing more to do here.
        }
        return false;
    }

    private static bool IsFree(Mutex single)
    {
        try { return single.WaitOne(5000); }
        catch (AbandonedMutexException) { return true; } // The old one ended without letting go, and now it's ours.
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int process);

    // --- Colours ---

    private static Look _look;
    private static bool? _contrast = null;

    /// <summary>Light or dark, from the person's choice or else from Windows.</summary>
    public static bool IsLight => IsContrast ? SystemColors.WindowColor.R > 127 : _look switch { Look.Light => true, Look.Dark => false, _ => UsesLight() };
    public static bool IsContrast => _contrast ?? SystemParameters.HighContrast;
    public static bool TaskbarIsLight => UsesLight("SystemUsesLightTheme");

    public static void UseLook(Look look)
    {
        _look = look;
        ((App)Current).Recolour();
    }

    public static event Action? LookChanged;

    private void Recolour()
    {
        Resources.MergedDictionaries[0] = Colours();
        LookChanged?.Invoke();
    }

    private static (bool, bool, bool, Color, Color, Color) Seen() => (IsLight, IsContrast, TaskbarIsLight, SystemColors.WindowColor, SystemColors.WindowTextColor, SystemColors.HighlightColor);
    private (bool, bool, bool, Color, Color, Color) _seen = Seen();

    private void WindowsChanged()
    {
        Model?.TextSizeMayHaveChanged();
        // Windows also says so when the wallpaper or the clock changes, often several times in a row.
        if (_seen == Seen()) return;
        _seen = Seen();
        Recolour();
        if (MainWindow is { } open) UseIcon(open);
        _tray?.UseLook();
    }

    private static ResourceDictionary Colours() => IsContrast ? HighContrast() : Dictionary(IsLight ? "Day" : "Night");

    /// <summary>Windows' own contrast colours. They were chosen by the person, so Feather adds none of its own.</summary>
    private static ResourceDictionary HighContrast()
    {
        var (back, text) = (SystemColors.WindowColor, SystemColors.WindowTextColor);
        static Color Mix(Color a, Color b, double part) => Color.FromRgb((byte)(a.R + (b.R - a.R) * part), (byte)(a.G + (b.G - a.G) * part), (byte)(a.B + (b.B - a.B) * part));
        var colours = new ResourceDictionary();
        void Set(Color colour, params string[] names)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            foreach (var key in names) colours[key] = brush;
        }
        Set(back, "Bg", "Panel", "Card", "OnInk");
        Set(Mix(back, text, 0.22), "Hover");
        Set(text, "Ink", "Muted", "Line", "Mark", "MarkUp", "Good", "Caution", "Edge", "Rim");
        Set(SystemColors.HighlightColor, "Accent");
        Set(SystemColors.HighlightTextColor, "OnAccent");
        return colours;
    }

    private static ResourceDictionary Dictionary(string name) => new() { Source = new Uri($"/Feather;component/Theme/{name}.xaml", UriKind.Relative) };

    private static bool UsesLight(string what = "AppsUseLightTheme") =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", what, 1) is not 0;

    /// <summary>A black feather on a light taskbar, a white one on a dark taskbar.</summary>
    private static void UseIcon(Window window) => window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
        new Uri($"pack://application:,,,/Feather;component/Icons/{(TaskbarIsLight ? "Black" : "White")}.ico"));

    private static (int, int) ScreenSize() => (GetSystemMetrics(0), GetSystemMetrics(1));

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint process);
}
