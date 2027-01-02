#if DEBUG
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Feather.Controls;
using Feather.Core;

namespace Feather;

internal static partial class Probe
{
    /// <summary>Stands in for GitHub with a few projects that only exist here. Anything else isn't found.</summary>
    private sealed class StandInGitHub : HttpMessageHandler
    {
        public Dictionary<string, string> Answers { get; } = [];
        public Dictionary<string, byte[]> Files { get; } = [];
        public bool IsLimited { get; set; }

        public void Project(string repo, string what, string tag, params (string Name, byte[] File)[] files)
        {
            Answers[$"/repos/{repo}"] = $$"""{"full_name":"{{repo}}","name":"{{repo.Split('/')[1]}}","description":"{{what}}","pushed_at":"2026-12-30T10:00:00Z","owner":{"type":"User"} }""";
            if (files.Length == 0) return;
            var assets = files.Select(f => $$"""{"name":"{{f.Name}}","size":{{f.File.Length}},"digest":null,"browser_download_url":"https://github.com/{{repo}}/releases/download/{{tag}}/{{f.Name}}"}""");
            Answers[$"/repos/{repo}/releases/latest"] = $$"""{"tag_name":"{{tag}}","published_at":"2026-12-28T10:00:00Z","body":"","assets":[{{string.Join(',', assets)}}]}""";
            foreach (var (name, file) in files) Files[$"/{repo}/releases/download/{tag}/{name}"] = file;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var path = request.RequestUri!.AbsolutePath;
            // The way GitHub says it: none left, and when there are more.
            static HttpResponseMessage Limit(HttpResponseMessage no)
            {
                no.Headers.Add("x-ratelimit-remaining", "0");
                no.Headers.Add("x-ratelimit-reset", DateTimeOffset.UtcNow.AddMinutes(25).ToUnixTimeSeconds().ToString());
                return no;
            }
            HttpResponseMessage Say(HttpStatusCode code, HttpContent? content = null) => new(code) { RequestMessage = request, Content = content ?? new StringContent("") };
            if (request.RequestUri.Host == "api.github.com")
                return Task.FromResult(IsLimited ? Limit(Say(HttpStatusCode.Forbidden)) : Answers.TryGetValue(path, out var answer) ? Say(HttpStatusCode.OK, new StringContent(answer)) : Say(HttpStatusCode.NotFound));
            if (!Files.TryGetValue(path, out var file)) return Task.FromResult(Say(HttpStatusCode.NotFound));
            if (request.Headers.Range?.Ranges.FirstOrDefault() is not { From: { } from, To: { } to }) return Task.FromResult(Say(HttpStatusCode.OK, new ByteArrayContent(file)));
            return Task.FromResult(Say(HttpStatusCode.PartialContent, new ByteArrayContent(file[(int)from..(int)Math.Min(file.Length, to + 1)])));
        }
    }

    private static byte[] Packed(string folder, bool withFolder = true)
    {
        var zip = Path.Combine(Path.GetTempPath(), "feather-check-" + Path.GetRandomFileName());
        ZipFile.CreateFromDirectory(folder, zip, CompressionLevel.Fastest, withFolder);
        var all = File.ReadAllBytes(zip);
        File.Delete(zip);
        return all;
    }

