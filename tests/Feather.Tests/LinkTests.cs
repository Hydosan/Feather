using System.IO.Compression;
using System.Text;
using Feather.Core;

/// <summary>Installing from a pasted GitHub link. Nothing here goes online: GitHub's answers are ones from the disk.</summary>
internal static class LinkTests
{
    private const string Project = """{"full_name":"$repo$","name":"$name$","description":"A small thing","pushed_at":"2026-12-30T10:00:00Z","owner":{"type":"Organization"}}""";

    /// <summary>Puts answers in the place Feather keeps them, by the name it keeps them under.</summary>
    private static void Say(Fixture f, string name, string json)
    {
        var folder = Path.Combine(f.Env.Data, "releases");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name + ".json"), json);
    }

    private static string ReleaseOf(string repo, string tag, params string[] files) => $$"""
        {"tag_name":"{{tag}}","published_at":"2026-12-01T00:00:00Z","body":"","assets":[{{string.Join(',', files.Select(n => $$"""{"name":"{{n}}","size":9,"digest":null,"browser_download_url":"https://github.com/{{repo}}/releases/download/{{tag}}/{{n}}"}"""))}}]}
        """;

    private static string Tree(params (string Path, int Size)[] files) => $$"""{"sha":"x","truncated":false,"tree":[{"path":"folder","type":"tree"},{{string.Join(',', files.Select(n => $$"""{"path":"{{n.Path}}","type":"blob","size":{{n.Size}}}"""))}}]}""";

    private static readonly string[] Mod = ["thing/manifest.json", "thing/layout.json", "thing/scenery/a.bgl"];

    /// <param name="inside">What's in each zip. Others can't be read from here.</param>
    private static LinkedProject Look(Fixture f, string link, bool tools = false, Dictionary<string, string[]>? inside = null) =>
        new Links(new GitHub(f.Env)) { Names = (r, _) => Task.FromResult<IReadOnlyList<string>?>(inside?.GetValueOrDefault(r.File)) }.Look(RepoLink.Read(link)!, tools).GetAwaiter().GetResult();

    private static void Add(Fixture f, string repo) => Say(f, "project-" + repo.Replace('/', '-'), Project.Replace("$repo$", repo).Replace("$name$", repo.Split('/')[1]));

    public static readonly (string Name, Action<Fixture> Run)[] All =
    [
        ("links: reads addresses the way people copy them", _ =>
        {
            foreach (var same in new[]
            {
                "https://github.com/some/thing", "http://www.github.com/some/thing/", "github.com/some/thing", "  https://github.com/some/thing.git ", "git@github.com:some/thing.git", "<https://github.com/some/thing?tab=readme#install>",
                "https://github.com/some/thing/releases", "https://github.com/some/thing/releases/latest", "https://github.com/some/thing/issues/12", "https://github.com/some/thing/blob/main/README.md", "https://raw.githubusercontent.com/some/thing/main/a.png",
                "https://api.github.com/repos/some/thing/releases",
            }) Check.Equal(new RepoLink("some/thing"), RepoLink.Read(same));
            Check.Equal(new RepoLink("some/thing", "v1.2"), RepoLink.Read("https://github.com/some/thing/releases/tag/v1.2"));
            Check.Equal(new RepoLink("some/thing", "v1.2", "a b.zip"), RepoLink.Read("https://github.com/some/thing/releases/download/v1.2/a%20b.zip"));
            Check.Equal(new RepoLink("flybywiresim/aircraft", "assets/msfs2024/stable", "A32NX-stable.7z"), RepoLink.Read("https://github.com/flybywiresim/aircraft/releases/download/assets/msfs2024/stable/A32NX-stable.7z"));
            Check.Equal(new RepoLink("flybywiresim/aircraft", "assets/msfs2024/stable"), RepoLink.Read("https://github.com/flybywiresim/aircraft/releases/tag/assets%2Fmsfs2024%2Fstable"));
            Check.Equal(new RepoLink("some/thing", File: "a.zip"), RepoLink.Read("https://github.com/some/thing/releases/latest/download/a.zip"));
            Check.Equal(new RepoLink("some/thing", Branch: "dev"), RepoLink.Read("https://github.com/some/thing/tree/dev"));
            Check.Equal(new RepoLink("some/thing", Branch: "main"), RepoLink.Read("https://github.com/some/thing/archive/refs/heads/main.zip"));
            Check.Equal(new RepoLink("some/thing", "v2"), RepoLink.Read("https://github.com/some/thing/archive/refs/tags/v2.zip"));
            foreach (var other in new[]
            {
                null, "", "thing", "some/thing", "https://github.com", "https://github.com/some", "https://flightsim.to/file/1/thing", "https://github.com/topics/msfs2024", "https://github.com.evil.example/some/thing", "https://evil.example/github.com/some/thing",
                "https://github.com/some/..", "https://github.com/so me/thing", "look at https://github.com/some/thing", "https://gist.github.com/some/0123", "https://github.com/%2e%2e/thing", "https://user@evil.example/github.com/a/b",
            }) Check.True(RepoLink.Read(other) is null, other ?? "nothing");
        }),
        ("links: finds the mod among a release's files", f =>
        {
            Add(f, "some/plane");
            Say(f, "some-plane", ReleaseOf("some/plane", "v1.4", "Source.code.zip", "plane_paintkit.zip", "plane_MSFS2020.zip", "plane_MSFS2024.zip", "plane-8K.7z.001", "notes.txt"));
            var found = Look(f, "https://github.com/some/plane", inside: new() { ["Source.code.zip"] = ["src/a.cs"], ["plane_paintkit.zip"] = ["a.psd"], ["plane_MSFS2020.zip"] = Mod, ["plane_MSFS2024.zip"] = Mod });
            Check.Equal("plane_MSFS2024.zip plane_MSFS2020.zip", string.Join(' ', found.Offers.Select(o => o.File.File)));
            Check.True(found.Offers.All(o => o is { Kind: OfferKind.Mod, IsSure: true, IsOwnFiles: false, HasChecksum: false }), "both are mods");
            Check.Equal(("1.4", "Plane", "A small thing", "some", true), (found.Offers[0].File.Version, found.Name, found.What, found.By, found.Team));
            // One named file is taken as it is, and one that's gone is said to be.
            Check.Equal("plane_MSFS2020.zip", Look(f, "https://github.com/some/plane/releases/latest/download/plane_MSFS2020.zip", inside: new() { ["plane_MSFS2020.zip"] = Mod }).Offers.Single().File.File);
            Check.True(Look(f, "https://github.com/some/plane/releases/latest/download/old.zip") is { Offers.Count: 0, Problem: { } gone } && gone.Contains("old.zip"), "a file that's gone");
            Check.True(Look(f, "https://github.com/some/plane/releases/latest/download/notes.txt") is { Offers.Count: 0, Problem: not null }, "a file of no use");
            // A list that can't be read from here is looked into later.
            Check.True(Look(f, "https://github.com/some/plane").Offers[0] is { File.File: "plane_MSFS2024.zip", IsSure: false }, "still offered");
        }),
        ("links: finds the program for this PC", f =>
        {
            Add(f, "some/navmap");
            Say(f, "some-navmap", ReleaseOf("some/navmap", "v3", "Navconnect-win32-3.0.zip", "Navmap-linux-3.tar.xz", "Navmap-macOS-3.zip", "Navmap-win64-3-Install.exe", "Navmap-win64-3.zip", "Navmap-arm64-3.exe"));
            var inside = new Dictionary<string, string[]> { ["Navconnect-win32-3.0.zip"] = ["nc/navconnect.exe"], ["Navmap-win64-3.zip"] = ["nm/navmap.exe", "nm/a.dll"] };
            var found = Look(f, "https://github.com/some/navmap", tools: true, inside);
            Check.Equal("Navmap-win64-3-Install.exe Setup, Navmap-win64-3.zip Program, Navconnect-win32-3.0.zip Program", string.Join(", ", found.Offers.Select(o => $"{o.File.File} {o.Kind}")));
            // Where the link was pasted only matters for a project that has both.
            Check.Equal(3, Look(f, "https://github.com/some/navmap", tools: false, inside).Offers.Count);
            Add(f, "some/both");
            Say(f, "some-both", ReleaseOf("some/both", "1", "app.zip", "mod.zip"));
            inside = new() { ["app.zip"] = ["app.exe", "b.dll"], ["mod.zip"] = Mod };
            Check.Equal("app.zip", Look(f, "github.com/some/both", tools: true, inside).Offers[0].File.File);
            Check.Equal("mod.zip", Look(f, "github.com/some/both", tools: false, inside).Offers[0].File.File);
        }),
        ("links: tells what a zip holds", _ =>
        {
            Check.Equal(OfferKind.Mod, Links.KindOf(Mod, true));
            Check.Equal(OfferKind.Mod, Links.KindOf(["manifest.json", "layout.json"], true));
            Check.Equal(OfferKind.Mod, Links.KindOf([.. Mod, "install.exe"], false));
            Check.Equal(OfferKind.ZippedSetup, Links.KindOf([.. Mod, "install.exe"], true));
            Check.Equal(OfferKind.ZippedSetup, Links.KindOf(["CapFrameX_1.7.msi", "readme.txt"], true));
            Check.Equal(OfferKind.Program, Links.KindOf(["app/app.exe", "app/install.exe", "app/c.exe", "app/d.exe"], true));
            Check.Equal(OfferKind.Program, Links.KindOf(["tool.exe"], false));
            Check.True(Links.KindOf(["a.psd", "extension/manifest.json"], false) is null, "neither");
        }),
        ("links: uses a project's own files when its release has none", f =>
        {
            Add(f, "some/c152");
            Say(f, "some-c152", ReleaseOf("some/c152", "V0.17"));
            Say(f, "files-some-c152-V0.17", Tree(("C152/manifest.json", 300), ("C152/layout.json", 900), ("C152/a.dds", 5000), ("build.ps1", 10)));
            var found = Look(f, "https://github.com/some/c152");
            Check.True(found.Offers.Single() is { IsOwnFiles: true, Kind: OfferKind.Mod }, "its own files");
            Check.Equal(("0.17", "c152.zip", "https://codeload.github.com/some/c152/zip/refs/tags/V0.17", 6210L), (found.Offers[0].File.Version, found.Offers[0].File.File, found.Offers[0].File.Url, found.Offers[0].File.Size));

            // No releases at all: the newest files, by their date.
            Add(f, "some/fix");
            Say(f, "some-fix", "{}");
            Say(f, "files-some-fix-HEAD", Tree(("manifest.json", 300), ("layout.json", 900)));
            Check.Equal(("2026-12-30", "https://codeload.github.com/some/fix/zip/HEAD"), Look(f, "https://github.com/some/fix").Offers.Single().File is var own ? (own.Version, own.Url) : default);
            Say(f, "files-some-fix-dev-2", Tree(("manifest.json", 300), ("layout.json", 900)));
            Check.Equal("https://codeload.github.com/some/fix/zip/refs/heads/dev/2", Look(f, "https://github.com/some/fix/archive/refs/heads/dev/2.zip").Offers.Single().File.Url);

            // Large files that are kept elsewhere would leave a broken mod.
            Say(f, "files-some-fix-HEAD", Tree(("manifest.json", 300), ("layout.json", 900), ("a.dds", 131)));
            Say(f, "some-fix-all", "[]");
            Check.True(Look(f, "https://github.com/some/fix") is { Offers.Count: 0, Problem: { } why } && why.Contains("hasn't released"), "says why");
        }),
        ("links: takes an early version when there's nothing else", f =>
        {
            Add(f, "some/edds");
            Say(f, "some-edds", "{}");
            Say(f, "files-some-edds-HEAD", Tree(("PackageSources/a.xml", 9)));
            Say(f, "some-edds-all", $"[{ReleaseOf("some/edds", "0.3")},{ReleaseOf("some/edds", "0.2", "edds.zip")},{ReleaseOf("some/edds", "0.1", "edds.zip")}]");
            var found = Look(f, "https://github.com/some/edds", inside: new() { ["edds.zip"] = Mod });
            Check.Equal(("0.2", "0.2", 1), (found.Tag, found.Offers[0].File.Version, found.Offers.Count));
            // The release someone picked isn't traded for another.
            Say(f, "some-edds-0.3", ReleaseOf("some/edds", "0.3"));
            Say(f, "files-some-edds-0.3", "{}");
            Check.True(Look(f, "https://github.com/some/edds/releases/tag/0.3") is { Offers.Count: 0, Problem: not null }, "nothing in that one");
        }),
        ("links: knows a project that isn't there, one that moved, and the files for FS2024", f =>
        {
            Say(f, "project-some-typo", "{}");
            Check.Throws<InvalidDataException>(() => Look(f, "https://github.com/some/typo"));
            Say(f, "project-old-name", Project.Replace("$repo$", "new/place").Replace("$name$", "place"));
            Say(f, "new-place", ReleaseOf("new/place", "v1", "place.zip"));
            Check.Equal("new/place", Look(f, "https://github.com/old/name", inside: new() { ["place.zip"] = Mod }).Repo);
            // A file kept outside the project's own releases is never used.
            Add(f, "some/odd");
            Say(f, "some-odd", ReleaseOf("other/project", "v1", "odd.zip"));
            Check.Throws<InvalidDataException>(() => Look(f, "https://github.com/some/odd"));
            Add(f, "flybywiresim/aircraft");
            Say(f, "flybywiresim-aircraft", ReleaseOf("flybywiresim/aircraft", "v2020.15.0", "A32NX-stable.7z"));
            Say(f, "flybywiresim-aircraft-assets-msfs2024-stable", ReleaseOf("flybywiresim/aircraft", "assets/msfs2024/stable", "A32NX-stable.7z"));
            Check.True(Look(f, "https://github.com/flybywiresim/aircraft").Offers[0].File.Url.Contains("msfs2024"), "the ones for FS2024");
        }),
        ("installer: a mod from a project's own files keeps its name", f =>
        {
            Check.Equal("pms50-gns530 C152X thing-2 Kodiak-100 my-main-thing thing-v2", string.Join(' ', Installer.OwnName("pms50-gns530-master", "a.zip"), Installer.OwnName("C152X-0.17", "C152X.zip"), Installer.OwnName("thing-2", "thing.zip"),
                Installer.OwnName("Kodiak-100", "Kodiak.zip"), Installer.OwnName("my-main-thing", "a.zip"), Installer.OwnName("thing-v2", "other.zip")));
            string Zip(string name, params string[] tops)
            {
                var source = Path.Combine(f.Root, "zip-" + Path.GetRandomFileName());
                foreach (var top in tops) TestSim.WritePackage(Path.Combine(source, top), "Packed", "x", "1.0", "SCENERY", ["scenery/x/a.bgl"], 2048);
                var zip = Path.Combine(f.Root, Path.GetRandomFileName(), name);
                Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
                ZipFile.CreateFromDirectory(source, zip);
                return zip;
            }
            foreach (var (zip, id) in new[] { (Zip("fix-main.zip", "fix-main"), "fix"), (Zip("fix.zip", "fix-HEAD"), "fix"), (Zip("fix.zip", "fix-1.2.3"), "fix"), (Zip("fix.zip", "fix-main/mod-main"), "mod-main") })
            {
                var seen = new Inspector(Path.Combine(f.Root, "looks"), null, null).Look(zip).Mods.Single();
                var staged = f.Installer.Stage(zip, []);
                Check.Equal((id, id), (seen.Mod.Id, staged.Packages.Single().Info.Id));
                // Both name its place in the same way, because that's how the chosen ones are found again.
                Check.Equal(seen.Inside, Path.GetRelativePath(staged.Folder, staged.Packages[0].Path).Replace('\\', '/'));
                f.Installer.Discard(staged.Folder);
            }
            // Two beside each other are told apart by their whole names.
            Check.Same(["fix-main", "fix-master"], new Inspector(Path.Combine(f.Root, "looks"), null, null).Look(Zip("two.zip", "fix-main", "fix-master")).Mods.Select(m => m.Mod.Id));
        }),
        ("tools: installs, updates and recognises one from a link", f =>
        {
            using var web = new More.Ranged();
            var apps = new List<Tools.App> { new("Something Else", "1", "", "", "") };
            var opened = new List<string>();
            var linked = new Dictionary<string, LinkedTool>();
            var tools = new Tools(f.Env, new GitHub(f.Env)) { Folder = Path.Combine(f.Root, "Lib", "Tools"), Apps = () => apps, Opens = opened.Add, Linked = linked };
            Release Serve(string name, string version, byte[] file) { web.All = file; return new(version, DateTime.UtcNow, name, web.Address + name, file.Length, ""); }
            byte[] Zip(params (string Name, string Text)[] files)
            {
                var all = new MemoryStream();
                using (var zip = new ZipArchive(all, ZipArchiveMode.Create, true))
                    foreach (var (name, text) in files) using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write(text);
                return all.ToArray();
            }
            LinkedTool New(string repo, ToolKind kind) => linked[Tools.IdFor(repo)] = new LinkedTool { Repo = repo, Name = repo.Split('/')[1], Kind = kind };
            InstalledTool? Here(LinkedTool t) => tools.Installed().GetValueOrDefault(Tools.IdFor(t.Repo));

            // A zip that runs from its own folder, and the next version over it.
            var panels = New("some/sim-panels", ToolKind.Portable);
            tools.Install(panels, Serve("p.zip", "1.0", Zip(("SimPanels-1.0/SimPanels.exe", "one"), ("SimPanels-1.0/crash-reporter.exe", "x"), ("SimPanels-1.0/lib/big-helper.exe", "helps a lot")))).GetAwaiter().GetResult();
            Check.Equal(("1.0", "SimPanels.exe"), (Here(panels)!.Version, panels.Program));
            var home = Path.GetDirectoryName(Here(panels)!.Program)!;
            File.WriteAllText(Path.Combine(home, "my-settings.json"), "mine");
            tools.Install(panels, Serve("p.zip", "1.1", Zip(("SimPanels-1.1/SimPanels.exe", "two")))).GetAwaiter().GetResult();
            Check.Equal(("1.1", "two", "mine"), (Here(panels)!.Version, File.ReadAllText(Here(panels)!.Program!), File.ReadAllText(Path.Combine(home, "my-settings.json"))));
            Check.Equal(1, Directory.EnumerateFiles(tools.Folder!, "SimPanels.exe", SearchOption.AllDirectories).Count());
            Check.True(File.ReadAllText(Here(panels)!.Program + ":Zone.Identifier").Contains("ZoneId=3"), "Windows checks it before it runs");
            tools.Uninstall(Tools.ToolFor(Tools.IdFor(panels.Repo), panels), Here(panels)!);
            Check.True(Here(panels) is null, "it can be removed");

            // A lone program loses the version in its name, so the next one takes its place.
            var lone = New("some/landing", ToolKind.Portable);
            tools.Install(lone, Serve("Landing.Monitor-v2.1.exe", "2.1", Encoding.ASCII.GetBytes("program"))).GetAwaiter().GetResult();
            Check.Equal("Landing.Monitor.exe", Path.GetFileName(Here(lone)!.Program));

            // A setup program is opened, and afterwards found by what's new in Windows' list.
            var setup = New("some/fs-helper", ToolKind.Setup);
            tools.Install(setup, Serve("FsHelper-Setup.exe", "5.0", Encoding.ASCII.GetBytes("setup"))).GetAwaiter().GetResult();
            Check.Equal("FsHelper-Setup.exe", Path.GetFileName(opened.Single()));
            Check.True(!tools.Recognise() && Here(setup) is null, "its setup hasn't finished");
            var program = Path.Combine(f.Root, "installed", "Pilot.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(program)!);
            File.WriteAllText(program, "x");
            apps.Add(new("Pilot Companion 5.0.1", "5.0.1", "", program + ",0", "\"C:\\un.exe\""));
            Check.True(tools.Recognise(), "the new one is it");
            Check.Equal(("Pilot Companion", "5.0.1", program), (setup.InstalledName, Here(setup)!.Version, Here(setup)!.Program));
            // One that was there already is known by its name.
            var known = New("else/Something-Else", ToolKind.Setup);
            Check.True(tools.Recognise() && Here(known) is { Version: "1", Program: null }, "by its name");

            // A zip with a setup program in it.
            var wrapped = New("some/wrapped", ToolKind.ZippedSetup);
            tools.Install(wrapped, Serve("w.zip", "1", Zip(("readme.txt", ""), ("Wrapped.msi", "m"), ("a/other.exe", "")))).GetAwaiter().GetResult();
            Check.Equal("Wrapped.msi", Path.GetFileName(opened[^1]));

            // What arrives has to be as long as GitHub says.
            var cut = Serve("Landing.Monitor-v2.2.exe", "2.2", new byte[50]) with { Size = 60 };
            Check.Throws<InvalidDataException>(() => tools.Install(lone, cut).GetAwaiter().GetResult());
            Check.Equal("2.1", Here(lone)!.Version);
            Check.Throws<InvalidDataException>(() => GitHub.Download(cut, Path.Combine(f.Root, "x"), null, default).GetAwaiter().GetResult());
        }),
    ];
}
