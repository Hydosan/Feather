#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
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
        kit.Check($"nothing failed on the way ({model.Jobs.FirstOrDefault(j => j.State == JobState.Failed)?.Text})", model.Jobs.All(j => j.State != JobState.Failed));
    }

    /// <summary>Answers in place of GitHub, as slowly as a real download.</summary>
    private sealed class StandInWeb(byte[] setup, string answer) : HttpMessageHandler
    {
        public string Answer { get; set; } = answer;
        public bool Breaks { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (Breaks) throw new HttpRequestException("No such host is known.");
            var wantsFile = request.RequestUri!.AbsolutePath.EndsWith(".exe");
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
            kit.Check("not again every few hours", model.Jobs.Count == 0);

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
            await model.CheckSelf();
            kit.Check("without internet it says nothing by itself", model.Jobs.Count == 0);
            web.Breaks = false;
            web.Answer = Answer(AppModel.Version, setup);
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
}
#endif