    /// <summary>Mods and tools from a pasted link, through the same buttons someone would press.</summary>
    private static async Task TryLinks(Kit kit)
    {
        var (model, window) = (kit.Model, kit.Window);
        const string New = "Microsoft Flight Simulator 2024";
        var (real, copied) = (GitHub.Http, AppModel.Copied);
        var desk = Path.Combine(kit.Root, "Desktop");
        var web = new StandInGitHub();
        GitHub.Http = new HttpClient(web);
        string? link = null;
        AppModel.Copied = () => RepoLink.Read(link) is null ? null : link;
        try
        {
            string Mod(string place, string title, string version, string made) => MakeMod(Path.Combine(desk, place), title, "SCENERY", version, made);
            web.Project("example/night-lights", "Warmer street lights for every city.", "v2.1",
                ("night-lights_MSFS2020.zip", Packed(Mod("a/night-lights", "Night lights", "1.37.19", ""))), ("night-lights_MSFS2024.zip", Packed(Mod("b/night-lights", "Night lights", "1.9.24", New))), ("night-lights_paintkit.zip", [1, 2, 3]));
            web.Project("example/old-hangar", "A hangar.", "v1", ("old-hangar.zip", Packed(Mod("c/old-hangar", "Old hangar", "1.37.19", ""))));
            web.Project("example/quiet-apron", "Fewer parked cars.", "");
            web.Answers["/repos/example/quiet-apron/git/trees/HEAD"] = """{"tree":[{"path":"manifest.json","type":"blob","size":300},{"path":"layout.json","type":"blob","size":400},{"path":"scenery/a.bgl","type":"blob","size":4000}]}""";
            web.Files["/example/quiet-apron/zip/HEAD"] = Packed(Mod("d/quiet-apron-HEAD", "Quiet apron", "1.9.24", New));
            web.Project("example/notes", "Only notes.", "");
            var tool = Path.Combine(desk, "Sim Lamp 1.0");
            Directory.CreateDirectory(tool);
            File.Copy(Path.Combine(Environment.SystemDirectory, "charmap.exe"), Path.Combine(tool, "SimLamp.exe"));
            File.WriteAllText(Path.Combine(tool, "readme.txt"), "Hello");
            web.Project("example/sim-lamp", "Dims your desk lamp with the time in the sim.", "v1.0", ("SimLamp-1.0.zip", Packed(tool)));

            async Task<Button> Paste(DependencyObject on)
            {
                Button? button = null;
                await Until(() => (button = Descendants<Button>(on).FirstOrDefault(b => b.Content as string == "Paste a GitHub link")) is { IsVisible: true }, 60);
                return button ?? throw new InvalidOperationException($"{on.GetType().Name} has no button for a link.");
            }
            void Press(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Button Go() => Descendants<Button>(window.SheetCard).Single(b => b.IsDefault);
            AddonRow? Mine(string id) => model.Addons.FirstOrDefault(a => a.Addon.Id == id);

            // Nothing copied: an empty box with the cursor in it.
            model.Screen = Screen.Library;
            await Task.Delay(500);
            Press(await Paste(window.Library));
            var sheet = await kit.Asked<LinkSheet>();
            kit.Check("the box is empty and waits for a link", sheet.IsEmpty && !Go().IsEnabled && Descendants<TextBox>(window.SheetCard).Single().IsFocused);
            await kit.Shot("link-empty", 400);
            sheet.Link = "https://flightsim.to/file/1/something";
            kit.Check($"another site's link is turned down ({sheet.Problem})", sheet.Problem is not null && !Go().IsEnabled);
            sheet.Link = "https://github.com/example/nowhere";
            await Until(() => sheet.Problem is not null, 40);
            kit.Check($"so is a project that isn't there ({sheet.Problem})", sheet.Problem?.StartsWith("There's no public project") == true && !Go().IsEnabled);
            sheet.Link = "https://github.com/example/notes";
            await Until(() => sheet.Found is not null, 40);
            kit.Check($"and one with nothing to install, with a way to its page ({sheet.Problem})", sheet.Problem is not null && sheet.Page == "https://github.com/example/notes" && !Go().IsEnabled);
            await kit.Shot("link-nothing", 300);

            // The likeliest file is ticked, and the other one can be picked.
            sheet.Link = "https://github.com/example/night-lights";
            await Until(() => sheet.HasOffers, 40);
            kit.Check($"the files of a mod are found ({string.Join(", ", sheet.Offers.Select(o => o.Title))})", sheet.Offers.Count == 2 && sheet.Chosen?.Title == "night-lights_MSFS2024.zip" && sheet.Yes == "Install" && Go().IsEnabled);
            await kit.Shot("link-mod", 500);
            var words = Descendants<TextBlock>(window.SheetCard).Where(t => t.IsVisible && t.ActualWidth > 0).ToList();
            kit.Check("every word is inside the sheet", words.All(t => t.TranslatePoint(new Point(t.ActualWidth, 0), window.SheetCard).X <= window.SheetCard.ActualWidth));
            Press(Go());
            await Until(() => Mine("night-lights") is not null, 100);
            await Task.Delay(300);
            kit.Check($"it's installed and on, without another question ({model.Jobs.LastOrDefault()?.Text})", model.Sheet is null && Mine("night-lights") is { IsOn: true } && model.Jobs.LastOrDefault()?.State == JobState.Done);
            kit.Check("it knows where it came from", Mine("night-lights") is { Page: "https://github.com/example/night-lights", Choice: { Release: "2.1", Asset: not null } });
            var spare = Path.Combine(model.DataFolder, "downloads", "links");
            kit.Check("the download is gone", !Directory.Exists(spare) || !Directory.EnumerateFileSystemEntries(spare).Any());

            // A copied link is there as soon as the button is pressed, and the same with the keys.
            link = "https://github.com/example/old-hangar/releases/tag/v1";
            web.Answers["/repos/example/old-hangar/releases/tags/v1"] = web.Answers["/repos/example/old-hangar/releases/latest"];
            kit.Check("Ctrl+V takes a copied link", window.Pasted());
            sheet = await kit.Asked<LinkSheet>();
            await Until(() => sheet.HasOffers, 40);
            kit.Check("with the file already found", sheet.Link == link && sheet.Chosen?.Title == "old-hangar.zip");
            Press(Go());
            var ask = await kit.Asked<InstallSheet>();
            kit.Check($"an FS2020 mod still asks first ({ask.Yes})", ask.One is { Title: "Old hangar", Mood: Mood.Caution } && Mine("old-hangar") is null);
            ask.Result.TrySetResult(false);
            await Task.Delay(500);
            kit.Check("saying no leaves it out", Mine("old-hangar") is null);

            // Without a release, the project's own files. GitHub adds the branch to the folder's name.
            link = "https://github.com/example/quiet-apron";
            model.Screen = Screen.Browse;
            await Task.Delay(700);
            Press(await Paste(window.Browse));
            sheet = await kit.Asked<LinkSheet>();
            await Until(() => sheet.HasOffers, 40);
            kit.Check($"a project without releases offers its own files ({sheet.Offers.FirstOrDefault()?.Facts})", sheet.Chosen?.Title == "The project's own files");
            Press(Go());
            await Until(() => Mine("quiet-apron") is not null, 100);
            kit.Check("and the mod keeps its own name", Mine("quiet-apron") is { IsOn: true } && Mine("quiet-apron-HEAD") is null);

            // A program: it goes on the list of tools and can be opened from there.
            link = "github.com/example/sim-lamp";
            model.Screen = Screen.Tools;
            await Until(() => model.ToolRows.Count > 0, 40);
            await Task.Delay(500);
            Press(await Paste(window.Tools));
            sheet = await kit.Asked<LinkSheet>();
            await Until(() => sheet.HasOffers, 40);
            kit.Check($"a program is told from a mod ({sheet.Chosen?.Facts})", sheet.Chosen is { Offer.Kind: OfferKind.Program } && sheet.Note.Contains("trust"));
            await kit.Shot("link-tool", 500);
            Press(Go());
            ToolRow? Lamp() => model.ToolRows.FirstOrDefault(t => t.Tool.Repo == "example/sim-lamp");
            await Until(() => Lamp() is { IsInstalled: true, Busy: false }, 100);
            kit.Check($"it's on the list, ready to open ({Lamp()?.Name}: {Lamp()?.Status})", Lamp() is { Action: "Open", IsLinked: true, CanFollow: true } row && row.Status.Contains("1.0") && File.Exists(row.Installed!.Program));
            kit.Check("in the Feather folder, with its own picture", Lamp() is { Picture: not null, Installed.Program: { } program } && Paths.Inside(model.LibraryPath, program));
            model.Group = model.ToolGroups[^1];
            await kit.Shot("link-tool-listed", 500);
            kit.Check("under Yours", model.ToolView.Cast<ToolRow>().Contains(Lamp()));

            // A newer release shows on the list and installs over it.
            Directory.Move(tool, tool = Path.Combine(desk, "Sim Lamp 1.1"));
            web.Project("example/sim-lamp", "Dims your desk lamp with the time in the sim.", "v1.1", ("SimLamp-1.1.zip", Packed(tool)));
            File.Delete(Path.Combine(model.DataFolder, "releases", "example-sim-lamp.json"));
            Lamp()!.Newest = null;
            await model.LoadTools();
            kit.Check($"a newer version is offered ({Lamp()?.Status})", Lamp() is { Action: "Update" });
            await model.UseTool(Lamp()!);
            kit.Check($"and installed ({Lamp()?.Status})", Lamp() is { Action: "Open" } && Lamp()!.Status.Contains("1.1"));

            var away = model.RemoveTool(Lamp()!);
            (await kit.Asked<ConfirmSheet>()).Result.TrySetResult(true);
            await away;
            kit.Check("uninstalling keeps it on the list", Lamp() is { IsInstalled: false, Action: "Install", CanRemove: true });
            await model.RemoveTool(Lamp()!);
            kit.Check("and from there it can be taken off", Lamp() is null && !State.Load(Env.Under(kit.Root)).LinkedTools.ContainsKey(Tools.IdFor("example/sim-lamp")));

            web.IsLimited = true;
            link = "https://github.com/example/another";
            _ = model.PasteLink(forTools: true);
            sheet = await kit.Asked<LinkSheet>();
            await Until(() => sheet.Problem is not null, 40);
            kit.Check($"GitHub's limit is explained ({sheet.Problem})", sheet.Problem?.Contains($"after {DateTime.Now.AddMinutes(26):HH:}") == true);
            await kit.Shot("link-limit", 300);
            sheet.Result.TrySetResult(false);
            link = "just some text";
            await Until(() => model.Sheet is null, 20);
            kit.Check("Ctrl+V leaves other text alone", !window.Pasted() && model.Sheet is null);
        }
        finally
        {
            (GitHub.Http, AppModel.Copied) = (real, copied);
        }
    }
}
#endif
