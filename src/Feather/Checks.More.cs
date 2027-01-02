#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Feather.Controls;
using Feather.Core;

namespace Feather;

/// <summary>Debug builds only. The checks for dragging mods in, and for updating Feather itself.</summary>
internal static partial class Probe
{
    /// <summary>Drags files over the window the way Windows does, through the drop target the window registered.</summary>
    private sealed unsafe class Drag : IDisposable
    {
        private readonly nint _target, _data;
        private readonly long _at;

        public Drag(MainWindow window, params string[] files)
        {
            var handle = new WindowInteropHelper(window).Handle;
            _target = GetProp(handle, "OleDropTargetInterface");
            _data = Marshal.GetComInterfaceForObject(new DataObject(DataFormats.FileDrop, files), typeof(System.Runtime.InteropServices.ComTypes.IDataObject));
            var at = window.PointToScreen(new Point(window.ActualWidth / 2, window.ActualHeight / 2));
            _at = (uint)(int)at.X | (long)(int)at.Y << 32;
        }

        public bool Works => _target != 0;

        /// <summary>1 when letting go would copy, 0 when it would do nothing.</summary>
        public int Enter() => Call(3, true);
        public int Over() => Call(4, false);
        public int Drop() => Call(6, true);
        public void Leave() => ((delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)_target)[5])(_target);

        private int Call(int slot, bool withData)
        {
            var effect = 1;
            var method = (*(nint**)_target)[slot];
            if (withData) ((delegate* unmanaged[Stdcall]<nint, nint, int, long, int*, int>)method)(_target, _data, 1, _at, &effect);
            else ((delegate* unmanaged[Stdcall]<nint, int, long, int*, int>)method)(_target, 1, _at, &effect);
            return effect;
        }

