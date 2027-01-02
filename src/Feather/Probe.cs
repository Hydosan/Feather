#if DEBUG
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Feather.Core;
using Microsoft.Web.WebView2.Core;

namespace Feather;

/// <summary>
/// Debug builds only. Drives the real window through every screen, on throwaway files made by the tests project,
/// saves pictures, and writes what it checked to probe.txt.
/// </summary>
internal static partial class Probe
{
    public static async Task Run(MainWindow window, string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new List<string>();
        var model = App.Model;
        var root = Path.GetDirectoryName(model.DataFolder)!;
        void Check(string what, bool ok)
        {
            log.Add($"{(ok ? "ok  " : "FAIL")}  {what}");
            File.WriteAllLines(Path.Combine(folder, "probe.txt"), log); // Kept as it goes, so a crash shows where it was.
        }
        async Task Shot(string name, int wait = 700)
        {
            await Task.Delay(wait);
            Save(window, Path.Combine(folder, name + ".png"));
        }

        // Each part sits on the panel's middle line, and the whole message is as far from the top as from the bottom.
        void CheckMiddle(string what, FrameworkElement message, FrameworkElement? inside = null)
        {
            var frame = (FrameworkElement)window.Content;
            inside ??= window.Host;
            var panel = new Rect(inside.TranslatePoint(new Point(), frame), inside.RenderSize);
            var box = new Rect(message.TranslatePoint(new Point(), frame), message.RenderSize);
            double X(Rect of) => of.X + of.Width / 2;
            var parts = ((Panel)message).Children.Cast<FrameworkElement>().Where(c => c.IsVisible).Select(c => new Rect(c.TranslatePoint(new Point(), frame), c.RenderSize)).ToList();
            var off = parts.Append(box).Max(part => Math.Abs(X(part) - X(panel)));
            var down = box.Y + box.Height / 2 - (panel.Y + panel.Height / 2);
            Check($"{what} is in the middle (off by {off:0.#} across, {down:0.#} down)", message.IsVisible && parts.Count >= 2 && off <= 1 && Math.Abs(down) <= 1);
        }

        async Task Finish()
        {
            await File.WriteAllLinesAsync(Path.Combine(folder, "probe.txt"), log);
            App.Quit();
        }

        async Task TryBrowser()
        {
            model.Screen = Screen.Browse;
            await Until(() => !model.LoadingPicks, 300);
            Check("Get mods opens on the recommended page, without starting the browser", window.Browse.ShowsPicks && window.Browse.View is null);
            Check($"every essential is there, {model.Essentials.Count(r => r.CanInstall)} of {model.Essentials.Count} with an Install button", model.Essentials.Count == Picks.Essentials.Length && model.Essentials.Count(r => r.CanInstall) >= 5);
            Check($"the live list has {model.LivePicks.Count} entries, {model.LivePicks.Count(r => r.Pick.Installs)} that install. {model.PicksProblem}", model.LivePicks.Count >= 5 || model.PicksProblem is { Length: > 0 });
            log.AddRange(model.LivePicks.Select(r => $"      {(r.Pick.Installs ? "installs" : "page    ")} {r.Pick.Repo}: {r.Pick.Note}"));
            await Until(() => model.Essentials.Count(r => r.Picture is not null) >= 6 && model.LivePicks.All(r => r.Picture is not null), 100);
            log.Add($"      pictures: {model.Essentials.Count(r => r.Picture is not null)} of {model.Essentials.Count}, {model.LivePicks.Count(r => r.Picture is not null)} of {model.LivePicks.Count}");
            await Shot("12-recommended", 300);
            window.Browse.Picks.ScrollToEnd();
            await Shot("12-recommended-end", 300);

            var url = Environment.GetCommandLineArgs().SkipWhile(a => a != "--web").Skip(1).First();
            await window.Browse.Open(url);
            await Task.Delay(8000);
            if (window.Browse.View?.CoreWebView2 is not { } web)
            {
                Check("the browser started", false);
                return;
            }
            log.Add($"      browser: {web.Source} \"{web.DocumentTitle}\"");
            Check($"the browser opened {url}", web.Source.StartsWith(url));
            Check($"ads are blocked there ({window.Browse.ShieldText.Text})", window.Browse.ShieldText.Text.EndsWith("blocked"));
            await web.ExecuteScriptAsync("scrollTo({top:700,behavior:'smooth'})");
            await Task.Delay(900);
            Check("the page has no bounce at its ends", await web.ExecuteScriptAsync("getComputedStyle(document.documentElement).overscrollBehaviorY") == "\"none\"");
            WindowShot(window, Path.Combine(folder, "12-browse.png"));
            var worst = 0.0;
            foreach (var from in new[] { Screen.Library, Screen.Tools, Screen.Fly })
            {
                model.Screen = from;
                await Task.Delay(350);
                model.Screen = Screen.Browse;
                for (var n = 0; n < 6; n++) { await Task.Delay(80); worst = Math.Max(worst, Math.Abs(Drift(window))); }
            }
            Check($"the page stays in place after coming back (off by {worst:0} px)", worst == 0);
            Check("coming back keeps the open page", !window.Browse.ShowsPicks && window.Browse.View?.CoreWebView2 == web);
            await TryDownloads(window, root, folder, Check);
        }

        // The grid must stay quick and correct however many mods there are.
        async Task TryBigLibrary()
        {
            var list = Descendants<ListBox>(window).Single(l => l.Items.Count == model.Addons.Count && l.IsVisible);
            int Built() => Descendants<ListBoxItem>(list).Count();
            Check($"only tiles near the view are built ({Built()} of {model.Addons.Count})", Built() is > 0 and < 60);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            list.ScrollIntoView(list.Items[^1]);
            await Shot("3-library-end");
            Check("the last mod can be reached", list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count - 1) is ListBoxItem);
            Check($"still few tiles after a long scroll ({Built()})", Built() < 60);
            model.Search = "0042";
            await Task.Delay(500);
            Check("searching narrows the grid", list.Items.Count == 1 && Built() == 1);
            model.Search = "";
            await Task.Delay(500);
            Check("clearing the search brings them back", list.Items.Count == model.Addons.Count && Built() is > 10 and < 60);
            model.Selected = (AddonRow)list.Items[700];
            await Shot("4-library-middle");
            Check("the chosen mod is in view", InView(700));
            bool InView(int index) => list.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item && item.TranslatePoint(new Point(), list) is { Y: >= -1 } at && at.Y + item.ActualHeight <= list.ActualHeight + 1;
            (window.Width, window.Height) = (1120, 700);
            await Shot("5-library-small");
            Check("a smaller window keeps its place", InView(700));
            (window.Width, window.Height) = (1320, 860);
            await Task.Delay(300);
            Check("a larger window keeps its place", InView(700));

            var tile = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(700);
            int Next(System.Windows.Input.FocusNavigationDirection way) => tile.PredictFocus(way) is ListBoxItem next ? list.ItemContainerGenerator.IndexFromContainer(next) : -1;
            Check("arrow keys reach the tiles around it", (Next(System.Windows.Input.FocusNavigationDirection.Down), Next(System.Windows.Input.FocusNavigationDirection.Up)) is var (down, up) && down - 700 == 700 - up && down >= 702);

            // Jump without the animation, and lay out each stop before looking at it.
            var scroll = Descendants<ScrollViewer>(list).First();
            var wrong = 0;
            clock.Restart();
            for (var i = 0; i < 60; i++)
            {
                var to = scroll.ScrollableHeight * (i * 37 % 60) / 59;
                scroll.ScrollToVerticalOffset(to);
                window.UpdateLayout();
                var tiles = Descendants<ListBoxItem>(list).ToList();
                var shown = tiles.Count(t => t.TranslatePoint(new Point(), list) is var at && at.Y < list.ActualHeight && at.Y + t.ActualHeight > 0);
                if (Math.Abs(scroll.VerticalOffset - to) > 1 || shown < 4 || tiles.Select(t => t.DataContext).Distinct().Count() != tiles.Count) wrong++;
            }
            Check($"60 jumps land where they should, with no gaps or repeats ({clock.ElapsedMilliseconds / 60.0:0} ms each)", wrong == 0 && clock.ElapsedMilliseconds < 3000);
        }

