#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Feather.Controls;
using Feather.Core;

namespace Feather;

/// <summary>Debug builds only. Checks that stand on their own, so they can run side by side: --part dock, flights or looks.</summary>
internal static partial class Probe
{
    private sealed record Kit(MainWindow Window, string Folder, string Root, List<string> Log)
    {
        public AppModel Model => App.Model;
        public void Check(string what, bool ok) => Note($"{(ok ? "ok  " : "FAIL")}  {what}");
        public void Note(string line)
        {
            Log.Add(line);
            File.WriteAllLines(Path.Combine(Folder, "probe.txt"), Log);
        }
        public async Task Shot(string name, int wait = 700)
        {
            await Task.Delay(wait);
            Save(Window, Path.Combine(Folder, name + ".png"));
        }
        public async Task<T> Asked<T>() where T : Sheet
        {
            await Until(() => Model.Sheet is T, 60);
            await Task.Delay(150);
            return Model.Sheet as T ?? throw new InvalidOperationException($"No {typeof(T).Name} came up. {Model.Sheet?.GetType().Name} {Model.Jobs.LastOrDefault()?.Text}");
        }
    }

    public static async Task RunPart(string part, MainWindow window, string folder)
    {
        Directory.CreateDirectory(folder);
        var kit = new Kit(window, folder, Path.GetDirectoryName(App.Model.DataFolder)!, []);
        try
        {
            while (!kit.Model.Loaded) await Task.Delay(50);
            await Until(() => kit.Model.Sheet is WelcomeSheet, 30);
            kit.Model.Sheet?.Result.TrySetResult(false);
            await Until(() => kit.Model.Sheet is null, 20);
            await Task.Delay(300);
            await (part switch { "dock" => TryDocking(kit), "flights" => TryFlights(kit), "mods" => TryMods(kit), "drop" => TryDropping(kit), "update" => TryUpdating(kit), "links" => TryLinks(kit), "design" => TrySettings(kit), "motion" => TryMotion(kit), "speed" => TrySpeed(kit), _ => TryLooks(kit) });
        }
        catch (Exception e)
        {
            kit.Note($"FAIL  {e}");
        }
        App.Quit();
    }

    // --- Other programs' windows inside this one ---