        public void Dispose() => Marshal.Release(_data);
    }

    [LibraryImport("user32.dll", EntryPoint = "GetPropW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetProp(nint window, string name);

    private static string MakeMod(string folder, string title, string type, string minimum, string builder, string version = "1.0")
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), $$"""{"title":"{{title}}","creator":"Test","content_type":"{{type}}","package_version":"{{version}}","minimum_game_version":"{{minimum}}","builder":"{{builder}}","dependencies":[]}""");
        File.WriteAllText(Path.Combine(folder, "readme.html"), "x");
        File.WriteAllText(Path.Combine(folder, "layout.json"), """{"content":[{"path":"readme.html","size":1}]}""");
        return folder;
    }

    private static async Task TryDropping(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        const string New = "Microsoft Flight Simulator 2024";
        var desk = Path.Combine(kit.Root, "Desktop");
        var fresh = MakeMod(Path.Combine(desk, "test-fresh"), "Test fresh", "SCENERY", "1.9.24", New);
        var old = MakeMod(Path.Combine(desk, "test-old"), "Test old", "AIRCRAFT", "1.37.19", "");
        var unsaid = MakeMod(Path.Combine(desk, "test-unsaid"), "Test unsaid", "MISC", "1.7.12", "");
        var program = Path.Combine(desk, "setup.exe");
        File.WriteAllText(program, "x");
        var zip = Path.Combine(kit.Root, "one.zip");
        bool Has(string id) => model.Addons.Any(a => a.Addon.Id == id);
        bool Hidden() => window.DropHint.Visibility != Visibility.Visible;

        using (var drag = new Drag(window, zip))
        {
            if (!drag.Works) { kit.Check("the window takes dragged files", false); return; }
            kit.Check("a mod may be dropped", drag.Enter() == 1);
            var hint = (DropRow)window.DropHint.DataContext;
            kit.Check("the window says so at once", !Hidden() && hint.Title == "Drop to install");
            kit.Check("then it names the mod before letting go", await Until(() => hint is { Name: "One", HasVerdict: true }, 40));
            kit.Check("still fine to drop", drag.Over() == 1);
            await kit.Shot("drop-mod", 400);
            drag.Leave();
            kit.Check("dragging it away again clears the window", await Until(Hidden, 20) && model.Sheet is null);
        }
        using (var drag = new Drag(window, program))
        {
            drag.Enter();
            var hint = (DropRow)window.DropHint.DataContext;
            kit.Check($"a program is turned away ({hint.Text})", await Until(() => hint.IsRefused, 30) && drag.Over() == 0);
            await kit.Shot("drop-refused", 400);
            drag.Leave();
            await Until(Hidden, 20);
        }
        using (var drag = new Drag(window, old))
        {
            drag.Enter();
            var hint = (DropRow)window.DropHint.DataContext;
            kit.Check("an FS2020 mod is marked while it's still in the hand", await Until(() => hint is { HasVerdict: true, Mood: Mood.Caution, Text: "Made for FS2020" }, 30) && drag.Over() == 1);
            drag.Drop();
        }
        var sheet = await kit.Asked<InstallSheet>();
        kit.Check($"it asks before installing it ({sheet.Yes})", sheet.One is { Title: "Test old", Mood: Mood.Caution } && sheet.Yes == "Install anyway" && Hidden() | await Until(Hidden, 20));
        await kit.Shot("drop-older", 500);
        sheet.Result.TrySetResult(false);
        await Task.Delay(300);
        kit.Check("saying no leaves the library alone", !Has("test-old") && Directory.Exists(old));

        using (var drag = new Drag(window, fresh)) { drag.Enter(); drag.Drop(); }
        sheet = await kit.Asked<InstallSheet>();
        kit.Check("a mod made for FS2024 gets a tick", sheet.One is { Mood: Mood.Good } && sheet.Yes == "Install");
        await kit.Shot("drop-new", 500);
        sheet.Result.TrySetResult(true);
        kit.Check("saying yes installs it and turns it on", await Until(() => model.Addons.Any(a => a.Addon.Id == "test-fresh" && a.IsOn), 60));
        kit.Check("the dropped folder is still where it was", Directory.Exists(fresh));

        // The same again, several at once, and one that can't be.
        using (var drag = new Drag(window, fresh, old, unsaid, zip, Path.Combine(kit.Root, "two.zip"), program)) { drag.Enter(); drag.Drop(); }
        sheet = await kit.Asked<InstallSheet>();
        kit.Check($"several come as one list ({sheet.Title} {sheet.Yes}, {sheet.Refused.Count} refused)", sheet is { Items.Count: 6, Refused.Count: 1 } && sheet.Items.Count(i => i.Chosen) == 5);
        kit.Check($"it knows what's already here ({sheet.Items[0].Change})", sheet.Items[0].Change?.StartsWith("You already have") == true);
        await kit.Shot("drop-several", 500);
        var twins = sheet.Items.Where(i => i.Mod.Id == "test-two").ToList();
        twins[1].Chosen = true;
        kit.Check("only one of two versions can be ticked", !twins[0].Chosen && twins[1].Chosen);
        sheet.Items[0].Chosen = false;
        sheet.Result.TrySetResult(true);
        kit.Check("all that were ticked get installed", await Until(() => Has("test-old") && Has("test-unsaid") && Has("test-one") && Has("test-two"), 100));
        await Until(() => model.Jobs.All(j => j.State != JobState.Running), 40);

        // 7z has to be unpacked before anyone knows what's in it.
        var seven = Path.Combine(desk, "packed.7z");
        MakeMod(Path.Combine(desk, "pack", "test-seven"), "Test seven", "MISC", "1.9.24", New);
        using (var tar = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), ["--format", "7zip", "-cf", seven, "-C", Path.Combine(desk, "pack"), "test-seven"]) { CreateNoWindow = true })!) await tar.WaitForExitAsync();
        using (var drag = new Drag(window, seven)) { drag.Enter(); drag.Drop(); }
        sheet = await kit.Asked<InstallSheet>();
        var staging = Path.Combine(model.LibraryPath, ".staging");
        kit.Check("a 7z file is unpacked, then asked about", sheet.One?.Title == "Test seven" && Directory.Exists(staging));
        sheet.Result.TrySetResult(false);
        kit.Check("and cleared away after a no", await Until(() => !Directory.Exists(staging) && !Directory.Exists(Path.Combine(model.DataFolder, "looks")), 40));

        using (var drag = new Drag(window, program)) { drag.Enter(); drag.Drop(); }
        sheet = await kit.Asked<InstallSheet>();
        kit.Check($"dropping the wrong thing explains itself ({sheet.Refused[0].Why})", !sheet.HasAny && sheet.Refused.Count == 1);
        await kit.Shot("drop-wrong", 500);
        sheet.Result.TrySetResult(false);
        await Until(() => model.Sheet is null, 20);

        // A picture on an open mod is for that mod.
        model.Screen = Screen.Library;
        var row = model.Addons.First(a => a.Addon.Id == "test-old");
        model.Selected = row;
        await Task.Delay(500);
        using (var drag = new Drag(window, Path.Combine(kit.Root, "chosen.png")))
        {
            drag.Enter();
            kit.Check("a picture can go on the mod that's open", ((DropRow)window.DropHint.DataContext).Title == "Drop to use this picture" && drag.Over() == 1);
            await kit.Shot("drop-picture", 500);
            drag.Drop();
        }
        kit.Check("and becomes its picture", await Until(() => row.HasOwnPicture, 40));

        var editing = model.EditPreset(null);
        await kit.Asked<PresetSheet>();
        using (var drag = new Drag(window, zip))
        {
            drag.Enter();
            kit.Check("nothing is dropped over something half filled in", ((DropRow)window.DropHint.DataContext).IsRefused && drag.Over() == 0);
            drag.Leave();
        }
        kit.Check("which stays open", model.Sheet is PresetSheet);
        model.Sheet!.Result.TrySetResult(false);
        await editing;
        kit.Check("nothing keeps moving once it's over", await Until(() => Endless() == 0, 60));
        kit.Check($"nothing failed on the way ({model.Jobs.FirstOrDefault(j => j.State == JobState.Failed)?.Text})", model.Jobs.All(j => j.State != JobState.Failed));
    }

    /// <summary>Answers in place of GitHub, as slowly as a real download.</summary>
    private sealed class StandInWeb(byte[] setup, string answer) : HttpMessageHandler
    {
        public string Answer { get; set; } = answer;
        public bool Breaks { get; set; }
        /// <summary>The small file beside a setup program. Releases up to 0.4.1 have none.</summary>
        public string? Info { get; set; }
        public List<string> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (Breaks) throw new HttpRequestException("No such host is known.");
            var path = request.RequestUri!.AbsolutePath;
            Asked.Add(path);
            if (path.EndsWith(SelfUpdate.InfoName) && Info is null) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { RequestMessage = request });
            if (path.EndsWith(SelfUpdate.InfoName)) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(Info!) });
            var wantsFile = path.EndsWith(".exe");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { RequestMessage = request, Content = wantsFile ? new StreamContent(new Slowly(setup)) : new StringContent(Answer) });
        }

        private sealed class Slowly(byte[] all) : MemoryStream(all)
        {
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
            {
                await Task.Delay(60, cancel);
                return await base.ReadAsync(buffer[..Math.Min(buffer.Length, 20000)], cancel);
            }
        }
    }

    private static async Task TryUpdating(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        var real = GitHub.Http;
        var setup = Enumerable.Range(0, 400_000).Select(i => (byte)(i * 7)).ToArray();
        string Answer(string version, byte[] file) => $$"""
            {"tag_name":"v{{version}}","published_at":"2027-01-02T10:00:00Z","body":"## What's new\r\n\r\n- Mods can be dragged into the window, and Feather checks them first.\r\n- Settings show your PC, your folders and what takes up space.\r\n- Feather tells you when a newer version is out and installs it.\r\n",
             "assets":[{"name":"{{SelfUpdate.SetupName}}","size":{{file.Length}},"browser_download_url":"https://github.com/example/feather/releases/download/v{{version}}/{{SelfUpdate.SetupName}}","digest":"sha256:{{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)).ToLowerInvariant()}}"}]}
            """;
        var web = new StandInWeb(setup, Answer(AppModel.Version, setup));
        GitHub.Http = new HttpClient(web);
        try
        {
            kit.Check("with nothing newer there is no notice", model.CanUpdateItself && !model.HasNewFeather && !window.UpdatePill.IsVisible);
            await model.CheckSelf(asked: true);
            kit.Check($"the newest version knows it is ({model.SelfLine})", !model.HasNewFeather && model.SelfLine.StartsWith("Nothing newer"));

            web.Answer = Answer("9.9.9", setup);
            await model.CheckSelf();
            kit.Check("an answer from a moment ago is used again", !model.HasNewFeather);
            await model.CheckSelf(asked: true);
            kit.Check($"a newer one shows in the title bar ({window.UpdatePill.Content})", window.UpdatePill.IsVisible && window.UpdatePill.Content as string == "Update to 9.9.9");
            kit.Check($"and is announced once ({model.Jobs.LastOrDefault()?.Text})", model.Jobs.LastOrDefault() is { ActionLabel: "See what's new" });
            await kit.Shot("update-notice", 500);
            model.Jobs.Clear();
            await model.CheckSelf(asked: true);
            kit.Check("not again every hour", model.Jobs.Count == 0);

            window.UpdatePill.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var sheet = await kit.Asked<FeatherSheet>();
            kit.Check("one click shows what's new", sheet.News.Contains("dragged into the window") && sheet.Yes.StartsWith("Update"));
            await kit.Shot("update-sheet", 400);
            var button = Descendants<FillButton>(window.SheetCard).Single();
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            kit.Check("the button fills up while it downloads", await Until(() => button.IsBusy && button.Filled is > 0.3 and < 0.9, 60));
            await kit.Shot("update-busy", 0);
            kit.Check($"then it goes to the setup program ({Path.GetFileName(model.Handed?.Split(" /")[0])})", await Until(() => model.Handed is not null, 100) && model.Handed!.Contains($"/wait:{Environment.ProcessId}") && !model.IsUpdatingItself);
            kit.Check("exactly as GitHub has it", File.ReadAllBytes(model.Handed!.Split(" /")[0]).AsSpan().SequenceEqual(setup));

            // A file that isn't what GitHub published must never run.
            web.Answer = Answer("9.9.9", [.. setup.Reverse()]);
            await model.CheckSelf(asked: true);
            File.Delete(model.Handed!.Split(" /")[0]);
            var went = await model.UpdateSelf();
            kit.Check($"a download that doesn't match is thrown away ({model.Jobs.LastOrDefault()?.Text})", !went && model.Jobs.LastOrDefault() is { IsFailed: true } && !File.Exists(model.Handed!.Split(" /")[0]));
            sheet.Result.TrySetResult(false);
            await Until(() => model.Sheet is null, 20);
            model.Jobs.Clear();

            web.Breaks = true;
            foreach (var kept in Directory.EnumerateFiles(Path.Combine(model.DataFolder, "releases"), "example-feather*")) File.SetLastWriteTimeUtc(kept, DateTime.UtcNow.AddHours(-3));
            await model.CheckSelf();
            kit.Check("without internet it says nothing by itself", model.Jobs.Count == 0);
            kit.Check("and still knows of the newer one", model.HasNewFeather);
            web.Breaks = false;
            web.Answer = Answer(AppModel.Version, setup);
            await model.CheckSelf(asked: true);
            web.Breaks = true;
            await model.CheckSelf(asked: true);
            kit.Check($"an old answer isn't passed off as a new look ({model.SelfLine})", model.SelfLine.StartsWith("Couldn't look") && model.Jobs.LastOrDefault() is { IsFailed: true });
            await kit.Shot("update-offline", 300);
            model.Jobs.Clear();
            web.Breaks = false;

            // A release that says what it is itself needs none of GitHub's counted lookups.
            string Info(string version) => System.Text.Json.JsonSerializer.Serialize(new { version, published = "2027-01-02T10:00:00Z", size = setup.Length, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(setup)).ToLowerInvariant(), news = "- One more thing" });
            web.Info = Info("9.9.8");
            web.Asked.Clear();
            await model.CheckSelf(asked: true);
            kit.Check($"a release's own small file is enough ({window.UpdatePill.Content}, asked {string.Join(", ", web.Asked)})", window.UpdatePill.Content as string == "Update to 9.9.8" && web.Asked.All(p => p.EndsWith(SelfUpdate.InfoName)));
            File.Delete(model.Handed!.Split(" /")[0]);
            await model.UpdateSelf();
            kit.Check("and what it names is downloaded and matches", File.ReadAllBytes(model.Handed!.Split(" /")[0]).AsSpan().SequenceEqual(setup));
            web.Info = Info(AppModel.Version);
            await model.CheckSelf(asked: true);
            kit.Check("the notice goes once it's installed", !window.UpdatePill.IsVisible);
            await model.ShowNews().WaitAsync(TimeSpan.FromMilliseconds(300)).ContinueWith(_ => { });
            kit.Check("what this version brought can be read later", model.Sheet is FeatherSheet { IsNew: false });
            await kit.Shot("update-news", 400);
            model.Sheet?.Result.TrySetResult(true);
        }
        finally
        {
            GitHub.Http = real;
        }
    }

    /// <summary>Settings: every section opens, fits and does what it says.</summary>
    private static async Task TrySettings(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        window.OpenSettingsForCheck();
        await kit.Asked<SettingsSheet>();
        var page = Descendants<Pages.SettingsPage>(window.SheetCard).Single();
        kit.Check($"the PC is described ({string.Join(", ", model.Facts.Select(f => f.Value))})", model.Facts.Count == 4 && model.Facts.All(f => f.Value.Length > 1));
        for (var i = 0; i < page.Count; i++)
        {
            page.Choose(i);
            await kit.Shot($"settings-{i + 1}", 450);
            var words = Descendants<TextBlock>(page).Where(t => t.IsVisible && t.ActualWidth > 0).ToList();
            var wide = words.Where(t => t.TranslatePoint(new Point(t.ActualWidth, 0), window.SheetCard).X > window.SheetCard.ActualWidth + 1 || t.TranslatePoint(new Point(), window.SheetCard).X < -1).Select(t => t.Text).ToList();
            kit.Check($"section {i + 1} keeps its words inside{(wide.Count > 0 ? ": " + string.Join(", ", wide.Take(4)) : "")}", words.Count > 4 && wide.Count == 0);
        }
        page.Choose(1);
        await Until(() => model.Space.Count > 0, 40);
        kit.Check($"the space adds up ({model.SpaceTitle}; {model.SpaceText})", Math.Abs(model.Space.Sum(s => s.Share) - 1) < 0.001 && model.SpaceText.Contains("free"));

        var size = window.SheetCard.ActualHeight;
        page.Choose(4);
        await Task.Delay(300);
        kit.Check("the sheet keeps its size between sections", Math.Abs(window.SheetCard.ActualHeight - size) < 1);

        model.BlockAdsOn("flightsim.to", block: false);
        page.Choose(2);
        await Task.Delay(300);
        var site = Descendants<Button>(page).FirstOrDefault(b => b.IsVisible && b.DataContext as string == "flightsim.to");
        kit.Check("a site with ads allowed is listed", site is not null);
        site?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        kit.Check("and can be taken off again", await Until(() => model.AdsAllowedOn.Count == 0 && model.BlocksAdsOn("flightsim.to"), 20));

        model.SavedSimBrief = "  ";
        kit.Check("an empty SimBrief name is no name", model.SavedSimBrief == "" && model.SimBriefName == "");
        var file = Path.Combine(kit.Root, "check.feather");
        await model.SaveBackup(file);
        kit.Check($"a backup says when it was saved ({model.BackupLine})", File.Exists(file) && model.BackupLine.StartsWith("Last saved today"));
        page.Choose(0);
        if (model.Sheet is SettingsSheet open) open.Result.TrySetResult(true);
        await Until(() => model.Sheet is null, 30);
    }

    /// <summary>The parts that move: each has to end where it belongs, and show what really happened.</summary>
    /// <summary>How many movements without an end are running. Only WPF itself knows, and it doesn't say so in public.</summary>
    private static int Endless()
    {
        const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        static object Get(object from, string name) => from.GetType().GetProperty(name, All)?.GetValue(from) ?? from.GetType().GetField(name, All)?.GetValue(from) ?? throw new MissingMemberException(name);
        var drawing = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext")!.GetMethod("From", All)!.Invoke(null, [Application.Current.Dispatcher])!;
        return ((System.Collections.IEnumerable)Get(Get(Get(drawing, "TimeManager"), "TimeManagerClock"), "InternalRootChildren")).Cast<WeakReference>().Select(w => w.Target).OfType<Clock>()
            .Count(c => c.Timeline.RepeatBehavior == RepeatBehavior.Forever && c.CurrentState == ClockState.Active);
    }

    private static async Task TryMotion(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        double TopOf(FrameworkElement e) => e.TranslatePoint(new Point(), window).Y;

        // Something that moves for ever where nobody sees it keeps the whole PC busy.
        foreach (var screen in new[] { Screen.Library, Screen.Browse, Screen.Studios, Screen.Tune, Screen.Clean, Screen.Tools, Screen.Fly })
        {
            model.Screen = screen;
            await Task.Delay(500);
        }
        kit.Check($"nothing keeps moving once every page was open ({Endless()} do)", await Until(() => Endless() == 0, 40));

        // --- Home ---
        var art = Descendants<Scene>(window.Fly).First(s => s.IsVisible);
        var count = Descendants<Rolling>(window.Fly).First(r => r.IsVisible);
        var (from, to) = (model.Presets.First(p => p.Addons.Count > 0), model.Presets.Last(p => p.Addons.Count > 0));
        await model.Apply(from);
        await Task.Delay(1200);
        var before = count.Text;
        var seen = new HashSet<string>();
        var fading = false;
        var switching = model.Apply(to);
        for (var i = 0; i < 90; i++)
        {
            await Task.Delay(16);
            seen.Add(count.Text);
            fading |= art.Layers > 1;
        }
        await switching;
        kit.Check($"the count rolls from \u201C{before}\u201D to \u201C{count.Text}\u201D ({seen.Count} steps)", before == count.Text || seen.Count > 2 && count.Text == model.HeroText);
        kit.Check("one picture is left after the fade", await Until(() => art.Layers == 1, 40));
        kit.Check("and the picture fades to the one of the preset", fading);
        switching = model.Apply(from);
        await Until(() => art.Layers > 1, 60);
        await kit.Shot("motion-home-fading", 240);
        await switching;

        // --- Library ---
        model.Screen = Screen.Library;
        await Task.Delay(700);
        var grid = Descendants<TileGrid>(window.Library).Single();
        List<(string Id, double X, double Y)> Places() => [.. Descendants<ListBoxItem>(grid).Select(t => (((AddonRow)t.DataContext).Addon.Id, t.TranslatePoint(new Point(), grid).X, t.TranslatePoint(new Point(), grid).Y))];
        var still = Places();
        var slid = grid.Slid;
        model.SortIndex = 2;
        await Task.Delay(90);
        var midway = Places();
        WindowShot(window, Path.Combine(kit.Folder, "motion-sliding.png"));
        await Task.Delay(600);
        var settled = Places();
        kit.Check($"tiles slide when the order changes ({grid.Slid - slid} moved)", grid.Slid - slid >= 3 && midway.Any(m => settled.Any(s => s.Id == m.Id && Math.Abs(s.X - m.X) + Math.Abs(s.Y - m.Y) > 4)));
        var expected = model.AddonView.Cast<AddonRow>().Select(r => r.Addon.Id).Take(settled.Count).ToList();
        kit.Check("and end in the new order", settled.OrderBy(p => Math.Round(p.Y)).ThenBy(p => p.X).Select(p => p.Id).SequenceEqual(expected));
        model.SortIndex = 0;
        await Task.Delay(600);
        kit.Check("and go back where they were", Places().OrderBy(p => p.Id).SequenceEqual(still.OrderBy(p => p.Id)));
        slid = grid.Slid;
        var held = model.Addons.First(a => a.CanSwitch);
        held.IsOn = !held.IsOn;
        await Task.Delay(900);
        kit.Check("turning a mod on or off moves nothing", grid.Slid == slid && Descendants<ListBoxItem>(grid).All(t => t.Opacity > 0.99));
        held.IsOn = !held.IsOn;
        await Task.Delay(700);

        var chosen = model.Addons.First(a => a.Picture is not null && Descendants<ListBoxItem>(grid).Any(t => t.DataContext == a));
        model.Selected = chosen;
        await Task.Delay(140);
        kit.Check("the picture sets off from its tile", window.Library.Flyer.IsVisible && window.Library.DetailArt.Opacity == 0);
        WindowShot(window, Path.Combine(kit.Folder, "motion-growing.png"));
        kit.Check("and becomes the one in the details", await Until(() => window.Library is { Grown: 1, Flyer.IsVisible: false, DetailArt.Opacity: 1 }, 30));
        foreach (var next in model.Addons.Where(a => a.Picture is not null).Take(4)) { model.Selected = next; await Task.Delay(60); }
        kit.Check("choosing several quickly leaves none behind", await Until(() => !window.Library.Flyer.IsVisible && window.Library.DetailArt.Opacity == 1, 30));
        await kit.Shot("motion-details", 400);
        var more = window.Library.MoreFor(chosen).Select(m => m.Text).ToList();
        kit.Check($"the rest is one click away ({string.Join(", ", more)})", more.Contains("Check its files") && more[^1] == "Remove");
        kit.Check("with two buttons instead of six", Descendants<Button>(window.Library.Detail).Count(b => b.IsVisible && b.Content is "Mod settings" or "More" or "Check files" or "Open folder" or "Remove") == 2);
        model.Selected = null;

        // --- Studios ---
        model.Screen = Screen.Studios;
        foreach (var id in new[] { "flybywire", "pmdg" })
        {
            model.Studio = model.StudioRows.First(s => s.Id == id);
            await kit.Shot("motion-studio-" + id, 900);
        }

        // --- Get mods ---
        model.Screen = Screen.Browse;
        await Until(() => model.Others.Count > 0 && !model.LoadingPicks, 150);
        await Until(() => model.Essentials.All(r => r.Picture is not null), 80);
        await kit.Shot("motion-mods", 900);
        kit.Note($"      large: {string.Join(", ", model.Leads.Select(l => l.Name))}. Pictures: {model.Essentials.Count(r => r.Picture is not null)} of {model.Essentials.Count}, wide {model.Essentials.Count(r => r.Picture is { } p && p.Width > p.Height * 1.25)}");
        kit.Check("nothing is listed twice", model.Leads.Concat(model.Others).Count() == model.Essentials.Count && !model.Leads.Intersect(model.Others).Any());
        foreach (var list in new[] { window.Browse.LeadList, window.Browse.OtherList }.Where(l => l.IsVisible))
        {
            var cards = Descendants<ContentPresenter>(list).Where(c => c.DataContext is PickRow && VisualTreeHelper.GetParent(c) is Tiles).ToList();
            var rows = cards.GroupBy(c => Math.Round(TopOf(c))).ToList();
            kit.Check($"every row reaches the edge ({string.Join(" and ", rows.Select(r => r.Count()))})", rows.Count > 0 && rows.All(r => Math.Abs(r.Max(c => c.TranslatePoint(new Point(c.ActualWidth, 0), list).X) - list.ActualWidth) < 2));
        }
        Descendants<ScrollViewer>(window.Browse).First(s => s.IsVisible).ScrollToVerticalOffset(520);
        await kit.Shot("motion-mods-2", 700);

        // The button, with a download that's only as real as it needs to be.
        var row = model.Others.Concat(model.Leads).First(r => r.HasButton);
        var button = Descendants<FillButton>(window.Browse).First(b => b.DataContext == row);
        (row.Progress, row.IsBusy) = (-1, true);
        await Task.Delay(100);
        row.Progress = 0.5;
        await Task.Delay(400);
        kit.Check($"the install button is half full at half way ({button.Filled:0.00})", Math.Abs(button.Filled - 0.5) < 0.02 && button.BusyLabel == "Downloading");
        button.BringIntoView();
        await kit.Shot("motion-button", 300);
        (row.Progress, row.IsDone, row.IsBusy) = (-1, true, false);
        await Task.Delay(500);
        kit.Check("and ends as a full one with a tick", Math.Abs(button.Filled - 1) < 0.01 && button.IsDone);
        await kit.Shot("motion-button-done", 100);
        row.IsDone = false;

        // --- Starting the sim ---
        model.Screen = Screen.Fly;
        await Task.Delay(500);
        var flown = model.Launches;
        await model.Fly(from);
        kit.Check("pressing Fly fills the window", await Until(() => window.Takeoff.IsVisible && model.Leaving is not null, 20));
        WindowShot(window, Path.Combine(kit.Folder, "motion-start-1.png"));
        await Task.Delay(800);
        WindowShot(window, Path.Combine(kit.Folder, "motion-start-2.png"));
        kit.Check($"with what's really on ({string.Join(", ", model.Leaving?.With ?? [])})", model.Launches == flown + 1 && (model.Leaving?.With[0] ?? "").StartsWith(model.Addons.Count(a => a.IsOn && !a.IsBroken).ToString()));
        kit.Check("and gives the window back", await Until(() => model.Leaving is null && !window.Takeoff.IsVisible, 40));
        await model.Fly(from);
        await Task.Delay(200);
        model.Leaving?.Done.TrySetResult();
        kit.Check("a click brings Feather back sooner", await Until(() => !window.Takeoff.IsVisible, 12));
        kit.Check($"nothing failed on the way ({model.Jobs.FirstOrDefault(j => j.IsFailed)?.Text})", !model.Jobs.Any(j => j.IsFailed));
    }
}
#endif