        try
        {
            Check("the main window opens with everything loaded", model.Loaded);
            while (!model.Loaded) await Task.Delay(50);
            await Task.Delay(500);
            log.Add($"      startup: {string.Join(", ", Steps.Select(s => $"{s.Text} {s.Value:0.00} at {s.Ms} ms"))}");
            Check("the startup bar fills from start to end", Steps.Count >= 4 && Steps[^1].Value == 1 && Steps.Zip(Steps.Skip(1)).All(p => p.Second.Value > p.First.Value));
            Check("the main window waited for it", !_mainCameEarly);
            Check("the startup window is gone", !Application.Current.Windows.OfType<SplashWindow>().Any() && Application.Current.MainWindow == window);
            await Until(() => model.Sheet is not null, 20);
            Check("the setup shows on the first start", model.Sheet is WelcomeSheet && model.NeedsSetup);
            await Shot("0-welcome", 400);
            var list = Descendants<Pages.Options>(window).Single();
            Check("every setting is in reach", Descendants<ScrollViewer>(window.SheetCard).First().ScrollableHeight < 1 && list.ActualHeight > 300);
            var madeBefore = Directory.Exists(Path.Combine(model.LibraryPath, "Tools")); // The person may have set up Feather already.
            var skips = !model.HasSim || model.Addons.Count == 0;
            model.Sheet!.Result.TrySetResult(!skips);
            await Until(() => !model.NeedsSetup);
            await Task.Delay(400);
            if (skips) Check("skipping makes nothing", !model.NeedsSetup && madeBefore == Directory.Exists(Path.Combine(model.LibraryPath, "Tools")));
            else Check("finishing makes the sorted folders", new[] { "Aircraft", "Airports", "Scenery", "Liveries", "Extras", "Tools" }.All(n => Directory.Exists(Path.Combine(model.LibraryPath, n))));
            if (!model.HasSim)
            {
                // On a PC without the sim this is all there is to see, so check just that.
                await Shot("0-no-sim");
                CheckMiddle("the home message", Descendants<Pages.NoSim>(window).Single(n => n.IsVisible).Message);
                model.Screen = Screen.Library;
                await Shot("0-library");
                if (model.Addons.Count > 0) Check("mods that were already collected still show", window.Library.Items.IsVisible && model.Addons.All(a => !a.CanSwitch) && model.PresetTiles.Count == 0);
                else
                {
                    CheckMiddle("the library message", Descendants<Pages.NoSim>(window).Single(n => n.IsVisible).Message);
                    Check("nothing is made up when there is no sim", model.PresetTiles.Count == 0);
                }
                model.Screen = Screen.Clean;
                await Shot("0-clean", 1500);
                model.Screen = Screen.Tools;
                await Shot("0-tools", 5000);
                Check("tools have pictures", model.ToolRows.Count(t => t.Picture is not null) >= 7);
                if (Environment.GetCommandLineArgs().Contains("--root"))
                {
                    await model.Install(Path.Combine(root, "one.zip"));
                    model.Screen = Screen.Library;
                    await Shot("0-library-collected");
                    Check($"mods can be collected without the sim ({model.Jobs.LastOrDefault()?.Text})", model.Addons.FirstOrDefault(a => a.Addon.Id == "test-one") is { IsOn: false, CanSwitch: false, Addon.Place: Place.Library });
                    // A sim in an unusual place: its Community folder is enough for the mods.
                    await model.UseCommunity(root);
                    Check($"a folder without a Community folder is turned down ({model.Jobs.LastOrDefault()?.Text})", !model.HasSim && model.Jobs.LastOrDefault()?.State == JobState.Failed);
                    var community = Directory.EnumerateDirectories(root, "Community", SearchOption.AllDirectories).First();
                    await model.UseCommunity(community);
                    var one = model.Addons.FirstOrDefault(a => a.Addon.Id == "test-one");
                    Check($"the chosen Community folder is used ({model.Jobs.LastOrDefault()?.Text})", model.HasSim && !model.HasSettings && Paths.Same(model.CommunityPath, community) && one is { CanSwitch: true, IsOn: false });
                    if (one is not null) one.IsOn = true;
                    await Until(() => Junction.Is(Path.Combine(community, "test-one")));
                    Check("and a mod goes on in it", Junction.Is(Path.Combine(community, "test-one")));
                    model.Screen = Screen.Tune;
                    await Shot("0-no-settings", 400);
                    CheckMiddle("the message about the sim's settings", Descendants<Pages.NoSim>(window).Single(n => n.IsVisible).Message);
                    Check($"Home says so too ({model.Headline}: {model.Checks[1].Text})", !model.Checks[1].IsDone);
                    model.Screen = Screen.Fly;
                    await Shot("0-home-no-settings", 900);
                }
                await Finish();
                return;
            }
            if (model.Addons.Count is 0 or > 500)
            {
                await Shot("1-home");
                Check("with no presets, home offers the next step", model.PresetTiles is [{ Kind: TileKind.Browse }, { Kind: TileKind.Save }] or [{ Kind: TileKind.Save }]);
                foreach (var words in Descendants<StackPanel>(window.Fly).Where(p => p.Name == "Blank" && p.IsVisible).ToList())
                    CheckMiddle("the tile's feather and words", words, (FrameworkElement)VisualTreeHelper.GetParent(words));
                model.Screen = Screen.Library;
                await Shot("2-library");
                if (model.Addons.Count == 0) CheckMiddle("the empty library's message", window.Library.Empty);
                if (model.Addons.Count > 500) await TryBigLibrary();
                await Finish();
                return;
            }
            if (Environment.GetCommandLineArgs().Contains("--web"))
            {
                await TryBrowser();
                await Finish();
                return;
            }
            await Shot("1-home", 1200);
            Check("three checks need work at first", model.Fixable.All(f => f));
            Check("each preset has a picture tile", model.PresetTiles.Count(t => t.IsPreset && t.HasCover) == model.Presets.Count);

            model.Screen = Screen.Library;
            await Shot("2-library");
            model.Selected = model.Addons.First(a => a.Addon.Id == "tailwind-airport-kjfk");
            await Shot("3-library-detail");

            var row = model.Addons.First(a => a.Addon.Id == "alpine-airport-lowi");
            row.IsOn = false;
            await Until(() => !row.IsOn && !Path.Exists(Path.Combine(model.CommunityPath, row.Addon.Id)));
            Check("switching off removes the link", !Path.Exists(Path.Combine(model.CommunityPath, row.Addon.Id)) && !row.IsOn);
            row.IsOn = true;
            await Until(() => row.IsOn && Junction.Is(Path.Combine(model.CommunityPath, row.Addon.Id)));
            Check("switching on links it again", Junction.Is(Path.Combine(model.CommunityPath, row.Addon.Id)) && row.IsOn);

            var resident = model.Addons.First(a => a.Addon.Id == "skyline-landmarks-lisbon");
            resident.IsOn = false;
            await Until(() => resident.Addon.Place == Place.Library);
            Check("a real Community folder moves and keeps its row", model.Addons.Contains(resident) && resident.Addon.Place == Place.Library);

            await model.Check(row);
            Check("check files reports healthy", row.CheckResult!.StartsWith("All files"));

            model.ActivePreset = model.Presets.First(p => p.Name == "Bush flying");
            await Until(() => model.Addons.Count(a => a.IsOn && !a.CanFix) == 6);
            Check("a preset switches mods", model.Addons.Count(a => a.IsOn && !a.CanFix) == 6);
            model.ActivePreset = model.Presets.First(p => p.Name == "Everything");
            await Until(() => model.ActivePreset?.Name == "Everything" && model.Addons.Count(a => a.IsOn && !a.CanFix) > 6);

            // Changes that overlap: a preset chosen while a mod is still moving.
            resident = model.Addons.First(a => a.Addon.Id == "skyline-landmarks-lisbon");
            resident.IsOn = false;
            model.ActivePreset = model.Presets.First(p => p.Name == "Bush flying");
            Check("a preset chosen during another change still works", await Until(() => model.ActivePreset?.Name == "Bush flying" && model.Addons.Count(a => a.IsOn && !a.CanFix) == 6) && model.Jobs.All(j => j.State != JobState.Failed));
            model.ActivePreset = model.Presets.First(p => p.Name == "Everything");
            await Until(() => model.ActivePreset?.Name == "Everything" && model.Addons.Count(a => a.IsOn && !a.CanFix) > 6);

            var chosen = model.Addons.First(a => a.Addon.Thumb is null);
            await model.SetPicture(chosen, Path.Combine(root, "chosen.png"));
            await Until(() => chosen.Picture is not null, 30);
            Check("a chosen picture is shown", chosen.Picture is not null && chosen.HasOwnPicture);
            await model.SetPicture(chosen, null);
            Check("resetting it brings the feather back", chosen.Picture is null && !chosen.HasOwnPicture);

            var install = model.Install(Path.Combine(root, "two.zip"));
            while (model.Sheet is null) await Task.Delay(50);
            await Shot("4-pick");
            Check("only one of two variants is ticked", ((InstallSheet)model.Sheet).Items.Count(i => i.Chosen) == 1);
            model.Sheet.Result.TrySetResult(true);
            await install;
            Check("the archive was installed and turned on", model.Addons.Any(a => a.Addon.Id == "test-two" && a.IsOn));
            await Shot("5-installed");

            model.Screen = Screen.Library;
            var liked = model.Addons.First(a => a.Addon.Id == "openjet-aircraft-a21n");
            liked.IsFavourite = true;
            model.Filter = model.Filters[3];
            Check("favourites can be shown alone", model.AddonView.Cast<AddonRow>().SequenceEqual([liked]));
            model.Filter = model.Filters[0];
            model.Kind = model.Kinds[1];
            Check("categories narrow the library", model.AddonView.Cast<AddonRow>().All(a => a.Addon.Kind == AddonKind.Aircraft) && model.Kind.Count == model.AddonView.Cast<object>().Count());
            await Shot("5b-aircraft");
            model.Kind = model.Kinds[0];
            model.SortIndex = 2;
            var sizes = model.AddonView.Cast<AddonRow>().Select(a => a.Addon.Size).ToList();
            Check("the largest mods can come first", sizes.SequenceEqual(sizes.OrderDescending()));
            model.SortIndex = 0;

            var test = model.Addons.First(a => a.Addon.Id == "test-two");
            var was = test.Addon.Path;
            await File.WriteAllTextAsync(Path.Combine(was, "options.ini"), "quality=1");
            model.Selected = test;
            var saving = model.Configure(test);
            await Until(() => model.Sheet is ModSheet);
            var sheet = (ModSheet)model.Sheet!;
            sheet.Name = "My own name";
            sheet.Kind = ModSheet.Kinds.First(k => k.Kind == AddonKind.Other);
            sheet.Note = "Needs the other pack";
            sheet.Presets[0].Chosen = true;
            model.EditFile(sheet, sheet.Files.Single());
            await File.WriteAllTextAsync(Path.Combine(was, "options.ini"), "quality=9");
            await Shot("5c-mod-settings");
            model.RestoreFile(sheet, sheet.Files.Single());
            Check("a mod's own settings file can be put back", await File.ReadAllTextAsync(Path.Combine(was, "options.ini")) == "quality=1");
            sheet.Result.TrySetResult(true);
            await saving;
            test = model.Addons.First(a => a.Addon.Id == "test-two");
            Check("a mod keeps its own name, note and category", test is { Title: "My own name", Note: "Needs the other pack", IsOn: true } && Path.GetFileName(Path.GetDirectoryName(test.Addon.Path)) == "Extras" && !Directory.Exists(was));
            Check("it was added to the preset", model.Presets[0].Addons.Contains("test-two"));
            await Shot("5d-mod-detail");

            // A release list as GitHub sends it, kept from "an earlier lookup", so nothing is fetched.
            Directory.CreateDirectory(Path.Combine(model.DataFolder, "releases"));
            await File.WriteAllTextAsync(Path.Combine(model.DataFolder, "releases", "test-mods.json"), """
                {"tag_name":"v9.1","published_at":"2026-12-20T00:00:00Z","assets":[{"name":"pack-9.1.zip","browser_download_url":"https://github.com/test/mods/releases/download/v9.1/pack-9.1.zip","size":5,"digest":"sha256:ab"}]}
                """);
            model.Choose(test, c => c.Page = "https://github.com/test/mods");
            await model.CheckUpdates();
            test = model.Addons.First(a => a.Addon.Id == "test-two");
            Check($"a newer version is found ({test.UpdateText})", test.HasUpdate && model.Filters[4].Count == 1);
            await Shot("5e-mod-update");
            model.Choose(test, c => c.SkipsUpdates = true);
            await model.CheckUpdates();
            Check("one mod can be left out of update checks", model.UpdateCount == 0);

            model.Screen = Screen.Tune;
            await Shot("6-tune");
            model.GoalIndex = (int)Goal.Smoother;
            await Task.Delay(200);
            model.GoalIndex = (int)Goal.Balanced;

            model.Screen = Screen.Clean;
            await Shot("7-clean");

            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            await Shot("7b-clean-small");
            model.Screen = Screen.Library;
            await Shot("7c-library-small");
            model.Screen = Screen.Tune;
            await Shot("7d-tune-small");
            model.Screen = Screen.Fly;
            await Shot("7e-home-small");
            (window.Width, window.Height) = (1320, 860);

            model.Screen = Screen.Tools;
            await Shot("8-tools", 4000);
            Check("every tool has a release, or one message says why not", model.ToolRows.All(t => t.Newest is not null) || model.ToolsProblem is { Length: > 0 } && model.ToolRows.All(t => t.Error is null));
            log.Add($"      releases: {model.ToolRows.Count(t => t.Newest is not null)} of {model.ToolRows.Count}. {model.ToolsProblem}");
            log.AddRange(model.ToolRows.Select(t => $"      {t.Name}: {t.Status} {t.Error}"));

            var installed = model.ToolRows.Count(t => t.IsInstalled);
            var copy = Path.Combine(root, "Stand In");
            Directory.CreateDirectory(copy);
            foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)), true);
            await File.WriteAllTextAsync(Path.Combine(copy, "stand-in.txt"), "");
            var program = Path.Combine(copy, "Feather.exe");
            await model.AddTool(program);
            Check("a program can be added to the tools", model.ToolRows[^1] is { IsOwn: true, Starts: true, Closes: true, CanFollow: true, Picture: not null } && model.ToolRows.Count(t => t.IsInstalled) == installed + 1);
            model.Group = model.ToolGroups[^1];
            await Shot("8b-tools-yours");
            Check("tool categories filter the list", model.ToolView.Cast<object>().Count() == 1);
            model.Group = model.ToolGroups[0];
            model.SimSeen(false);
            model.SimSeen(true);
            Check("it opens when the sim starts", await Until(() => Companions.IsRunning(program)));
            model.SimSeen(false);
            Check("it closes when the sim ends", await Until(() => !Companions.IsRunning(program), 160));
            await model.RemoveTool(model.ToolRows[^1]);
            Check("it can be taken off the list, and its files stay", model.ToolRows.All(t => !t.IsOwn) && File.Exists(program));

            _ = model.Ask(new SettingsSheet(model));
            await Shot("9-settings");
            model.LookIndex = (int)(App.IsLight ? Look.Dark : Look.Light);
            await Shot("9b-settings-other-look", 300);
            model.LookIndex = 0;
            model.GraphicsIndex = 3;
            Check("keeping your own graphics is one of the choices", model.KeepOwnSettings);
            model.GraphicsIndex = 1;
            model.Sheet!.Result.TrySetResult(true);

            model.Screen = Screen.Fly;
            await Task.Delay(400);
            var ready = model.GetReady();
            await Shot("10-getting-ready", 300);
            await ready;
            await Shot("11-ready");
            Check("get ready clears every fixable check", !model.Fixable.Any(f => f));
            log.Add($"      headline: {model.Headline}");
        }
        catch (Exception e)
        {
            log.Add($"FAIL  {e}");
        }
        await File.WriteAllLinesAsync(Path.Combine(folder, "probe.txt"), log);
        App.Quit();
    }

    private static async Task<bool> Until(Func<bool> done, int tenths = 80)
    {
        for (var i = 0; i < tenths && !done(); i++) await Task.Delay(100);
        return done();
    }

    /// <summary>Downloads mods in every way sites offer them, from a local page through the real browser.</summary>
    private static async Task TryDownloads(MainWindow window, string root, string folder, Action<string, bool> check)
    {
        var model = App.Model;
        var browse = window.Browse;
        var zip = Path.Combine(root, "one.zip");
        const string Page = """
            <!doctype html><title>Local</title><body style="height:3000px">
            <a id=direct href=/one.zip>1</a> <a id=blank target=_blank href=/one.zip>2</a>
            <a id=sized onclick="window.open('/one.zip','x','width=400,height=300')">3</a>
            <a id=late onclick="const w=window.open('');setTimeout(()=>w.location='/one.zip',300)">4</a>
            <a id=real target=_blank href=/second>5</a> <a id=notes href=/notes.txt>6</a>
            <a id=ad onclick="window.open('https://ad.doubleclick.net/click')">7</a>
            <img src="https://securepubads.g.doubleclick.net/none.gif">
            """;

        var free = new TcpListener(IPAddress.Loopback, 0);
        free.Start();
        var port = ((IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        using var server = new HttpListener { Prefixes = { $"http://localhost:{port}/" } };
        server.Start();
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext request;
                try { request = await server.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                var name = request.Request.Url!.AbsolutePath.Trim('/');
                var body = name.EndsWith(".zip") ? File.ReadAllBytes(zip) : Encoding.UTF8.GetBytes(name.EndsWith(".exe") ? "not a real program" : name == "page" ? Page : "<title>Second</title>");
                if (name.Contains('.')) request.Response.AddHeader("Content-Disposition", $"attachment; filename={name}");
                request.Response.ContentType = name.Contains('.') ? "application/octet-stream" : "text/html";
                request.Response.ContentLength64 = body.Length;
                await request.Response.OutputStream.WriteAsync(body);
                request.Response.Close();
            }
        });

        await browse.Open($"http://localhost:{port}/page");
        var web = browse.View!.CoreWebView2;
        await Until(() => web.DocumentTitle == "Local");
        await Until(() => browse.ShieldText.Text == "1 blocked");
        check("an ad on a page is blocked and counted", browse.ShieldText.Text == "1 blocked");

        // A press that counts as the person's own, the way a real click does.
        Task Press(string id) => web.CallDevToolsProtocolMethodAsync("Runtime.evaluate", $$"""{"expression":"document.getElementById('{{id}}').click()","userGesture":true}""");
        async Task<JobRow?> Job(Func<Task> start)
        {
            JobRow? job = null;
            void Seen(object? _, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => job ??= e.NewItems?[0] as JobRow;
            model.Jobs.CollectionChanged += Seen;
            await start();
            await Until(() => job is not null && job.State != JobState.Running);
            model.Jobs.CollectionChanged -= Seen;
            return job;
        }

        var downloads = model.DownloadFolder;
        foreach (var (id, what) in new[] { ("direct", "a plain link"), ("blank", "a link for a new tab"), ("sized", "a pop-up window"), ("late", "an empty window that fills later") })
        {
            var job = await Job(() => Press(id));
            await Task.Delay(200);
            check($"{what} downloads and installs inside Feather ({job?.Text})", job is { State: JobState.Done } && model.Addons.Any(a => a.Addon.Id == "test-one" && a.IsOn) && browse.PageCount == 1
                && !(Directory.Exists(downloads) && Directory.EnumerateFiles(downloads).Any()));
            if (id == "direct") WindowShot(window, Path.Combine(folder, "13-downloaded.png"));
        }
        var mod = model.Addons.First(a => a.Addon.Id == "test-one");
        check($"the mod remembers its page ({mod.Page}) and is filed by kind", mod.Page == $"http://localhost:{port}/page" && Path.GetFileName(Path.GetDirectoryName(mod.Addon.Path)) == Library.FolderName(mod.Addon.Kind));
        check("no other window opened", Application.Current.Windows.Count == 1);

        model.OrganisesDownloads = false;
        var kept = await Job(() => Press("direct"));
        check("with the switch off, the download stays in the chosen folder", kept is { State: JobState.Done, ActionLabel: "Add to library" } && File.Exists(Path.Combine(downloads, "one.zip")));
        model.OrganisesDownloads = true;
        var notes = await Job(() => Press("notes"));
        check("other files are saved and left alone", notes is { State: JobState.Done, ActionLabel: "Show" } && File.Exists(Path.Combine(downloads, "notes.txt")));

        await Press("real");
        await Until(() => browse.PageCount == 2);
        check("a link for a new tab opens on top, inside Feather", browse.PageCount == 2 && await Until(() => browse.View!.CoreWebView2.DocumentTitle == "Second") && browse.Back.IsEnabled);
        browse.Back.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(300);
        check("Back returns to the page below", browse.PageCount == 1 && browse.View!.CoreWebView2 == web && web.DocumentTitle == "Local");
        await Press("ad");
        await Task.Delay(800);
        check("an ad window doesn't open", browse.PageCount == 1 && Application.Current.Windows.Count == 1);

        browse.Shield.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        check("ads can be allowed for one site", await Until(() => browse.ShieldText.Text == "Ads on") && model.BlocksAds && model.BlocksAdsOn("flightsim.to"));
        browse.Shield.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        check("and blocked again", await Until(() => browse.ShieldText.Text == "1 blocked"));

        CoreWebView2DownloadStartingEventArgs? program = null;
        web.DownloadStarting += (_, e) => program = e;
        web.Navigate($"http://localhost:{port}/setup.exe");
        check("a program keeps the browser's own warnings", await Until(() => program is not null) && !program!.Handled && await Until(() => web.IsDefaultDownloadDialogOpen) && program.ResultFilePath.StartsWith(downloads));
        program?.DownloadOperation.Cancel();

        var before = web.Source;
        web.Navigate("ms-settings:about");
        await Task.Delay(500);
        check("pages can't open other apps", web.Source == before);
    }

    /// <summary>A picture of the window as Windows draws it, web page included.</summary>
    private static void WindowShot(Window window, string file)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, (int)(window.ActualWidth * scale), (int)(window.ActualHeight * scale));
        var old = SelectObject(dc, bitmap);
        PrintWindow(handle, dc, 2);
        SelectObject(dc, old);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions())) } };
        using (var stream = File.Create(file)) png.Save(stream);
        DeleteObject(bitmap);
        DeleteDC(dc);
        _ = ReleaseDC(0, screen);
    }

    [LibraryImport("user32.dll")] private static partial nint GetDC(nint window);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint window, nint dc);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint window, nint dc, uint flags);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32.dll")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32.dll")] private static partial nint SelectObject(nint dc, nint item);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint item);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteDC(nint dc);

    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint window, out Box box);

    /// <summary>How many pixels the web page sits away from the space laid out for it.</summary>
    private static double Drift(MainWindow window)
    {
        var view = window.Browse.View!;
        GetWindowRect(view.Handle, out var box);
        return box.Top - window.Browse.Web.PointToScreen(new Point()).Y;
    }

    private static readonly List<(string Text, double Value, long Ms)> Steps = [];
    private static bool _mainCameEarly;

    /// <summary>Notes every step the startup window shows, and takes a picture of each.</summary>
    public static void Watch(SplashWindow splash, string folder)
    {
        Directory.CreateDirectory(folder);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            if (!splash.IsVisible) return;
            if (splash.Bar.Value < 1 && Application.Current.Windows.OfType<MainWindow>().Any(w => w.IsVisible)) _mainCameEarly = true;
            if (splash.Bar.Value <= 0 || Steps.Count > 0 && Steps[^1].Text == splash.Status.Text) return;
            Steps.Add((splash.Status.Text, splash.Bar.Value, clock.ElapsedMilliseconds));
            var name = $"00-start-{Steps.Count}.png";
            _ = Task.Delay(140).ContinueWith(_ => { if (splash.IsVisible) Save(splash, Path.Combine(folder, name)); }, TaskScheduler.FromCurrentSynchronizationContext());
        };
        timer.Start();
        splash.Closed += (_, _) => timer.Stop();
    }

    private static void Save(Window window, string path)
    {
        var frame = (FrameworkElement)window.Content;
        var scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        // The whole window area, with the content where it really sits.
        var (width, height) = window is SplashWindow ? (window.ActualWidth, window.ActualHeight) : (frame.ActualWidth * ((window as MainWindow)?.Zoom ?? 1), frame.ActualHeight * ((window as MainWindow)?.Zoom ?? 1));
        var at = window is SplashWindow ? frame.TranslatePoint(new Point(), window) : new Point();
        var picture = new RenderTargetBitmap((int)(width * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
            if (window is SplashWindow) dc.DrawRectangle(new VisualBrush(frame) { Stretch = Stretch.None }, null, new Rect(at, frame.RenderSize));
        }
        picture.Render(back);
        if (window is not SplashWindow) picture.Render(frame);
        var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(picture) } };
        using var file = File.Create(path);
        png.Save(file);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject from) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
        {
            var child = VisualTreeHelper.GetChild(from, i);
            if (child is T match) yield return match;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }
}

#endif