    private static async Task TryDocking(Kit kit)
    {
        var (model, studios) = (kit.Model, kit.Window.Studios);
        string StandIn(string name, string how)
        {
            var copy = Path.Combine(kit.Root, name, "Stand In");
            Directory.CreateDirectory(copy);
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)), true);
            File.WriteAllText(Path.Combine(copy, "stand-in.txt"), how);
            return Path.Combine(copy, "Feather.exe");
        }

        model.Screen = Screen.Studios;
        var row = model.StudioRows.First(s => s.Id == "inibuilds");
        model.Studio = row;
        kit.Check("a studio's app that isn't here says so", row is { IsFound: false, IsInside: false });
        await kit.Shot("dock-missing");
        var program = StandIn("first", "splash");
        await model.UseStudioProgram(row, program);
        kit.Check("choosing the program yourself is enough", row is { IsFound: true, Picture: not null });
        await kit.Shot("dock-found");

        await studios.Open(row);
        kit.Check("its start window shows inside Feather", await Until(() => row.IsInside && TitleOf(studios.DockOf(row)!.Guest) == "Stand-in start", 120));
        kit.Check("the main window takes over from it", await Until(() => row.IsInside && TitleOf(studios.DockOf(row)!.Guest) == "Stand-in", 120));
        var dock = studios.DockOf(row)!;
        var guest = dock.Guest;
        await Task.Delay(500);
        bool Fills() => GetWindowRect(guest, out var g) && GetWindowRect(dock.Handle, out var d) && Math.Abs(g.Left - d.Left) < 2 && Math.Abs(g.Right - d.Right) < 2 && Math.Abs(g.Bottom - d.Bottom) < 2 && g.Right - g.Left > 400;
        kit.Check("it fills its place", Fills());
        kit.Window.Width += 120;
        kit.Check("it grows with Feather", await Until(Fills));
        kit.Window.Width -= 120;
        await Task.Delay(400);
        WindowShot(kit.Window, Path.Combine(kit.Folder, "dock-inside.png"));
        kit.Check("its picture is really drawn there", Share(Path.Combine(kit.Folder, "dock-inside.png"), Colors.SteelBlue) > 0.3);

        var settings = model.Ask(new SettingsSheet(model));
        kit.Check("it makes way for a sheet", await Until(() => !IsWindowVisible(guest)));
        model.Sheet!.Result.TrySetResult(true);
        await settings;
        kit.Check("and comes back after it", await Until(() => IsWindowVisible(guest)));
        model.Screen = Screen.Tools;
        kit.Check("it hides with its page", await Until(() => !IsWindowVisible(guest)));
        model.Screen = Screen.Studios;
        kit.Check("and shows with its page", await Until(() => IsWindowVisible(guest)));

        var second = model.StudioRows.First(s => s.Id == "pmdg");
        await model.UseStudioProgram(second, StandIn("second", ""));
        model.Studio = second;
        await studios.Open(second);
        kit.Check("a second app gets its own place", await Until(() => second.IsInside && studios.DockOf(second)!.Guest != guest, 120) && !IsWindowVisible(guest));
        model.Studio = row;
        kit.Check("switching between them keeps both", await Until(() => IsWindowVisible(guest) && !IsWindowVisible(studios.DockOf(second)!.Guest)) && row.IsInside && studios.DockOf(second)!.HasGuest);

        Press(studios, "Give it its own window");
        kit.Check("it can have its own window again", await Until(() => GetParent(guest) == 0 && (GetStyle(guest, -16) & 0x00C00000) == 0x00C00000 && row is { IsInside: false, IsOpen: true }));
        kit.Check("with the size it had", GetWindowRect(guest, out var own) && own.Right - own.Left == 420 && own.Bottom - own.Top == 300);
        await kit.Shot("dock-own-window");
        await studios.Open(row);
        kit.Check("the same window comes back without starting it twice", await Until(() => row.IsInside) && dock.Guest == guest && Running(program) == 1);
        Press(studios, "Close it");
        kit.Check("closing it ends the program", await Until(() => Running(program) == 0, 100) && await Until(() => row is { IsInside: false, IsOpen: false }, 40));

        // Programs made with other toolkits. Both come with Windows, and only the ones started here are touched.
        foreach (var (what, file, arguments) in new (string, string, string)[]
        {
            ("an old Windows program", Path.Combine(Environment.SystemDirectory, "charmap.exe"), ""),
            ("a program built on a browser", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", $"--app=\"data:text/html,<body style=background:steelblue>\" --user-data-dir=\"{Path.Combine(kit.Root, "edge")}\" --window-position=-4000,60 --window-size=700,500 --no-first-run --no-default-browser-check"),
        })
        {
            if (!File.Exists(file)) { kit.Note($"      {what} isn't on this PC"); continue; }
            var shown = studios.DockOf(second)!;
            shown.Release();
            model.Studio = second;
            using var started = Process.Start(new ProcessStartInfo(file, arguments) { WindowStyle = ProcessWindowStyle.Minimized })!;
            nint window = 0;
            await Until(() => (window = WindowsOf(started.Id).FirstOrDefault()) != 0, 150);
            await Task.Delay(1500);
            var taken = window != 0 && shown.Take(window);
            shown.Visibility = Visibility.Visible;
            second.IsInside = taken;
            await Task.Delay(1500);
            WindowShot(kit.Window, Path.Combine(kit.Folder, $"dock-{Path.GetFileNameWithoutExtension(file)}.png"));
            kit.Check($"{what} can be held", taken && shown.HasGuest);
            shown.Release();
            kit.Check($"{what} gets its own window back", window != 0 && GetParent(window) == 0 && !started.HasExited);
            try { started.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        }

        // Left inside on purpose: the script looks whether it outlives Feather.
        await studios.Open(second);
        kit.Check("the second app is back inside", await Until(() => second.IsInside, 60));
    }

    private static void Press(DependencyObject inside, string label) => Descendants<Button>(inside).First(b => b.IsVisible && b.Content as string == label).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static int Running(string program) => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(program)).Count(p => { try { return Paths.Same(p.MainModule!.FileName, program); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return false; } });

    private static List<nint> WindowsOf(int process)
    {
        var found = new List<nint>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out int id);
            if (id == process && IsWindowVisible(window) && (GetStyle(window, -16) & 0x00C00000) == 0x00C00000) found.Add(window);
            return true;
        }, 0);
        return found;
    }

    private static string TitleOf(nint window)
    {
        var text = new char[200];
        return new string(text, 0, GetWindowText(window, text, text.Length));
    }

    /// <summary>How much of a picture has one colour.</summary>
    private static double Share(string file, Color colour)
    {
        using var stream = File.OpenRead(file);
        var picture = new FormatConvertedBitmap(BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgr32, null, 0);
        var bytes = new byte[picture.PixelWidth * picture.PixelHeight * 4];
        picture.CopyPixels(bytes, picture.PixelWidth * 4, 0);
        var hits = 0;
        for (var i = 0; i < bytes.Length; i += 4) if (Math.Abs(bytes[i] - colour.B) + Math.Abs(bytes[i + 1] - colour.G) + Math.Abs(bytes[i + 2] - colour.R) < 12) hits++;
        return hits * 4.0 / bytes.Length;
    }

    private delegate bool EachWindow(nint window, nint data);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumWindows(EachWindow each, nint data);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, [Out] char[] text, int size);
    [LibraryImport("user32.dll")] private static partial uint GetWindowThreadProcessId(nint window, out int process);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsWindowVisible(nint window);
    [LibraryImport("user32.dll")] private static partial nint GetParent(nint window);
    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static partial nint GetStyle(nint window, int index);

    // --- Presets, flights, crashes ---

    private static async Task TryFlights(Kit kit)
    {
        var model = kit.Model;
        List<string> On() => [.. model.Addons.Where(a => a.IsOn && !a.IsBroken).Select(a => a.Addon.Id).Order()];
        State Kept() => State.Load(Env.Under(kit.Root));

        model.QuickStart = false;
        kit.Check("quick start can be turned off, and that's kept", !Kept().QuickStart);
        model.QuickStart = true;

        var making = model.EditPreset(null);
        var sheet = await kit.Asked<PresetSheet>();
        (sheet.Name, sheet.GraphicsIndex) = ("Night freight", (int)PresetGraphics.Smoother);
        await kit.Shot("preset-new");
        sheet.Result.TrySetResult(true);
        await making;
        var made = model.Presets.First(p => p.Name == "Night freight");
        kit.Check($"a preset holds mods and graphics ({model.PresetTiles.First(t => t.Preset == made).Detail})", made.Graphics == PresetGraphics.Smoother && made.Addons.Count == On().Count && model.ActivePreset == made);

        var other = model.Presets.First(p => p.Name == "Bush flying");
        await model.Fly(other);
        kit.Check("flying with a preset switches to it first", model.Launches == 1 && model.ActivePreset == other && On().Count == 6);
        await model.Fly(made);
        kit.Check("and sets its graphics", model.Launches == 2 && model.ActivePreset == made && model.ChangeCount == 0 && model.GoalIndex == (int)Goal.Smoother);

        var editing = model.EditPreset(made);
        sheet = await kit.Asked<PresetSheet>();
        await kit.Shot("preset-change");
        sheet.Wants = PresetWish.Shortcut;
        sheet.Result.TrySetResult(false);
        await editing;
        kit.Check("a preset can go on the desktop", Directory.EnumerateFiles(Env.Under(kit.Root).Home, "Fly Night freight.lnk").Any());

        // One flight without mods.
        var before = On();
        await model.FlyWithoutMods();
        kit.Check("one flight without mods turns them all off", model.Launches == 3 && On().Count == 0);
        model.FindCrashes = _ => [];
        model.Pipe = Environment.GetCommandLineArgs().SkipWhile(a => a != "--pipe").Skip(1).First();
        model.Screen = Screen.Fly;
        model.SimSeen(false);
        model.SimSeen(true);
        kit.Check("the home screen shows the flight", await Until(() => model.Live is { IsLinked: true, Aircraft: "Cessna 172 Skyhawk" }, 100));
        await Until(() => model.Live.Frames == "45 fps" && model.Live.Steady.Length > 0, 60);
        await Task.Delay(2500);
        await kit.Shot("live");
        kit.Note($"      live: {model.Live.Aircraft}, {model.Live.Frames}, {model.Live.Steady}, {model.Live.Miles}, {model.Live.Time}");
        kit.Check("frames are counted", model.Live.Frames == "45 fps");
        model.SimSeen(false);
        kit.Check("the mods come back after it", await Until(() => On().SequenceEqual(before)));
        kit.Check($"the flight is on the list ({model.Flights.FirstOrDefault()?.Name}, {model.Flights.FirstOrDefault()?.Details})", await Until(() => model.Flights.FirstOrDefault() is { Name: "Cessna 172 Skyhawk", Crashed: false }));
        kit.Note($"      graphics page: {model.FramesText}");

        // A crash, and the search for what caused it.
        var culprit = "tailwind-airport-kjfk";
        if (!On().Contains(culprit)) culprit = On()[3];
        model.FindCrashes = since => [new Crash(DateTime.UtcNow, "WASM.dll", false)];
        model.SimSeen(true);
        await Task.Delay(300);
        model.SimSeen(false);
        kit.Check("a crash is noticed", await Until(() => model.Notice?.Title.StartsWith("The sim crashed today") == true));
        await kit.Shot("crash-notice");
        _ = model.Notice!.First!.Run();
        var crash = await kit.Asked<CrashSheet>();
        await kit.Shot("crash");
        crash.Result.TrySetResult(true);
        kit.Check("the search starts with about half the mods", await Until(() => model.Notice?.Title.StartsWith("Looking") == true && On().Count > 0 && On().Count < before.Count));
        await kit.Shot("crash-search");
        var starts = 0;
        while (model.Notice?.Title.StartsWith("Looking") == true && model.Sheet is null && starts++ < 12)
        {
            var (title, text, crashes) = (model.Notice.Title, model.Notice.Text, On().Contains(culprit));
            _ = (crashes ? model.Notice.First : model.Notice.Second)!.Run();
            await Until(() => model.Sheet is not null || model.Notice?.Text != text || model.Notice?.Title != title, 60);
        }
        var found = await kit.Asked<ConfirmSheet>();
        await kit.Shot("crash-found");
        var name = model.Addons.First(a => a.Addon.Id == culprit).Title;
        kit.Check($"it names the right mod after {starts} starts", found.Title.EndsWith(name));
        found.Result.TrySetResult(false);
        kit.Check("only that one stays off", On().SequenceEqual(before.Where(id => id != culprit)));

        // Everything in one file, and back.
        var file = Path.Combine(kit.Root, "backup.feather");
        await model.SaveBackup(file);
        var presets = model.Presets.Count;
        var deleting = model.DeletePreset(model.PresetNamed("Night freight")!);
        (await kit.Asked<ConfirmSheet>()).Result.TrySetResult(true);
        await deleting;
        var gone = model.Addons.First(a => a.Addon.Place == Place.Library && a.Title.Length > 0 && !a.IsBroken);
        await model.Remove([gone]);
        var restoring = model.RestoreBackup(file);
        var restore = await kit.Asked<RestoreSheet>();
        await kit.Shot("restore");
        restore.Result.TrySetResult(true);
        await restoring;
        kit.Check("a backup brings presets back", model.Presets.Count == presets && model.PresetNamed("Night freight") is { Graphics: PresetGraphics.Smoother });
        var missing = await kit.Asked<MissingSheet>();
        kit.Check("and lists the mods to get again", missing.Items.Any(i => i.Title == gone.Title));
        await kit.Shot("restore-missing");
        missing.Result.TrySetResult(true);
        kit.Check("nothing failed on the way", model.Jobs.All(j => j.State != JobState.Failed));
    }

    // --- Changing several mods, going back, updates ---

    private static async Task TryMods(Kit kit)
    {
        var (model, library) = (kit.Model, kit.Window.Library);
        model.Screen = Screen.Library;
        await Task.Delay(400);
        List<string> On() => [.. model.Addons.Where(a => a.IsOn && !a.IsBroken).Select(a => a.Addon.Id).Order()];
        var at = On();

        var dressed = model.Addons.First(a => a.Liveries.Count > 1);
        kit.Check("liveries are tucked under their aircraft", dressed.Liveries.All(l => l.IsTucked) && !model.AddonView.Cast<AddonRow>().Any(a => a.IsTucked));
        model.Selected = dressed;
        await kit.Shot("liveries");
        var livery = dressed.Liveries[0];
        var was = livery.IsOn;
        livery.IsOn = !was;
        kit.Check("a livery switches from there", await Until(() => livery.IsOn == !was));
        await Task.Delay(400);
        kit.Check("one undo takes it back", model.HasUndo);
        await model.GoBack();
        kit.Check("the livery is back as it was", model.Addons.First(a => a.Addon.Id == livery.Addon.Id).IsOn == was);

        Press(library, "Select");
        await Task.Delay(200);
        library.Items.SelectedItems.Clear();
        foreach (var item in model.AddonView.Cast<AddonRow>().Where(a => a.Addon.Place == Place.Library && a.IsOn && !a.IsBroken).Take(3).ToList()) library.Items.SelectedItems.Add(item);
        kit.Check("three mods can be chosen", model.Chosen.Count == 3 && library.Several.IsVisible && !library.Detail.IsVisible);
        await kit.Shot("several");
        var three = model.Chosen.Select(c => c.Addon.Id).ToList();
        await model.SwitchChosen(false);
        kit.Check("they switch off together", !three.Any(id => On().Contains(id)));
        await model.GoBack();
        kit.Check("one undo turns them all on again", three.All(id => On().Contains(id)));
        library.Items.SelectedItems.Clear();
        foreach (var item in model.AddonView.Cast<AddonRow>().Where(a => three.Contains(a.Addon.Id)).ToList()) library.Items.SelectedItems.Add(item);
        var preset = model.Presets.First(p => p.Name == "Bush flying");
        model.AddChosenTo(preset);
        kit.Check("they can go into a preset", three.All(id => preset.Addons.Contains(id)));
        await model.MoveChosen(AddonKind.Other);
        kit.Check("they can move to another category", three.All(id => model.Addons.First(a => a.Addon.Id == id) is { Addon.Kind: AddonKind.Other } a && Path.GetFileName(Path.GetDirectoryName(a.Addon.Path)) == "Extras"));
        var count = model.Addons.Count;
        await model.Remove([.. model.Addons.Where(a => three.Contains(a.Addon.Id))]);
        kit.Check("they can be removed together", model.Addons.Count == count - 3 && model.Jobs[^1] is { ActionLabel: "Undo" });
        await kit.Shot("removed");
        await model.GoBack();
        kit.Check("and put back, switched on as before", model.Addons.Count == count && On().SequenceEqual(at));
        Press(library, "Done");
        kit.Check("the list goes back to picking one", library.Items.SelectionMode == SelectionMode.Extended && !model.IsChoosing);

        // Newer versions, from a release list kept as if looked up earlier.
        Directory.CreateDirectory(Path.Combine(model.DataFolder, "releases"));
        var two = model.Addons.Where(a => a.Addon.Place == Place.Library && !a.IsBroken && a.Liveries.Count == 0 && !a.IsTucked).Take(2).ToList();
        foreach (var (mod, n) in two.Select((m, n) => (m, n)))
        {
            await File.WriteAllTextAsync(Path.Combine(model.DataFolder, "releases", $"test-mods{n}.json"), $$"""
                {"tag_name":"v9.{{n}}","published_at":"2026-12-20T00:00:00Z","body":"## What's new\n- Sharper textures on the ramp\n- Fixes missing jetways at two gates","assets":[{"name":"pack-9.zip","browser_download_url":"https://github.com/test/mods{{n}}/releases/download/v9/pack-9.zip","size":52428800,"digest":"sha256:ab"}]}
                """);
            model.Choose(mod, c => c.Page = $"https://github.com/test/mods{n}");
        }
        await model.CheckUpdates();
        kit.Check($"newer versions are counted ({model.UpdateLabel})", model.UpdateCount == 2);
        await kit.Shot("updates-button");
        var updating = model.UpdateAll();
        var updates = await kit.Asked<UpdateSheet>();
        kit.Check("each one says what's new", updates.Items.All(i => i.News.Contains("Sharper textures")));
        await kit.Shot("updates");
        updates.Result.TrySetResult(false);
        await updating;

        // A newer copy of a mod, then back to the one before.
        await model.Install(Path.Combine(kit.Root, "one.zip"));
        var one = model.Addons.First(a => a.Addon.Id == "test-one");
        var newer = Path.Combine(kit.Root, "newer", "test-one");
        Directory.CreateDirectory(Path.GetDirectoryName(newer)!);
        foreach (var from in Directory.EnumerateFiles(one.Addon.Path, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(newer, Path.GetRelativePath(one.Addon.Path, from));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to);
        }
        var manifest = Path.Combine(newer, "manifest.json");
        await File.WriteAllTextAsync(manifest, (await File.ReadAllTextAsync(manifest)).Replace("\"1.0\"", "\"2.0\""));
        await model.Install(Path.GetDirectoryName(newer)!);
        one = model.Addons.First(a => a.Addon.Id == "test-one");
        model.Selected = null;
        model.Selected = one;
        kit.Check("the version before an update is kept", one.Addon.Version == "2.0" && await Until(() => one.Previous == "1.0"));
        await kit.Shot("roll-back");
        await model.RollBack(one);
        kit.Check("and comes back", model.Addons.First(a => a.Addon.Id == "test-one").Addon.Version == "1.0");

        if (model.Bought.Count > 0)
        {
            model.Kind = model.Kinds[^1];
            await kit.Shot("marketplace");
            kit.Check("Marketplace mods show, without a switch", model.ShowsBought && model.Bought.All(b => !b.CanSwitch));
        }
        else kit.Note("      no Marketplace mods in the sample");
        kit.Check($"nothing failed on the way ({model.Jobs.FirstOrDefault(j => j.State == JobState.Failed)?.Text})", model.Jobs.All(j => j.State != JobState.Failed));
    }

    // --- Larger text, small windows, high contrast ---

    private static async Task TryLooks(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        await Until(() => model.HomePicks.Count > 0, 30);
        kit.Note($"      text {model.TextScale:0.##} times, drawn {window.Zoom:0.##} times, contrast {App.IsContrast}");
        if (App.IsContrast)
        {
            Color Of(string key) => ((SolidColorBrush)Application.Current.Resources[key]).Color;
            foreach (var (words, on) in new[] { ("Ink", "Bg"), ("Muted", "Bg"), ("Ink", "Panel"), ("OnAccent", "Accent"), ("Caution", "Bg"), ("Good", "Bg") })
                kit.Check($"{words} on {on} is easy to read ({Wash.Contrast(Of(words), Of(on)):0.0})", Wash.Contrast(Of(words), Of(on)) >= 4.5);
        }
        else
        {
            var (ink, muted) = (((SolidColorBrush)Application.Current.Resources["Ink"]).Color, ((SolidColorBrush)Application.Current.Resources["Muted"]).Color);
            var card = ((SolidColorBrush)Application.Current.Resources["Card"]).Color;
            var worst = double.MaxValue;
            foreach (var picture in new[] { Colors.White, Colors.Black, Colors.Yellow, Colors.Red, Colors.Blue, Colors.Lime, Colors.Cyan, Colors.Orange }.Select(Flat).Concat(model.Addons.Select(a => a.Picture).OfType<BitmapSource>()).Concat(model.HomePicks.Select(p => p.Picture).OfType<BitmapSource>()))
            {
                var soft = Wash.Soften(picture, !App.IsLight);
                var bytes = new byte[soft.PixelWidth * soft.PixelHeight * 4];
                soft.CopyPixels(bytes, soft.PixelWidth * 4, 0);
                for (var i = 0; i < bytes.Length; i += 4)
                {
                    byte Under(byte below, byte above) => (byte)(below + (above - below) * card.A / 255);
                    var plain = Color.FromRgb(bytes[i + 2], bytes[i + 1], bytes[i]);
                    var carded = Color.FromRgb(Under(plain.R, card.R), Under(plain.G, card.G), Under(plain.B, card.B));
                    worst = Math.Min(worst, Math.Min(Wash.Contrast(muted, plain), Wash.Contrast(muted, carded)));
                }
            }
            kit.Check($"grey text stays readable on any picture's colours ({worst:0.0})", worst >= 4.5);
        }

        async Task Walk(string size)
        {
            foreach (var screen in new[] { Screen.Fly, Screen.Library, Screen.Browse, Screen.Studios, Screen.Tune, Screen.Clean, Screen.Tools })
            {
                model.Screen = screen;
                if (screen == Screen.Library) model.Selected = model.Addons.FirstOrDefault(a => a.HasProblem) ?? model.Addons.FirstOrDefault();
                await kit.Shot($"{size}-{screen.ToString().ToLowerInvariant()}", 800);
                if (screen == Screen.Fly)
                {
                    var gaps = CheckGaps(window);
                    kit.Check($"{size} the spaces between the checks are even ({string.Join(", ", gaps.Select(g => $"{g:0.#}"))})", gaps.Count == model.Checks.Length && gaps.Max() - gaps.Min() < 1.5 && gaps.Min() > 20);
                }
                var cut = Cut(window);
                kit.Check($"{size} {screen}: nothing is cut off{(cut.Count > 0 ? " but " + string.Join(", ", cut.Take(6)) : "")}", cut.Count == 0);
            }
            var settings = model.Ask(new SettingsSheet(model));
            await kit.Shot($"{size}-settings", 500);
            var sheet = Descendants<FrameworkElement>(window.SheetCard).Where(e => e is ButtonBase or TextBlock && e.IsVisible).Select(e => e.TranslatePoint(new Point(0, e.ActualHeight), window).Y).DefaultIfEmpty().Max();
            kit.Check($"{size} settings fit the window", sheet < window.ActualHeight && window.SheetCard.TranslatePoint(new Point(), window).Y >= 0);
            model.Sheet!.Result.TrySetResult(true);
            await settings;
        }
        await Walk("normal");
        (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
        await Task.Delay(300);
        await Walk("small");
    }

    private static BitmapSource Flat(Color c) => BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr32, null, Enumerable.Repeat(new byte[] { c.B, c.G, c.R, 255 }, 4).SelectMany(b => b).ToArray(), 8);

    /// <summary>The space you see before each check on Home: from the end of the words before it to its sign.</summary>
    private static List<double> CheckGaps(MainWindow window)
    {
        var gaps = new List<double>();
        var page = Descendants<Pages.FlyPage>(window).First();
        var headline = Descendants<TextBlock>(page).First(t => t.IsVisible && t.Text == App.Model.Headline);
        var end = headline.TranslatePoint(new Point(headline.DesiredSize.Width, 0), window.Stage).X;
        foreach (var check in Descendants<Button>(page.CheckList))
        {
            gaps.Add(Descendants<System.Windows.Shapes.Ellipse>(check).First().TranslatePoint(new Point(), window.Stage).X - end);
            var words = Descendants<StackPanel>(check).First();
            end = words.TranslatePoint(new Point(words.Children.OfType<TextBlock>().Max(t => t.DesiredSize.Width), 0), window.Stage).X;
        }
        return gaps;
    }

    /// <summary>Buttons and words that got less room than they need, or hang over the side of the window.</summary>
    private static List<string> Cut(MainWindow window)
    {
        var found = new List<string>();
        foreach (var part in Descendants<FrameworkElement>(window.Stage).Where(e => e.IsVisible && e.ActualWidth > 0 && e is TextBlock or ButtonBase or TextBox or ComboBox or ListBoxItem))
        {
            var name = part switch { TextBlock t => t.Text, ContentControl { Content: string s } => s, _ => part.GetType().Name };
            if (part is TextBlock { TextTrimming: not TextTrimming.None }) continue;
            var left = part.TranslatePoint(new Point(), window.Stage).X;
            if (left < -1 || left + part.ActualWidth > window.Stage.ActualWidth + 1) found.Add($"\"{name}\" over the side");
            else if (LayoutInformation.GetLayoutClip(part) is { } clip && (clip.Bounds.Width < part.ActualWidth - 1 || clip.Bounds.Height < part.ActualHeight - 1)) found.Add($"\"{name}\"");
        }
        return [.. found.Distinct()];
    }
}
#endif
