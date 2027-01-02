// A small runner with no packages to restore. Each test gets its own throwaway sim in a
// temporary folder, so nothing here can reach a real install.
// Usage: dotnet run --project tests/Feather.Tests [name filter]

using System.Diagnostics;
using System.IO.Compression;
using Feather.Core;

if (args is ["--make", var plain, var count])
{
    TestSim.CreatePlain(plain, int.Parse(count));
    return 0;
}
if (args is ["--make", var heavy, var number, "large"])
{
    TestSim.CreatePlain(heavy, int.Parse(number), large: true);
    return 0;
}
if (args is ["--link", var pipe])
{
    using var end = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    try { await TestLink.Serve(pipe, end.Token); } catch (OperationCanceledException) { }
    return 0;
}
if (args is ["--make", var folder])
{
    TestSim.CreateForWindow(folder);
    return 0;
}

// Answers come from files or a server on this PC. A test that asks the real GitHub would fail on some days and not on others.
GitHub.Http = new HttpClient(new OnlyThisPc());
(GitHub.Patience, GitHub.Breath) = (TimeSpan.FromSeconds(1.5), TimeSpan.FromMilliseconds(5));

var tests = new (string Name, Action<Fixture> Run)[]
{
    ("config: round-trips byte for byte", f =>
    {
        var before = File.ReadAllBytes(f.Install.ConfigPath!);
        Check.Equal(Convert.ToHexString(before), Convert.ToHexString(UserCfg.Load(f.Install.ConfigPath!).ToBytes()));
    }),
    ("config: changes one line and keeps its format", f =>
    {
        var cfg = UserCfg.Load(f.Install.ConfigPath!);
        var before = cfg.ToString().Split("\r\n");
        Check.True(cfg.Set("Graphics/Terrain/LoDFactor", "1.5"));
        var after = cfg.ToString().Split("\r\n");
        var changed = before.Zip(after).Where(p => p.First != p.Second).ToList();
        Check.Equal(1, changed.Count);
        Check.Equal("\t\tLoDFactor 1.500000", changed[0].Second);
        Check.Equal("0.500000", cfg.Get("GraphicsVR/Terrain/LoDFactor"));
    }),
    ("config: never adds keys the sim didn't write", f =>
    {
        var cfg = UserCfg.Load(f.Install.ConfigPath!);
        var before = cfg.ToString();
        Check.False(cfg.Set("Graphics/NotAThing/Quality", "1"));
        Check.Equal(before, cfg.ToString());
    }),
    ("config: rejects damaged files and unsafe values", _ =>
    {
        Check.Throws<InvalidDataException>(() => UserCfg.Parse("{Video\n\tVSync 1\n"));
        Check.Throws<InvalidDataException>(() => UserCfg.Parse("VSync 1\n}\n"));
        Check.Throws<ArgumentException>(() => UserCfg.Parse("VSync 1").Set("VSync", "1\n}"));
    }),
    ("config: keeps a byte order mark and unknown code pages", f =>
    {
        var file = Path.Combine(f.Root, "odd.opt");
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. "VSync 1\n"u8];
        File.WriteAllBytes(file, bytes);
        Check.Equal("1", UserCfg.Load(file).Get("VSync"));
        Check.Equal(Convert.ToHexString(bytes), Convert.ToHexString(UserCfg.Load(file).ToBytes()));
        bytes = [.. "Adapter \""u8, 0xCE, 0xD2, 0xB5, .. "\"\nVSync 1"u8];
        File.WriteAllBytes(file, bytes);
        Check.Equal(Convert.ToHexString(bytes), Convert.ToHexString(UserCfg.Load(file).ToBytes()));
    }),

    ("sim: finds the install and its Community folder", f =>
    {
        Check.Equal(Edition.Steam, f.Install.Edition);
        Check.True(Directory.Exists(f.Install.Community));
    }),
    ("sim: takes the Community folder someone chose", f =>
    {
        var env = f.Env;
        string At(params string[] parts) => Path.Combine([f.Root, .. parts]);
        void Settings(string folder, string packages) { Directory.CreateDirectory(folder); File.WriteAllText(Path.Combine(folder, "UserCfg.opt"), $"InstalledPackagesPath \"{packages}\"\n"); }
        // The one the sim itself names stays that install, settings and all.
        Check.Equal(f.Install, Sim.Find(env, null, f.Install.PackagesPath).Single());
        // Another one takes the mods, and the sim's settings are still the ones it found.
        Directory.CreateDirectory(At("Other drive", "Packages", "Community", "some-mod"));
        var other = At("Other drive", "Packages");
        foreach (var picked in new[] { At("Other drive"), other, Path.Combine(other, "Community"), Path.Combine(other, "Community", "some-mod") })
            Check.Equal(other, Sim.PackagesAround(env, picked));
        var moved = Sim.Find(env, null, other);
        Check.Equal((other, f.Install.ConfigPath, 1), (moved[0].PackagesPath, moved[0].ConfigPath, moved.Count));
        // Settings beside the chosen folder go before ones from elsewhere.
        Settings(At("Other drive"), other);
        Check.Equal(At("Other drive", "UserCfg.opt"), Sim.Find(env, null, other)[0].ConfigPath);
        File.Delete(At("Other drive", "UserCfg.opt"));
        // Without any settings the mods still have their place, and only a folder that exists counts.
        var bare = Env.Under(At("bare"));
        Check.Equal(new SimInstall(Edition.Custom, null, other), Sim.Find(bare, null, other).Single());
        Check.Equal(0, Sim.Find(bare, null, At("gone")).Count);
        Check.True(new Cleaner(bare, new SimInstall(Edition.Custom, null, other), new State()).Scan().Count == 0);
        Check.Equal("explorer.exe", Sim.HowToStart(new SimInstall(Edition.Custom, null, other), false, null, () => "app").FileName);
        Check.True(Sim.HowToStart(new SimInstall(Edition.Custom, null, other), false, @"C:\Steam\steam.exe", () => "app").FileName.StartsWith("steam:"));
        // A folder without one, and the older sim's, are turned down.
        Directory.CreateDirectory(At("nothing here"));
        Check.Throws<InvalidDataException>(() => Sim.PackagesAround(env, At("nothing here")));
        Directory.CreateDirectory(At("FS2020", "Community"));
        Settings(Path.Combine(env.Roaming, "Microsoft Flight Simulator"), At("FS2020"));
        Check.Throws<InvalidDataException>(() => Sim.PackagesAround(env, At("FS2020", "Community")));
    }),
    ("sim: finds nothing on a PC without it", f => Check.Equal(0, Sim.Find(Env.Under(Path.Combine(f.Root, "empty"))).Count)),
    ("sim: keeps the library out of AppData", f =>
    {
        var env = f.Env;
        var inAppData = new SimInstall(Edition.Store, "x", Path.Combine(env.Local, "Packages", Sim.StorePackage, "LocalCache", "Packages"));
        Check.Equal(Path.Combine(env.Home, "Feather Library"), Sim.DefaultLibrary(env, inAppData));
        Check.Equal(@"F:\Feather Library", Sim.DefaultLibrary(env, new SimInstall(Edition.Steam, "x", @"F:\MSFS 2024")));
    }),

    ("library: reads mods, kinds and switches", f =>
    {
        var all = f.Library.Scan();
        Check.Equal(16, all.Count);
        Check.Equal(AddonKind.Aircraft, f.Get("openjet-aircraft-a21n").Kind);
        Check.Equal(AddonKind.Livery, f.Get("brush-livery-a21n-aurora").Kind);
        Check.Equal(AddonKind.Airport, f.Get("alpine-airport-lowi").Kind);
        Check.True(f.Get("alpine-airport-lowi").Enabled);
        Check.False(f.Get("northfield-aircraft-dhc2").Enabled);
        Check.Equal(Place.Community, f.Get("quiet-toolbar-checklist").Place);
    }),
    ("library: switching on and off only touches the link", f =>
    {
        var addon = f.Get("alpine-airport-lowi");
        var link = Path.Combine(f.Install.Community, addon.Id);
        var files = Directory.GetFiles(addon.Path, "*", SearchOption.AllDirectories).Length;
        f.Library.SetEnabled(addon, false);
        Check.False(Path.Exists(link));
        Check.Equal(files, Directory.GetFiles(addon.Path, "*", SearchOption.AllDirectories).Length);
        Check.False(f.Get(addon.Id).Enabled);
        f.Library.SetEnabled(f.Get(addon.Id), true);
        Check.True(Junction.Is(link));
        Check.True(File.Exists(Path.Combine(link, "manifest.json")));
    }),
    ("library: switching off a real Community folder moves it, files intact", f =>
    {
        var addon = f.Get("skyline-landmarks-lisbon");
        f.Library.SetEnabled(addon, false);
        Check.False(Path.Exists(Path.Combine(f.Install.Community, addon.Id)));
        var moved = f.Get(addon.Id);
        Check.Equal(Place.Library, moved.Place);
        Check.Equal((0, 0), Library.Verify(moved));
    }),
    ("library: refuses to remove a real folder as if it were a link", f =>
    {
        var real = Path.Combine(f.Install.Community, "skyline-landmarks-lisbon");
        Check.Throws<IOException>(() => Junction.Remove(real));
        Check.True(Directory.Exists(real));
    }),
    ("library: remembers mods linked from elsewhere", f =>
    {
        var other = Path.Combine(f.Root, "Other Linker", "other-airport-kden");
        TestSim.WritePackage(other, "KDEN Denver", "Someone", "1.0.0", "SCENERY", ["scenery/o/kden.bgl"], 1 << 20);
        Junction.Create(Path.Combine(f.Install.Community, "other-airport-kden"), other);
        Check.Equal(Place.Elsewhere, f.Get("other-airport-kden").Place);
        f.Library.SetEnabled(f.Get("other-airport-kden"), false);
        Check.False(f.Get("other-airport-kden").Enabled);
        f.Library.SetEnabled(f.Get("other-airport-kden"), true);
        Check.True(f.Get("other-airport-kden").Enabled);
        f.Library.Delete(f.Get("other-airport-kden"));
        Check.True(Directory.Exists(other), "files managed elsewhere must stay");
    }),
    ("library: flags conflicts, only between mods that are on", f =>
    {
        Check.True(f.Get("tailwind-airport-kjfk").Problems.Any(p => p.Kind == ProblemKind.Conflict));
        f.Library.SetEnabled(f.Get("freeware-kjfk-terminal4"), false);
        Check.Equal(0, f.Get("tailwind-airport-kjfk").Problems.Count);
    }),
    ("library: flags two packages that ship the same file", f =>
    {
        TestSim.WritePackage(Path.Combine(f.Install.Community, "clash"), "Clash", "x", "1", "MISC", ["html_ui/OJ/A21N.js"], 1024);
        Check.True(f.Get("clash").Problems.Single().Others.Contains("openjet-aircraft-a21n"));
    }),
    ("library: repairs broken links and packages nested too deep", f =>
    {
        Check.Equal(2, f.Library.Repair(f.Library.Scan()).Count);
        var all = f.Library.Scan();
        Check.False(all.Any(a => a.Problems.Any(p => p.Kind is ProblemKind.BrokenLink or ProblemKind.Nested)));
        Check.True(f.Get("regional-airport-essa").Enabled);
        Check.Equal((0, 0), Library.Verify(f.Get("regional-airport-essa")));
    }),
    ("library: repairs a wrapper with the same name as its package", f =>
    {
        TestSim.WritePackage(Path.Combine(f.Install.Community, "twin", "twin"), "Twin", "x", "1", "MISC", ["a.js"], 1024);
        f.Library.Repair(f.Library.Scan());
        Check.True(f.Get("twin").Enabled);
        Check.Equal(Place.Library, f.Get("twin").Place);
    }),
    ("library: looking creates no folder, and a repair makes one when it needs it", f =>
    {
        var library = new Library(f.Install, Path.Combine(f.Root, "fresh", "library"), new State(), Files.DeleteTree);
        var addons = library.Scan();
        Check.False(Directory.Exists(library.Root));
        library.Repair(addons);
        Check.True(library.Scan().Any(a => a.Id == "regional-airport-essa" && a.Place == Place.Library && a.Enabled));
    }),
    ("library: a preset turns on exactly its mods", f =>
    {
        var preset = f.State.Presets.Single(p => p.Name == "Bush flying");
        f.Library.Repair(f.Library.Scan());
        var missing = f.Library.Apply(preset, f.Library.Scan());
        Check.Equal(0, missing.Count);
        Check.Equal(string.Join(",", preset.Addons.Order()), string.Join(",", f.Library.Scan().Where(a => a.Enabled).Select(a => a.Id).Order()));
    }),
    ("library: check finds missing and changed files", f =>
    {
        var addon = f.Get("alpine-airport-lowi");
        File.Delete(Path.Combine(addon.Path, "scenery/alpine/lowi.bgl"));
        File.WriteAllText(Path.Combine(addon.Path, "scenery/alpine/lowi-terrain.bgl"), "short");
        Check.Equal((1, 1), Library.Verify(addon));
    }),
    ("library: survives packages with broken or odd manifests", f =>
    {
        var dir = Path.Combine(f.Install.Community, "odd");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), "{ not json");
        Check.Equal(ProblemKind.BadManifest, f.Get("odd").Problems[0].Kind);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), "{ \"title\": \"Odd\\n One\", \"package_version\": 3, }", new System.Text.UTF8Encoding(true));
        Check.Equal("Odd One", f.Get("odd").Title);
    }),

    ("install: a zip with the package at any depth", f =>
    {
        var zip = f.Zip("download.zip", "pack/readme/new-airport-egll", "new-airport-egll", "EGLL London", "2.0.0");
        var staged = f.Installer.Stage(zip, f.Library.Scan());
        Check.Equal("EGLL London", staged.Packages.Single().Info.Title);
        f.Installer.Commit(staged, staged.Packages, f.Library.Scan());
        Check.True(f.Get("new-airport-egll").Enabled);
        Check.False(Directory.Exists(Path.Combine(f.Library.Root, ".staging")));
        Check.True(File.Exists(zip), "the download itself is left alone");
    }),
    ("install: an update replaces the old version and recycles it", f =>
    {
        f.State.KeepsPrevious = false;
        var zip = f.Zip("update.zip", "alpine-airport-lowi", "alpine-airport-lowi", "LOWI Innsbruck", "9.9.9");
        var staged = f.Installer.Stage(zip, f.Library.Scan());
        Check.Equal("2.0.4", staged.Packages[0].ReplacesVersion);
        f.Installer.Commit(staged, staged.Packages, f.Library.Scan());
        Check.Equal("9.9.9", f.Get("alpine-airport-lowi").Version);
        Check.Equal(1, f.Recycled.Count);
    }),
    ("install: an update takes over a real Community folder", f =>
    {
        var zip = f.Zip("lisbon.zip", "skyline-landmarks-lisbon", "skyline-landmarks-lisbon", "Lisbon Landmarks", "2.0.0");
        var staged = f.Installer.Stage(zip, f.Library.Scan());
        f.Installer.Commit(staged, staged.Packages, f.Library.Scan());
        Check.Equal(Place.Library, f.Get("skyline-landmarks-lisbon").Place);
        Check.Equal("2.0.0", f.Get("skyline-landmarks-lisbon").Version);
    }),
    ("install: files each kind of mod in its own folder", f =>
    {
        foreach (var (id, type, file, folder) in new[]
        {
            ("new-plane", "AIRCRAFT", "SimObjects/Airplanes/P/model/p.gltf", "Aircraft"), ("new-airport", "SCENERY", "scenery/a.bgl", "Airports"), ("new-hills", "SCENERY", "scenery/h.bgl", "Scenery"),
            ("new-paint", "LIVERY", "SimObjects/Airplanes/P/texture/t.dds", "Liveries"), ("new-panel", "MISC", "html_ui/p.js", "Extras"),
        })
        {
            var source = Path.Combine(f.Root, "kinds", id);
            TestSim.WritePackage(Path.Combine(source, id), id, "x", "1.0", type, [file], 2048);
            var staged = f.Installer.Stage(source, f.Library.Scan());
            f.Installer.Commit(staged, staged.Packages, f.Library.Scan());
            Check.Equal(Path.Combine(f.Library.Root, folder, id), f.Get(id).Path);
            Check.True(f.Get(id).Enabled);
        }
        // Updating keeps a mod where it already is.
        var again = f.Installer.Stage(Path.Combine(f.Root, "kinds", "new-plane"), f.Library.Scan());
        f.Installer.Commit(again, again.Packages, f.Library.Scan());
        Check.Equal(1, f.Library.Scan().Count(a => a.Id == "new-plane"));
    }),
    ("install: mods can be collected without the sim and turned on later", f =>
    {
        var root = Path.Combine(f.Root, "Early Library");
        var alone = new Library(null, root, f.State, _ => { });
        var installer = new Installer(alone);
        Check.Equal(0, alone.Scan().Count);
        var staged = installer.Stage(f.Zip("early.zip", "early-pack", "early-pack", "Early pack", "1.0"), []);
        installer.Commit(staged, staged.Packages, []);
        var early = alone.Scan().Single();
        Check.False(early.Enabled);
        Check.Throws<InvalidOperationException>(() => alone.SetEnabled(early, true));
        Check.False(Path.Exists(Path.Combine(f.Install.Community, "early-pack")));

        var later = new Library(f.Install, root, f.State, _ => { });
        later.SetEnabled(later.Scan().Single(a => a.Id == "early-pack"), true);
        Check.True(Junction.Is(Path.Combine(f.Install.Community, "early-pack")));
        alone.Delete(early);
    }),
    ("ads: blocks ad hosts and nothing a site needs", _ =>
    {
        foreach (var ad in new[] { "https://securepubads.g.doubleclick.net/tag/js/gpt.js", "https://a.pub.network/core/x.js", "https://go.ezodn.com/a.js", "https://ib.adnxs.com/ut/v3", "https://live.primis.tech/live.php" })
            Check.True(AdBlocker.IsAd(ad), ad);
        foreach (var fine in new[] { "https://flightsim.to/", "https://cdn.flightsim.to/a.jpg", "https://library.avsim.net/", "https://github.com/", "https://objects.githubusercontent.com/a.zip", "https://www.google.com/recaptcha/api.js",
            "https://accounts.google.com/", "https://discord.com/oauth2", "https://fonts.googleapis.com/css", "https://cdn-cookieyes.com/a.js", "https://notdoubleclick.net/", "https://example.com/?u=doubleclick.net/", "about:blank" })
            Check.False(AdBlocker.IsAd(fine), fine);
        Check.Equal("avsim.com", AdBlocker.SiteOf("https://www.avsim.com/x"));
        Check.True(AdBlocker.PageScript(["a\"b"]).Contains("\\u0022") || AdBlocker.PageScript(["a\"b"]).Contains("\\\""));
    }),
    ("library: sorting moves mods by kind and keeps them on", f =>
    {
        var before = f.Library.Scan();
        var on = before.Where(a => a.Enabled).Select(a => a.Id).ToList();
        f.Library.MakeFolders();
        var wrong = before.Count(a => a.Place == Place.Library && a.Path != f.Library.HomeFor(a));
        Check.True(wrong > 0, "the fixture starts unsorted");
        Check.Equal(wrong, f.Library.Sort(before));
        var after = f.Library.Scan();
        Check.Equal(string.Join(",", before.Select(a => a.Id)), string.Join(",", after.Select(a => a.Id)));
        Check.Equal(string.Join(",", on), string.Join(",", after.Where(a => a.Enabled).Select(a => a.Id)));
        Check.True(after.Where(a => a.Place == Place.Library).All(a => a.Path == f.Library.HomeFor(a)));
        Check.Equal(0, f.Library.Sort(after));
        foreach (var name in new[] { "Aircraft", "Airports", "Scenery", "Liveries", "Extras", "Tools" }) Check.True(Directory.Exists(Path.Combine(f.Library.Root, name)), name);
    }),
    ("library: a chosen name and kind survive, and tools aren't mods", f =>
    {
        f.State.Mods["alpine-airport-lowi"] = new ModChoice { Name = "Home", Kind = AddonKind.Scenery };
        var home = f.Get("alpine-airport-lowi");
        Check.Equal(("Home", AddonKind.Scenery, AddonKind.Airport), (home.Title, home.Kind, home.OwnKind));
        Check.Equal(Path.Combine(f.Library.Root, "Scenery", home.Id), f.Library.HomeFor(home));
        var count = f.Library.Scan().Count;
        TestSim.WritePackage(Path.Combine(f.Library.Root, "Tools", "some-tool", "inside"), "Not a mod", "x", "1.0", "MISC", ["a.js"], 64);
        Check.Equal(count, f.Library.Scan().Count);
        f.State.SortsMods = false;
        Check.Equal(Path.Combine(f.Library.Root, home.Id), f.Library.HomeFor(home));
    }),
    ("updates: compares versions only when that's fair", _ =>
    {
        Check.Equal(true, Versions.Newer("1.2.0", "v1.10"));
        Check.Equal(false, Versions.Newer("2.0", "2.0.0"));
        Check.Equal(false, Versions.Newer("2.1", "2.0.9"));
        Check.True(Versions.Newer("0.15.0", "2020.15.0") is null);
        Check.True(Versions.Newer("", "1.0") is null);
        Check.Equal("owner/some.mod", GitHub.RepoOf("https://github.com/owner/some.mod/releases/tag/v1"));
        Check.True(GitHub.RepoOf("https://flightsim.to/addon/1/x") is null);
        bool Fits(string from, string to) => System.Text.RegularExpressions.Regex.IsMatch(to, GitHub.PatternFor(from));
        Check.True(Fits("falcon71-kln90b-v2.3.0.zip", "falcon71-kln90b-v2.10.zip"));
        Check.False(Fits("pack-2020-v1.0.zip", "pack-2024-v1.1.zip"));
        Check.False(Fits("A380X-stable-4K.7z", "A380X-stable-8K.7z"));
    }),
    ("tools: reads uninstall commands the way Windows writes them", _ =>
    {
        Check.Equal((@"C:\Program Files\A B\unins000.exe", "/SILENT"), Tools.SplitCommand(@"""C:\Program Files\A B\unins000.exe"" /SILENT"));
        Check.Equal((@"C:\Program Files\A\un.exe", "-x"), Tools.SplitCommand(@"C:\Program Files\A\un.exe -x"));
        Check.Equal(("MsiExec.exe", "/X{1-2}"), Tools.SplitCommand("MsiExec.exe /I{1-2}"));
    }),
    ("picks: a new order every day, without code libraries or repeats", _ =>
    {
        string Item(string name, int stars, string what) => $$"""{"full_name":"o{{stars}}/{{name}}","name":"{{name}}","description":"{{what}}","stargazers_count":{{stars}},"archived":false,"pushed_at":"2026-12-20T00:00:00Z"}""";
        var page = $$"""{"items":[{{string.Join(",", Enumerable.Range(3, 20).Select(i => Item("mod-" + i, i, "A nice thing")).Append(Item("simconnect-thing", 900, "An SDK wrapper")).Append(Item("linker", 800, "Addon linker for MSFS")))}}]}""";
        var day = new DateOnly(2027, 1, 1);
        string Order(DateOnly d, int shuffle = 0) => string.Join(",", Picks.Rank([page], [page], d, shuffle).Select(p => p.Name));
        Check.Equal(20, Picks.Rank([page], [page], day).Count());
        Check.Equal(Order(day), Order(day));
        Check.True(Order(day) != Order(day.AddDays(1)) && Order(day) != Order(day, 1));
        var mod = $$"""{"items":[{{Item("real-mod", 22, "A thing")}}]}""";
        Check.Equal("real mod", Picks.Rank([mod], [page], day).First(p => p.Id is "o22/real-mod" or "o22/mod-22").Name);
        Check.True(!Order(day).Contains("simconnect") && !Order(day).Contains("linker"));
        Check.Equal(("Dash 8", "A free turboprop for the sim."), Picks.Words("<!-- x -->\n![b](https://img.shields.io/b.png)\n# **Dash 8** ![l](l.png)\n\n[Discord](https://d.gg/x)\n\nA free [turboprop](https://x.y) for the sim. It needs 4 GB."));
        Check.True(GitHub.IsMod(["a/layout.json", "a/manifest.json", "a/x.bgl", "read me.txt"]) && GitHub.IsMod(["Community/a/layout.json", "Community/a/manifest.json"]));
        Check.False(GitHub.IsMod(["setup.exe", "payload/a/layout.json", "payload/a/manifest.json"]) || GitHub.IsMod(["a/b/c/d/e/layout.json", "a/b/c/d/e/manifest.json"]) || GitHub.IsMod(["a/layout.json", "b/manifest.json"]));
        var readme = "![b](https://img.shields.io/x.png) <img src='docs/shot.png'> ![c](https://evil.example/c.png) ![d](https://github.com/o/r/blob/main/d.jpg)";
        Check.Equal("https://raw.githubusercontent.com/o/r/HEAD/docs/shot.png https://raw.githubusercontent.com/o/r/main/d.jpg", string.Join(" ", Picks.PicturesIn(readme, "o/r")));
    }),
    ("picks: downloads are checked, and a mod is recognised without fetching it all", f =>
    {
        var zip = f.Zip("remote.zip", "remote-pack", "remote-pack", "Remote", "1.0");
        var bytes = File.ReadAllBytes(zip);
        var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        free.Start();
        var port = ((System.Net.IPEndPoint)free.LocalEndpoint).Port;
        free.Stop();
        using var server = new System.Net.HttpListener { Prefixes = { $"http://localhost:{port}/" } };
        server.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await server.GetContextAsync();
                // Like GitHub's file store, which ignores "the last n bytes" and sends everything.
                var range = System.Text.RegularExpressions.Regex.Match(c.Request.Headers["Range"] ?? "", @"^bytes=(\d+)-(\d+)$");
                var part = range.Success ? bytes[int.Parse(range.Groups[1].Value)..(int.Parse(range.Groups[2].Value) + 1)] : bytes;
                if (range.Success) c.Response.StatusCode = 206;
                c.Response.ContentLength64 = part.Length;
                await c.Response.OutputStream.WriteAsync(part);
                c.Response.Close();
            }
        });
        var sum = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        Release Of(string sha) => new("1.0", DateTime.UtcNow, "remote.zip", $"http://localhost:{port}/remote.zip", bytes.Length, sha);
        var target = Path.Combine(f.Root, "got.zip");
        Check.True(GitHub.HoldsMod(Of(sum)).Result);
        GitHub.Download(Of(sum), target, null, default).Wait();
        Check.Equal(bytes.Length, (int)new FileInfo(target).Length);
        File.Delete(target);
        foreach (var bad in new[] { "00", "" }) Check.True(GitHub.Download(Of(bad), target, null, default).ContinueWith(t => t.Exception?.InnerException is InvalidDataException).Result);
        Check.False(File.Exists(target) || File.Exists(target + ".part"));
    }),
    ("state: download and ad choices are remembered", f =>
    {
        Check.True(new State().OrganisesDownloads);
        f.State.OrganisesDownloads = false;
        f.State.DownloadFolder = @"D:\Downloads";
        f.State.AdsAllowedOn.Add("flightsim.to");
        f.State.Save(f.Env);
        var back = State.Load(f.Env);
        Check.False(back.OrganisesDownloads);
        Check.Equal(@"D:\Downloads", back.DownloadFolder);
        Check.Equal("flightsim.to", back.AdsAllowedOn.Single());
    }),
    ("install: an archive inside an archive", f =>
    {
        var inner = f.Zip("inner.zip", "nested-pack", "nested-pack", "Nested pack", "1.0");
        var outer = Path.Combine(f.Root, "outer.zip");
        using (var zip = ZipFile.Open(outer, ZipArchiveMode.Create)) zip.CreateEntryFromFile(inner, "files/inner.zip");
        Check.Equal("Nested pack", f.Installer.Stage(outer, []).Packages.Single().Info.Title);
    }),
    ("install: 7z through Windows' own unpacker", f =>
    {
        var source = Path.Combine(f.Root, "seven");
        TestSim.WritePackage(Path.Combine(source, "seven-pack"), "Seven pack", "x", "1.0", "MISC", ["a.js"], 2048);
        // Windows' tar can read but not pack sparse files, so swap in an ordinary one.
        File.Delete(Path.Combine(source, "seven-pack", "a.js"));
        File.WriteAllBytes(Path.Combine(source, "seven-pack", "a.js"), new byte[2048]);
        var archive = Path.Combine(f.Root, "seven.7z");
        using (var tar = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tar.exe"), ["--format", "7zip", "-cf", archive, "-C", source, "seven-pack"]) { CreateNoWindow = true })!) tar.WaitForExit();
        var seen = 0.0;
        var staged = f.Installer.Stage(archive, [], new Inline<double>(p => seen = p));
        Check.Equal("Seven pack", staged.Packages.Single().Info.Title);
        Check.True(seen > 0.99, $"progress ended at {seen}");
    }),
    ("install: a dropped folder is copied, not moved", f =>
    {
        var folder = Path.Combine(f.Root, "Desktop", "dropped");
        TestSim.WritePackage(Path.Combine(folder, "dropped-pack"), "Dropped", "x", "1.0", "MISC", ["a.js"], 2048);
        var staged = f.Installer.Stage(folder, []);
        f.Installer.Commit(staged, staged.Packages, []);
        Check.True(f.Get("dropped-pack").Enabled);
        Check.True(Directory.Exists(Path.Combine(folder, "dropped-pack")));
    }),
    ("install: refuses archives that write outside their folder", f =>
    {
        var bad = Path.Combine(f.Root, "bad.zip");
        using (var zip = ZipFile.Open(bad, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry("../../escaped.txt").Open());
            w.Write("x");
        }
        Check.Throws<IOException>(() => f.Installer.Stage(bad, []));
        Check.Equal(0, Directory.GetFiles(f.Root, "escaped.txt", SearchOption.AllDirectories).Length);
    }),
    ("install: explains archives that are damaged or hold no mod", f =>
    {
        var junk = Path.Combine(f.Root, "junk.rar");
        File.WriteAllText(junk, "this is not an archive");
        Check.Throws<InvalidDataException>(() => f.Installer.Stage(junk, []));
        File.WriteAllBytes(Path.Combine(f.Root, "partial.7z"), []);
        Check.Throws<InvalidDataException>(() => f.Installer.Stage(Path.Combine(f.Root, "partial.7z"), []));
        var empty = Path.Combine(f.Root, "empty.zip");
        using (var zip = ZipFile.Open(empty, ZipArchiveMode.Create)) zip.CreateEntry("readme.txt");
        Check.Throws<InvalidDataException>(() => f.Installer.Stage(empty, []));
        Check.False(Directory.Exists(Path.Combine(f.Library.Root, ".staging")));
    }),

    ("tune: a 6 GB card never gets heavy textures", _ =>
    {
        foreach (var goal in Enum.GetValues<Goal>())
            Check.True(int.Parse(Tuner.Recommend(Fixture.Rtx2060, goal)["textures"]) >= 2, $"{goal}");
        Check.Equal("0", Tuner.Recommend(Fixture.Rtx2060 with { VramGB = 24 }, Goal.Balanced)["textures"]);
    }),
    ("tune: sharper never costs less than smoother", _ =>
    {
        foreach (var vram in new[] { 4.0, 6, 8, 12, 16, 24 })
        {
            var hw = Fixture.Rtx2060 with { VramGB = vram, RamGB = 64 };
            double Detail(Goal g) => double.Parse(Tuner.Recommend(hw, g)["tlod"], System.Globalization.CultureInfo.InvariantCulture);
            Check.True(Detail(Goal.Smoother) <= Detail(Goal.Balanced) && Detail(Goal.Balanced) <= Detail(Goal.Sharper), $"{vram}");
        }
    }),
    ("tune: every recommendation is one of the setting's choices", _ =>
    {
        foreach (var vram in new[] { 2.0, 6, 8, 12, 16, 24 })
        foreach (var goal in Enum.GetValues<Goal>())
        foreach (var (id, value) in Tuner.Recommend(Fixture.Rtx2060 with { VramGB = vram }, goal))
        {
            var setting = Tuner.Catalog.Single(s => s.Id == id);
            Check.True(setting.Choices.Any(c => Tuner.SameValue(c.Value, value)), $"{id}={value}");
        }
    }),
    ("tune: DLSS is only suggested for RTX cards", _ =>
        Check.False(Tuner.Recommend(Fixture.Rtx2060 with { Gpu = "Radeon RX 7800 XT", Vendor = GpuVendor.Amd }, Goal.Balanced).ContainsKey("dlss"))),
    ("tune: apply writes the plan, leaves VR alone and can be undone", f =>
    {
        var before = File.ReadAllText(f.Install.ConfigPath!);
        var plan = f.Tuner.Plan(Fixture.Rtx2060, Goal.Balanced);
        Check.Equal(0, plan.Missing.Count);
        var changes = plan.Rows.Where(r => r.Changed).ToDictionary(r => r.Setting.Id, r => r.Recommended);
        Check.True(changes.Count > 8);
        f.Tuner.Apply(changes);
        Check.Equal(0, f.Tuner.Plan(Fixture.Rtx2060, Goal.Balanced).Rows.Count(r => r.Changed));
        var cfg = UserCfg.Load(f.Install.ConfigPath!);
        Check.Equal("2", cfg.Get("Graphics/Texture/Quality"));
        Check.Equal("DLSS", cfg.Get("Video/AntiAliasing"));
        Check.Equal("Custom", cfg.Get("Graphics/Preset"));
        Check.Equal("VRMedium", cfg.Get("GraphicsVR/Preset"));
        f.Tuner.Restore(f.Tuner.Backups()[0]);
        Check.Equal(before, File.ReadAllText(f.Install.ConfigPath!));
        Check.Equal(2, f.Tuner.Backups().Count);
    }),
    ("tune: refuses values outside a setting's choices, and read-only files", f =>
    {
        var before = File.ReadAllText(f.Install.ConfigPath!);
        Check.Throws<ArgumentException>(() => f.Tuner.Apply(new Dictionary<string, string> { ["tlod"] = "99" }));
        File.SetAttributes(f.Install.ConfigPath!, FileAttributes.ReadOnly);
        Check.Throws<InvalidOperationException>(() => f.Tuner.Apply(new Dictionary<string, string> { ["tlod"] = "1.00" }));
        File.SetAttributes(f.Install.ConfigPath!, FileAttributes.Normal);
        Check.Equal(before, File.ReadAllText(f.Install.ConfigPath!));
    }),

    ("clean: suggests old shaders and nothing else", f =>
    {
        var items = f.Cleaner.Scan();
        Check.Equal("nvidia", string.Join(",", items.Where(i => i.Suggested).Select(i => i.Id)));
        Check.True(items.Single(i => i.Id == "nvidia").Old < items.Single(i => i.Id == "nvidia").Total);
    }),
    ("clean: old files go, recent ones stay", f =>
    {
        var before = f.Cleaner.Scan().Single(i => i.Id == "nvidia");
        var result = f.Cleaner.Clean("nvidia", CleanScope.Old);
        Check.Equal(before.Old, result.Freed);
        Check.Equal(before.Total - before.Old, f.Cleaner.Scan().Single(i => i.Id == "nvidia").Total);
    }),
    ("clean: a driver update makes older shaders old", f =>
    {
        Check.True(f.Cleaner.NoteDriver("1.0"));
        Check.True(f.State.DriverSince is null);
        Check.True(f.Cleaner.NoteDriver("2.0"));
        foreach (var file in Directory.GetFiles(Path.Combine(f.Env.Local, "NVIDIA", "DXCache"))) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        var item = f.Cleaner.Scan().Single(i => i.Id == "nvidia");
        Check.Equal(item.Total, item.Old);
    }),
    ("clean: aircraft saves survive", f =>
    {
        f.Cleaner.Clean("wasm", CleanScope.All);
        var wasm = Path.Combine(f.Install.DataDir!, "WASM", "MSFS2024", "openjet-aircraft-a21n");
        Check.False(File.Exists(Path.Combine(wasm, "systems.dll")));
        Check.True(File.Exists(Path.Combine(wasm, "work", "airframe-hours.ini")));
    }),
    ("clean: skips files in use and never follows links", f =>
    {
        var cache = Path.Combine(f.Env.Local, "NVIDIA", "DXCache");
        var outside = Path.Combine(f.Root, "precious");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        Junction.Create(Path.Combine(cache, "link"), outside);
        using (File.Open(Path.Combine(cache, "sample-00.nvph"), FileMode.Open, FileAccess.Read, FileShare.None))
            Check.Equal(1, f.Cleaner.Clean("nvidia", CleanScope.All).Skipped);
        Check.True(File.Exists(Path.Combine(outside, "keep.txt")));
    }),

    ("tools: reads a release and insists on its own repository", _ =>
    {
        var tool = Tools.Catalog.Single(t => t.Id == "dlss-swapper");
        string Json(string url) => $$"""{"tag_name":"v1.2","published_at":"2026-12-20T00:00:00Z","assets":[{"name":"x-portable.zip","browser_download_url":"x","size":1},{"name":"DLSS.Swapper-1.2-installer.exe","browser_download_url":"{{url}}","size":5,"digest":"sha256:ab"}]}""";
        var release = Tools.ReadRelease(tool, Json("https://github.com/beeradmoore/dlss-swapper/releases/download/v1.2/DLSS.Swapper-1.2-installer.exe"));
        Check.Equal(("1.2", "ab"), (release.Version, release.Sha256));
        Check.Throws<InvalidDataException>(() => Tools.ReadRelease(tool, Json("https://example.com/DLSS.Swapper-1.2-installer.exe")));
    }),
    ("state: survives a damaged file", f =>
    {
        var file = Path.Combine(f.Env.Data, "state.json");
        foreach (var old in Directory.EnumerateFiles(f.Env.Data, "state.json*")) File.Delete(old);
        File.WriteAllText(file, "{ nope");
        Check.Equal(0, State.Load(f.Env).Presets.Count);
        Check.True(File.Exists(file + ".unreadable"));
    }),
};

var filter = args.FirstOrDefault() ?? "";
var failed = 0;
var clock = Stopwatch.StartNew();
var selected = tests.Concat(More.Tests).Concat(LinkTests.All).Concat(SafetyTests.All).Where(t => t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
// Each test has its own folder, so they can run side by side.
Parallel.ForEach(selected, new ParallelOptions { MaxDegreeOfParallelism = 8 }, test =>
{
    using var fixture = new Fixture();
    try
    {
        var took = Stopwatch.StartNew();
        test.Run(fixture);
        Console.WriteLine($"ok    {test.Name}{(took.Elapsed.TotalSeconds > 2 ? $" ({took.Elapsed.TotalSeconds:0.0} s)" : "")}");
    }
    catch (Exception e)
    {
        Interlocked.Increment(ref failed);
        Console.WriteLine($"FAIL  {test.Name}\n      {e.GetType().Name}: {e.Message}\n{string.Join('\n', (e.StackTrace ?? "").Split('\n').Take(4))}");
    }
});
Console.WriteLine($"\n{selected.Count - failed} passed, {failed} failed in {clock.Elapsed.TotalSeconds:0.0}s");
return failed;

internal sealed class Fixture : IDisposable
{
    public static readonly Hardware Rtx2060 = new("Core i7-10700F", 8, 15.8, "RTX 2060", GpuVendor.Nvidia, 6, "32.0.16.1724", 1920, 1080, true, true);

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "feather-tests", Guid.NewGuid().ToString("N")[..8]);
    public List<string> Recycled { get; } = [];
    public Env Env { get; }
    public State State { get; }
    public SimInstall Install { get; }
    public Library Library { get; }
    public Installer Installer { get; }
    public Tuner Tuner { get; }
    public Cleaner Cleaner { get; }

    public Fixture()
    {
        Env = TestSim.Create(Root);
        State = State.Load(Env);
        Install = Sim.Find(Env).Single();
        Library = new Library(Install, State.LibraryPath!, State, Recycle);
        Installer = new Installer(Library);
        Tuner = new Tuner(Env, Install);
        Cleaner = new Cleaner(Env, Install, State);
    }

    private void Recycle(string path)
    {
        Recycled.Add(path);
        Files.DeleteTree(path);
    }

    public Addon Get(string id) => Library.Scan().Single(a => a.Id == id);

    public string Zip(string name, string inside, string id, string title, string version)
    {
        var source = Path.Combine(Root, "src-" + name);
        TestSim.WritePackage(Path.Combine(source, inside), title, "x", version, "SCENERY", [$"scenery/x/{id}.bgl"], 4096);
        var zip = Path.Combine(Root, name);
        ZipFile.CreateFromDirectory(source, zip);
        return zip;
    }

    public void Dispose() => Files.DeleteTree(Root);
}

internal sealed class Inline<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}

internal static class Check
{
    public static void Same(IEnumerable<string> expected, IEnumerable<string> actual) => Equal(string.Join(", ", expected.Order()), string.Join(", ", actual.Order()));

    public static void True(bool value, string? why = null)
    {
        if (!value) throw new Exception(why ?? "expected true");
    }

    public static void False(bool value, string? why = null) => True(!value, why ?? "expected false");

    public static void Equal<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what} expected {expected}, got {actual}");
    }

    public static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"expected {typeof(T).Name}");
    }
}
