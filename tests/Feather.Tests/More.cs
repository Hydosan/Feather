using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Feather.Core;

internal static class More
{
    private static void Package(string folder, string title, string type, string[] files, params string[] needs)
    {
        TestSim.WritePackage(folder, title, "Test", "1.0", type, files, 4096);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new
        {
            dependencies = needs.Select(n => new { name = n, package_version = "0.1.0" }),
            content_type = type, title, creator = "Test", package_version = "1.0",
        }));
    }

    private static string CrashXml(string program, string module) => $"""
        <Event xmlns="http://schemas.microsoft.com/win/2004/08/events/event"><System><Provider Name="Application Error"/><EventID>1000</EventID><TimeCreated SystemTime="2026-12-30T18:20:05.1234567Z"/></System>
        <EventData><Data Name="AppName">{program}</Data><Data Name="AppVersion">1.7.32.0</Data><Data Name="AppTimeStamp">0</Data><Data Name="ModuleName">{module}</Data></EventData></Event>
        """;

    private static void Manifest(string folder, object manifest, bool layout = true)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(manifest));
        if (layout) File.WriteAllText(Path.Combine(folder, "layout.json"), """{"content":[{"path":"a.js","size":9}]}""");
    }

    private static string Pack(string root, string name, params (string Path, string Text)[] files)
    {
        var file = Path.Combine(root, name);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        foreach (var (path, text) in files) using (var write = new StreamWriter(zip.CreateEntry(path).Open())) write.Write(text);
        return file;
    }

    public static readonly (string Name, Action<Fixture> Run)[] Tests =
    [
        ("drop: tells FS2024 mods from older ones", f =>
        {
            // What real packages say: the tools of FS2024 sign their work, and FS2020's version numbers ran far past FS2024's.
            foreach (var (builder, min, compatible, expected) in new[]
            {
                ("Microsoft Flight Simulator 2024", "1.9.24", "9.21.0.251", BuiltFor.Fs2024), ("Microsoft Flight Simulator 2024", "0.0.0", "", BuiltFor.Fs2024), ("", "1.9.24", "9.21.0.251", BuiltFor.Fs2024),
                ("", "1.39.9", "", BuiltFor.Fs2020), ("", "1.30.12.0", "", BuiltFor.Fs2020), ("", "1.9.2", "", BuiltFor.Unsaid), ("", "1.7.12", "", BuiltFor.Unsaid), ("", "", "", BuiltFor.Unsaid), ("", "soon", "", BuiltFor.Unsaid),
            })
                Check.Equal(expected, Library.SimOf(builder, min, compatible), $"{builder} {min} {compatible}");

            var look = new Inspector(Path.Combine(f.Env.Data, "looks"), f.Library.Root, f.Install.Community);
            var folder = Path.Combine(f.Root, "Desktop", "my-old-plane");
            Manifest(folder, new { title = "Old plane", creator = "x", content_type = "AIRCRAFT", package_version = "1.2", minimum_game_version = "1.37.19" });
            var seen = look.Look(folder);
            Check.Equal(("my-old-plane", "Old plane", true, true), (seen.Mods.Single().Inside, seen.Mods[0].Mod.Title, seen.CanInstall, seen.IsSure));
            Check.Equal(Fit.Older, Verdict.On(seen.Mods[0].Mod).Fit);
            Check.Equal("my-old-plane", Inspector.Of(f.Installer.Stage(folder, [])).Mods.Single().Inside);

            var bare = Path.Combine(f.Root, "Desktop", "bare");
            Manifest(bare, new { title = "Bare", package_version = "1.0", builder = "Microsoft Flight Simulator 2024" }, layout: false);
            Check.Equal(Fit.Unusable, Verdict.On(look.Look(bare).Mods.Single().Mod).Fit);
        }),
        ("drop: looks into a zip without unpacking it", f =>
        {
            var room = Path.Combine(f.Env.Data, "looks");
            var look = new Inspector(room, f.Library.Root, f.Install.Community);
            var manifest = """{"title":"Small field","creator":"x","content_type":"SCENERY","package_version":"2.0","minimum_game_version":"1.9.24","builder":"Microsoft Flight Simulator 2024"}""";
            var layout = """{"content":[{"path":"scenery/big.bgl","size":5000000},{"path":"ContentInfo/small-field/Thumbnail.jpg","size":3}]}""";
            var zip = Pack(f.Root, "field.zip", ("pack/small-field/manifest.json", manifest), ("pack/small-field/layout.json", layout), ("pack/small-field/scenery/big.bgl", "x"), ("pack/small-field/ContentInfo/small-field/Thumbnail.jpg", "jpg"), ("__MACOSX/pack/manifest.json", "{}"));
            var found = look.Look(zip).Mods.Single();
            Check.Equal(("pack/small-field", "small-field", "Small field", 5000003L, Fit.Good), (found.Inside, found.Mod.Id, found.Mod.Title, found.Mod.Size, Verdict.On(found.Mod).Fit));
            Check.True(File.Exists(found.Mod.Thumb), "its picture is there to show");
            Check.Equal(0, Directory.EnumerateFiles(room, "*.bgl", SearchOption.AllDirectories).Count());
            Check.Equal(found.Inside, Inspector.Of(f.Installer.Stage(zip, [])).Mods.Single().Inside);
            look.Forget();
            Check.False(Directory.Exists(room));

            // Packed without its own folder.
            var loose = Pack(f.Root, "loose-field.zip", ("manifest.json", manifest), ("layout.json", layout));
            Check.Equal("loose-field", look.Look(loose).Mods.Single().Inside);
            Check.Equal("loose-field", f.Installer.Stage(loose, []).Packages.Single().Info.Id);
            // Several versions of one mod.
            var both = Pack(f.Root, "both.zip", ("4k/small-field/manifest.json", manifest), ("8k/small-field/manifest.json", manifest));
            Check.Equal("4k/small-field,8k/small-field", string.Join(",", look.Look(both).Mods.Select(m => m.Inside)));
            // An archive in an archive has to be unpacked to know.
            var outer = Pack(f.Root, "outer-drop.zip", ("files/inner.7z", "x"));
            Check.Equal((true, false), (look.Look(outer).CanInstall, look.Look(outer).IsSure));
            look.Forget();
        }),
        ("drop: turns away what isn't a mod, and says why", f =>
        {
            var look = new Inspector(Path.Combine(f.Env.Data, "looks"), f.Library.Root, f.Install.Community);
            void No(string source, string why)
            {
                var seen = look.Look(source);
                Check.True(seen.Refusal?.Contains(why) == true, $"{Path.GetFileName(source)}: {seen.Refusal ?? "it would be installed"}");
            }
            var folder = Path.Combine(f.Root, "Desktop");
            Directory.CreateDirectory(Path.Combine(folder, "nothing"));
            File.WriteAllText(Path.Combine(folder, "setup.exe"), "x");
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");
            File.WriteAllText(Path.Combine(folder, "view.png"), "x");
            File.WriteAllText(Path.Combine(folder, "half.zip"), "PK, and then the connection dropped");
            No(Path.Combine(folder, "setup.exe"), "a program");
            No(Path.Combine(folder, "notes.txt"), "isn't a mod");
            No(Path.Combine(folder, "view.png"), "a picture");
            No(Path.Combine(folder, "half.zip"), "damaged");
            No(Path.Combine(folder, "nothing"), "empty");
            No(Path.Combine(folder, "gone"), "isn't there");
            No(Path.GetPathRoot(f.Root)!, "whole drive");
            No(f.Library.Root, "Feather folder itself");
            No(f.Root, "Feather folder itself");
            No(f.Install.Community, "Community folder");
            No(f.Get("alpine-airport-lowi").Path, "already in your library");
            No(Pack(f.Root, "xplane.zip", ("Plane/plane.acf", "x"), ("Plane/objects/a.obj", "x")), "X-Plane");
            No(Pack(f.Root, "fsx.zip", ("SimObjects/Airplanes/Old/aircraft.cfg", "x"), ("SimObjects/Airplanes/Old/model/old.mdl", "x")), "FSX");
            No(Pack(f.Root, "source.zip", ("repo-main/PackageDefinitions/a.xml", "x"), ("repo-main/PackageSources/a.bgl", "x")), "source of a mod");
            No(Pack(f.Root, "tool.zip", ("Tool/Tool.exe", "x"), ("Tool/readme.txt", "x")), "holds a program");
            No(Pack(f.Root, "extension.zip", ("manifest.json", """{"name":"Clock","manifest_version":3}"""), ("a.js", "x")), "not one from Flight Simulator");
            No(Pack(f.Root, "many.zip", [.. Enumerable.Range(0, 12).Select(i => ($"{i}.zip", "x"))]), "12 archives");
            // A folder that is far too large to be one mod is given up on, instead of searched for minutes.
            var wide = Path.Combine(f.Root, "wide");
            for (var i = 0; i < 60; i++) Directory.CreateDirectory(Path.Combine(wide, i.ToString()));
            look = new Inspector(Path.Combine(f.Env.Data, "looks"), f.Library.Root, f.Install.Community) { MostFolders = 50 };
            No(wide, "too much");
        }),
        ("flights: compares a crash with the last good flight", f =>
        {
            var log = new Logbook(f.Env);
            var start = new DateTime(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc);
            var good = log.Begin(start, "Airliners", "TLOD 100", new() { ["a"] = "1.0", ["b"] = "1.0", ["c"] = "1.0" });
            (good.Ending, good.End) = (Ending.Fine, start.AddHours(2));
            var crash = log.Begin(start.AddDays(1), "Airliners", "TLOD 100", new() { ["a"] = "1.1", ["b"] = "1.0", ["d"] = "3.0" });
            crash.Ending = Ending.Crashed;
            log.Save();

            var again = new Logbook(f.Env);
            again.Load();
            Check.Equal(2, again.Sessions.Count);
            Check.Equal(TimeSpan.FromHours(2), again.Sessions[1].Length);
            Check.Equal("a: Updated from 1.0 to 1.1, d: Turned on since your last good flight", string.Join(", ", again.ChangedSinceGood(again.Sessions[0])!.Select(c => $"{c.Id}: {c.What}")));
            Check.True(again.ChangedSinceGood(again.Sessions[1]) is null, "nothing came before the first");
            // The last good flight keeps its mods through a long run of crashes.
            for (var i = 0; i < 30; i++) again.Begin(start.AddDays(2 + i), null, null, new() { ["a"] = "1.1" }).Ending = Ending.Crashed;
            again.Save();
            Check.True(again.Sessions.Single(s => s.Ending == Ending.Fine).Mods is not null);
            Check.True(again.Sessions.Count(s => s.Mods is not null) < 15);
            File.WriteAllText(Path.Combine(f.Env.Data, "flights.json"), "[ nope");
            again.Load();
            Check.Equal(0, again.Sessions.Count);
        }),
        ("flights: reads Windows' note of a crash", _ =>
        {
            var crash = Crashes.Read(CrashXml(Crashes.SimProgram, "nvwgf2umx.dll"), Crashes.SimProgram)!;
            Check.Equal(("nvwgf2umx.dll", false, new DateTime(2026, 12, 30, 18, 20, 5)), (crash.Module, crash.Hung, crash.At.AddTicks(-(crash.At.Ticks % TimeSpan.TicksPerSecond))));
            Check.True(Crashes.Read(CrashXml("explorer.exe", "x.dll"), Crashes.SimProgram) is null);
            // The real log on this PC opens and can be searched.
            Crashes.Find("no-such-program.exe", DateTime.UtcNow.AddDays(-30));
        }),
        ("crash helper: finds the cause whichever mod it is", _ =>
        {
            foreach (var count in new[] { 1, 2, 3, 8, 13, 100 })
            {
                var on = Enumerable.Range(0, count).Select(i => $"mod{i}").ToList();
                foreach (var changed in new string[][] { [], ["mod0"], ["mod0", "mod2"] })
                    for (var bad = -1; bad < count; bad++)
                    {
                        var hunt = Hunt.Begin(on, changed);
                        while (!hunt.IsDone)
                        {
                            Check.True(hunt.Tries < 14, "too many tries");
                            Check.True(hunt.Left > 0);
                            Check.Equal(hunt.On.Count, hunt.On.Distinct().Count());
                            hunt.Answer(crashed: bad < 0 || hunt.On.Contains($"mod{bad}"));
                            // It has to survive Feather closing between two starts.
                            hunt = JsonSerializer.Deserialize<Hunt>(JsonSerializer.Serialize(hunt))!;
                        }
                        Check.Equal(bad < 0 ? null : $"mod{bad}", hunt.Cause);
                        Check.Equal(count, hunt.Before.Count);
                    }
            }
            Check.True(Hunt.Begin([], []).IsDone);
        }),
        ("crash helper: says so when nothing crashes any more", _ =>
        {
            var hunt = Hunt.Begin(["a", "b", "c", "d"], []);
            while (!hunt.IsDone) hunt.Answer(crashed: false);
            // The last one standing is only a guess, and it's the only one that wasn't tried.
            Check.True(hunt.Cause is not null);
            Check.Equal(3, hunt.Cleared.Count);
        }),
        ("frames: counts whole seconds of flying only", _ =>
        {
            var meter = new FrameMeter();
            void Run(double from, double to, int fps) { for (var t = from; t < to; t += 1.0 / fps) meter.Frame(t + 0.0001); }
            Run(0, 10, 200); // In the menus.
            meter.Flying(true);
            Run(10, 29, 50);
            Check.True(meter.Result is null, "too short to say anything");
            Run(29, 48, 50);
            Run(48, 51, 20);
            meter.Flying(false);
            Run(51, 60, 200);
            Check.Equal(20d, meter.Result!.Value.Steady);
            Check.True(meter.Result.Value.Average is > 46 and < 50, $"{meter.Result}");
        }),
        ("frames: talks to the sim's data link", _ =>
        {
            var pipe = $"feather-test-{Guid.NewGuid():N}";
            var seen = new List<(uint Kind, int Size)>();
            var server = Task.Run(async () =>
            {
                await using var stream = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await stream.WaitForConnectionAsync();
                while (seen.Count < 8)
                {
                    var head = new byte[16];
                    await stream.ReadExactlyAsync(head);
                    var size = BinaryPrimitives.ReadInt32LittleEndian(head);
                    await stream.ReadExactlyAsync(new byte[size - 16]);
                    seen.Add((BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8)), size));
                }
                async Task Send(int kind, params byte[][] parts)
                {
                    var body = parts.SelectMany(p => p).ToArray();
                    byte[] whole = [.. BitConverter.GetBytes(body.Length + 12), .. BitConverter.GetBytes(5), .. BitConverter.GetBytes(kind), .. body];
                    // Split in two, the way a pipe may deliver it.
                    await stream.WriteAsync(whole.AsMemory(0, 7));
                    await stream.FlushAsync();
                    await stream.WriteAsync(whole.AsMemory(7));
                }
                byte[] I(int value) => BitConverter.GetBytes(value);
                async Task Aircraft(double lat) => await Send(8, I(1), I(0), I(1), I(0), I(1), I(1), I(3), [.. Encoding.UTF8.GetBytes("Cessna 172 Skyhawk").Concat(new byte[256]).Take(256)], BitConverter.GetBytes(lat), BitConverter.GetBytes(-9.1));
                await Send(2, new byte[296]);
                await Send(4, I(0), I(2), I(1)); // The flight begins.
                await Aircraft(38.70);
                await Aircraft(38.71);
                await Aircraft(45.00); // Moved on the map.
                await Aircraft(45.01);
                for (var i = 0; i < 30; i++) await Send(7, I(0), I(1), I(0), BitConverter.GetBytes(60f), BitConverter.GetBytes(1f));
                await Send(3);
            });
            var link = new SimLink();
            Check.True(link.Listen(pipe, default).Wait(TimeSpan.FromSeconds(20)));
            server.Wait();
            Check.Equal("F0000001:296, F0000017:276, F0000017:276, F0000017:276, F000000C:544, F000000C:544, F000000C:544, F000000E:48", string.Join(", ", seen.Select(s => $"{s.Kind:X8}:{s.Size}")));
            Check.Equal("Cessna 172 Skyhawk", link.Aircraft);
            Check.True(link.Miles is > 1.1 and < 1.3, $"{link.Miles}");
            Check.False(link.IsLinked || link.IsFlying);
            Check.False(new SimLink().Listen(pipe + "-none", default).Result);
        }),

        ("updates: finds a newer Feather only in its own project", f =>
        {
            var folder = Path.Combine(f.Env.Data, "releases");
            Directory.CreateDirectory(folder);
            string Answer(string tag, string file) => $$"""{"tag_name":"{{tag}}","published_at":"2027-01-02T00:00:00Z","assets":[{"name":"{{file}}","browser_download_url":"https://github.com/some/feather/releases/download/{{tag}}/{{file}}","size":5,"digest":"sha256:ab"}]}""";
            Release? At(string version, string? repo = "some/feather")
            {
                var self = new SelfUpdate(f.Env, new GitHub(f.Env), repo, version);
                return self.Look().Result.Release is { } newest && self.IsNewer(newest) ? newest : null;
            }
            OnlyThisPc.Answers["https://github.com/some/feather/releases/latest/download/feather.json"] = _ => new(System.Net.HttpStatusCode.NotFound);
            var kept = Path.Combine(folder, "some-feather.json");
            File.WriteAllText(kept, Answer("v0.4.0", "Feather-Setup.exe"));
            Check.Equal("0.4.0", At("0.3.0")?.Version.TrimStart('v'));
            Check.True(At("0.4.0") is null, "the same version");
            Check.True(At("0.10.0") is null, "an older version");
            Check.True(At("0.3.0", null) is null, "no project to look in");
            File.WriteAllText(kept, Answer("v0.4.0", "Something-Else.exe"));
            Check.True(At("0.3.0") is null, "another file");
            File.WriteAllText(kept, "{}");
            Check.True(At("0.3.0") is null, "no releases yet");
        }),

        ("picks: a mod's own picture is read from a released zip without fetching the rest", f =>
        {
            var picture = new byte[90_000];
            new Random(4).NextBytes(picture);
            byte[] Zip(CompressionLevel how, string name)
            {
                var all = new MemoryStream();
                using (var zip = new ZipArchive(all, ZipArchiveMode.Create, leaveOpen: true))
                {
                    void Put(string file, byte[] bytes) { using var to = zip.CreateEntry(file, how).Open(); to.Write(bytes); }
                    Put("one/manifest.json", "{}"u8.ToArray());
                    Put("one/layout.json", "{}"u8.ToArray());
                    Put("one/SimObjects/big.bin", new byte[3_000_000].Select((_, n) => (byte)(n * 31 >> 3)).ToArray());
                    Put(name, picture);
                }
                return all.ToArray();
            }
            using var web = new Ranged();
            {
                byte[]? Peek(byte[] file, string as_ = "one.zip")
                {
                    (web.All, web.Sent) = (file, 0);
                    return GitHub.Peek(new Release("1.0", DateTime.UtcNow, as_, web.Address + "one.zip", file.Length, ""), n => n.EndsWith("Thumbnail.jpg")).Result;
                }
                foreach (var how in new[] { CompressionLevel.Optimal, CompressionLevel.NoCompression })
                {
                    Check.True(Peek(Zip(how, "one/ContentInfo/one/Thumbnail.jpg")) is { } found && found.SequenceEqual(picture), $"the same picture, {how}");
                    Check.True(web.Sent < 400_000, $"only a part was fetched, {web.Sent}");
                }
                Check.True(Peek(Zip(CompressionLevel.Fastest, "one/readme.txt")) is null, "no picture inside");
                Check.True(Peek(new byte[5000]) is null, "not a zip at all");
                Check.True(Peek(Zip(CompressionLevel.Fastest, "one/Thumbnail.jpg"), "one.7z") is null, "only zips can be read in parts");
            }
        }),
        ("picks: one project whose download is gone doesn't empty the list", f =>
        {
            var folder = Path.Combine(f.Env.Data, "releases");
            Directory.CreateDirectory(folder);
            string Repo(string name) => $$"""{"full_name":"some/{{name}}","name":"{{name}}","description":"A small airport","stargazers_count":9,"archived":false,"pushed_at":"2027-01-01T00:00:00Z"}""";
            string Release(string name) => $$"""{"tag_name":"v1","published_at":"2027-01-01T00:00:00Z","assets":[{"name":"{{name}}.zip","browser_download_url":"https://github.com/some/{{name}}/releases/download/v1/{{name}}.zip","size":5,"digest":"sha256:ab"}]}""";
            File.WriteAllText(Path.Combine(folder, "popular-mods.json"), $$"""{"items":[{{Repo("one")}},{{Repo("gone")}},{{Repo("two")}}]}""");
            foreach (var topic in new[] { "msfs2024", "msfs2020" }) File.WriteAllText(Path.Combine(folder, $"popular-{topic}.json"), "{}");
            foreach (var name in new[] { "one", "gone", "two" }) File.WriteAllText(Path.Combine(folder, $"some-{name}.json"), Release(name));
            LiveList With(Func<Release, Exception?> problem) => new Picks(f.Env, new GitHub(f.Env)) { Opens = (release, _) => problem(release) is { } e ? Task.FromException<bool>(e) : Task.FromResult(true) }.Live(new(2027, 1, 2)).Result;

            var offline = With(_ => new HttpRequestException("no connection"));
            Check.Equal(3, offline.Picks.Count);
            Check.True(offline.Limited is not null && offline.Picks.All(p => !p.Installs), "without a connection they still show, with their page");
            var list = With(r => r.File == "gone.zip" ? new HttpRequestException("gone", null, System.Net.HttpStatusCode.NotFound) : null);
            Check.Equal("some/one some/two", string.Join(' ', list.Picks.Select(p => p.Repo).Order()));
            Check.True(list.Limited is null && list.Picks.All(p => p.Installs), "the others install as usual");
        }),

        ("library: warns about a mod that needs another", f =>
        {
            Package(Path.Combine(f.Library.Root, "needs-off"), "Needs off", "SCENERY", ["scenery/a/a.bgl"], "alpine-airstrip-lfkc", "asobo-vcockpits-instruments", "fs-base-ui", "my-marketplace-thing");
            Package(Path.Combine(f.Library.Root, "needs-gone"), "Needs gone", "SCENERY", ["scenery/a/b.bgl"], "someone-library");
            Directory.CreateDirectory(Path.Combine(f.Install.PackagesPath, "Official2024", "OneStore", "my-marketplace-thing"));
            File.WriteAllText(Path.Combine(f.Install.PackagesPath, "Official2024", "OneStore", "my-marketplace-thing", "manifest.json"), """{"title":"Bought scenery","content_type":"SCENERY"}""");
            Directory.CreateDirectory(Path.Combine(f.Install.PackagesPath, "Official2024", "OneStore", "asobo-aircraft-c172"));
            File.WriteAllText(Path.Combine(f.Install.PackagesPath, "Official2024", "OneStore", "asobo-aircraft-c172", "manifest.json"), """{"title":"C172","content_type":"AIRCRAFT"}""");
            Check.Equal(0, f.Get("needs-off").Problems.Count); // Off, so nothing is wrong yet.
            f.Library.SetEnabled(f.Get("needs-off"), true);
            f.Library.SetEnabled(f.Get("needs-gone"), true);
            var off = f.Get("needs-off").Problems.Single();
            Check.Equal((ProblemKind.NeedsOff, "alpine-airstrip-lfkc"), (off.Kind, off.Others!.Single()));
            Check.Equal(ProblemKind.NeedsMissing, f.Get("needs-gone").Problems.Single().Kind);
            f.Library.SetEnabled(f.Get("alpine-airstrip-lfkc"), true);
            Check.Equal(0, f.Get("needs-off").Problems.Count);

            // What was bought in the sim is listed, without the sim's own parts, and can't be changed.
            var bought = f.Library.Marketplace().Single();
            Check.Equal(("Bought scenery", Place.Marketplace), (bought.Title, bought.Place));
            f.Library.SetEnabled(bought, false);
            f.Library.Delete(bought);
            Check.Equal(0, f.Library.SetAside([bought]).Count);
            Check.True(Directory.Exists(bought.Path));
        }),
        ("library: knows the folder only FS2024 reads", f =>
        {
            Directory.CreateDirectory(f.Install.Community2024);
            Package(Path.Combine(f.Install.Community2024, "only-2024"), "Only 2024", "SCENERY", ["scenery/a/c.bgl"]);
            var addon = f.Get("only-2024");
            Check.Equal((Place.Community, true), (addon.Place, addon.Enabled));
            f.Library.SetEnabled(addon, false);
            Check.False(Path.Exists(Path.Combine(f.Install.Community2024, "only-2024")));
            f.Library.SetEnabled(f.Get("only-2024"), true);
            // It goes back where it came from, and the other folder stays as it was.
            Check.True(Junction.Is(Path.Combine(f.Install.Community2024, "only-2024")));
            Check.False(Path.Exists(Path.Combine(f.Install.Community, "only-2024")));
            f.Library.SetEnabled(f.Get("only-2024"), false);
            f.Library.SetEnabled(f.Get("alpine-airstrip-lfkc"), true);
            Check.True(Junction.Is(Path.Combine(f.Install.Community, "alpine-airstrip-lfkc")));
        }),
        ("library: puts liveries with their aircraft", f =>
        {
            Package(Path.Combine(f.Library.Root, "livery-old"), "Old style", "LIVERY", ["SimObjects/Airplanes/Test_A21N_Blue/aircraft.cfg"]);
            File.WriteAllText(Path.Combine(f.Library.Root, "livery-old", "SimObjects", "Airplanes", "Test_A21N_Blue", "aircraft.cfg"), "[VERSION]\r\nmajor = 1\r\n[VARIATION]\r\nbase_container = \"..\\OJ_A21N\" ; the base\r\n");
            Package(Path.Combine(f.Library.Root, "livery-new"), "New style", "LIVERY", ["SimObjects/Airplanes/NF_C208/liveries/test/red/livery.cfg"]);
            Package(Path.Combine(f.Library.Root, "livery-other"), "Other", "LIVERY", ["SimObjects/Airplanes/Nobody/liveries/test/red/livery.cfg"]);
            var all = f.Library.Scan();
            var wardrobe = Library.Wardrobe(all);
            Check.Equal("openjet-aircraft-a21n", wardrobe["livery-old"]);
            Check.Equal("northfield-aircraft-c208", wardrobe["livery-new"]);
            Check.False(wardrobe.ContainsKey("livery-other"));
        }),
        ("library: goes back to the version before an update, and forward again", f =>
        {
            void Install(string version)
            {
                var staged = f.Installer.Stage(f.Zip($"v{version}.zip", "roll-pack", "roll-pack", "Roll pack", version), f.Library.Scan());
                f.Installer.Commit(staged, staged.Packages, f.Library.Scan());
            }
            Install("1.0");
            Check.True(f.Library.PreviousVersion("roll-pack") is null);
            Check.Throws<InvalidOperationException>(() => f.Library.RollBack(f.Get("roll-pack")));
            Install("2.0");
            Check.Equal("1.0", f.Library.PreviousVersion("roll-pack"));
            Check.Equal(0, f.Recycled.Count);
            f.Library.RollBack(f.Get("roll-pack"));
            Check.Equal(("1.0", true), (f.Get("roll-pack").Version, f.Get("roll-pack").Enabled));
            Check.Equal("2.0", f.Library.PreviousVersion("roll-pack"));
            f.Library.RollBack(f.Get("roll-pack"));
            Check.Equal("2.0", f.Get("roll-pack").Version);
            Install("3.0");
            Check.Equal("2.0", f.Library.PreviousVersion("roll-pack"));
            Check.Equal(1, f.Recycled.Count); // Only one version is kept.

            f.Cleaner.Library = f.Library.Root;
            Check.True(f.Cleaner.Scan().Any(i => i.Id == "previous"));
            f.Cleaner.Clean("previous", CleanScope.All);
            Check.True(f.Library.PreviousVersion("roll-pack") is null);
            Check.Equal("3.0", f.Get("roll-pack").Version);
            f.State.KeepsPrevious = false;
            Install("4.0");
            Check.True(f.Library.PreviousVersion("roll-pack") is null);
        }),
        ("library: brings removed mods back just as they were", f =>
        {
            var outside = Path.Combine(f.Root, "Other linker", "linked-elsewhere");
            Package(outside, "Linked elsewhere", "SCENERY", ["scenery/a/e.bgl"]);
            Junction.Create(Path.Combine(f.Install.Community, "linked-elsewhere"), outside);
            string Picture() => string.Join("\n", f.Library.Scan().Select(a => $"{a.Id} {a.Path} {a.Place} {a.Enabled}"));
            var before = Picture();
            string[] chosen = ["openjet-aircraft-a21n", "alpine-airstrip-lfkc", "skyline-landmarks-lisbon", "linked-elsewhere"];
            var aside = f.Library.SetAside(f.Library.Scan().Where(a => chosen.Contains(a.Id)));
            Check.Equal(0, f.Library.Scan().Count(a => chosen.Contains(a.Id)));
            Check.True(Directory.Exists(outside), "another program's files are left alone");
            f.Library.PutBack(aside);
            Check.Equal(before, Picture());
            Check.Equal(0, f.Recycled.Count);

            f.Library.SetAside(f.Library.Scan().Where(a => chosen.Contains(a.Id)));
            f.Library.ClearAside();
            Check.Equal(3, f.Recycled.Count);
            Check.True(Directory.Exists(outside));
            Check.Equal(0, f.Library.Scan().Count(a => chosen.Contains(a.Id)));
            f.Library.ClearAside();
        }),

        ("sim: starts quickly when asked", f =>
        {
            var steam = Path.Combine(f.Root, "steam.exe");
            File.WriteAllText(steam, "");
            var onSteam = f.Install with { Edition = Edition.Steam };
            var quick = Sim.HowToStart(onSteam, true, steam, () => "app");
            Check.Equal((steam, "-applaunch 2537590 -FastLaunch"), (quick.FileName, string.Join(' ', quick.ArgumentList)));
            Check.Equal("steam://rungameid/2537590", Sim.HowToStart(onSteam, false, steam, () => "app").FileName);
            Check.Equal("steam://rungameid/2537590", Sim.HowToStart(onSteam, true, steam + "x", () => "app").FileName);
            var store = Sim.HowToStart(f.Install with { Edition = Edition.Store }, true, steam, () => "app");
            Check.Equal((@"shell:AppsFolder\app", "-FastLaunch"), (store.FileName, store.Arguments));
            Check.Equal("explorer.exe", Sim.HowToStart(f.Install with { Edition = Edition.Store }, false, steam, () => "app").FileName);
        }),
        ("sim: finds your own screenshots and no other game's", f =>
        {
            var captures = Path.Combine(f.Env.Videos, "Captures");
            Directory.CreateDirectory(captures);
            foreach (var (name, days) in new[] { ("Microsoft Flight Simulator 2024 1.png", 2), ("Other Game 2.png", 1), ("Microsoft Flight Simulator 2024 3.mp4", 0), ("Microsoft Flight Simulator 2024 4.jpg", 3) })
            {
                File.WriteAllText(Path.Combine(captures, name), "x");
                File.SetLastWriteTimeUtc(Path.Combine(captures, name), DateTime.UtcNow.AddDays(-days));
            }
            Check.Equal("Microsoft Flight Simulator 2024 1.png|Microsoft Flight Simulator 2024 4.jpg", string.Join('|', Sim.Screenshots(f.Env, f.Install, 10).Select(Path.GetFileName)));
            Check.Equal(1, Sim.Screenshots(f.Env, f.Install, 1).Count);
        }),

        ("updates: follow a release that keeps its name", _ =>
        {
            string Json(string updated) => $$"""{"tag_name":"assets/msfs2024/stable","published_at":"2025-02-01T00:00:00Z","body":"## What's new\n* Fixed the **flaps** lever by @someone in https://github.com/x/y/pull/1\n* Better [lights](https://x.test)\n\n**Full Changelog**: https://github.com/x","assets":[{"name":"A32NX-stable.7z","updated_at":"{{updated}}","browser_download_url":"https://github.com/flybywiresim/aircraft/releases/download/assets/msfs2024/stable/A32NX-stable.7z","size":5,"digest":"sha256:ab"}]}""";
            var old = GitHub.Find("flybywiresim/aircraft", @"^A32NX-stable\.7z$", Json("2026-10-02T08:00:00Z"))!;
            var fresh = GitHub.Find("flybywiresim/aircraft", @"^A32NX-stable\.7z$", Json("2026-12-02T08:00:00Z"))!;
            Check.Equal("2026-10-02", old.Version);
            Check.True(Versions.Newer(old.Version, fresh.Version) == true);
            Check.Equal("\u2022 Fixed the flaps lever\n\u2022 Better lights", fresh.ShortNews);
            Check.True(Picks.Essentials.Where(p => p.Repo == "flybywiresim/aircraft").All(p => p.Tag!.Contains("msfs2024")));
        }),
        ("flight: reads a SimBrief plan and the weather", f =>
        {
            var plan = FlightPlan.Read("""
                {"params":{"time_generated":"1798800000"},"general":{"icao_airline":"TAP","flight_number":"1358","initial_altitude":"36000","route_distance":"870","route":"IXIDA DCT"},
                 "origin":{"icao_code":"LPPT","name":"LISBON","plan_rwy":"20"},"destination":{"icao_code":"EGLL","name":"HEATHROW","plan_rwy":"27L"},"alternate":{"icao_code":"EGKK"},
                 "aircraft":{"icaocode":"A20N","name":"A320-251N"},"times":{"est_time_enroute":"8100","sched_out":"1798810000"}}
                """);
            Check.Equal(("TAP1358", "LPPT", "Lisbon", "27L", 36000, 870), (plan.Number, plan.From.Code, plan.From.Name, plan.To.Runway, plan.Cruise, plan.Miles));
            Check.Equal(TimeSpan.FromMinutes(135), plan.Air);
            plan.Save(f.Env);
            Check.Equal(plan, FlightPlan.Load(f.Env));
            FlightPlan.Forget(f.Env);
            Check.True(FlightPlan.Load(f.Env) is null);
            Check.Throws<InvalidDataException>(() => FlightPlan.Read("""{"origin":[],"alternate":{}}"""));

            var weather = Weather.Read("""
                [{"icaoId":"LPPT","obsTime":1798800000,"temp":14.6,"wdir":200,"wspd":14,"wgst":26,"visib":"6+","rawOb":"LPPT 010000Z","fltCat":"MVFR","clouds":[{"cover":"FEW","base":900},{"cover":"BKN","base":1800},{"cover":"OVC","base":4000}]},
                 {"icaoId":"EGLL","obsTime":1798800000,"temp":null,"wdir":"VRB","wspd":3,"visib":10,"rawOb":"EGLL","clouds":[{"cover":"CAVOK"}]},
                 {"icaoId":"EGKK","obsTime":1798800000,"temp":-2,"wdir":0,"wspd":0,"rawOb":"EGKK","clouds":[]}]
                """);
            Check.Equal(("200\u00B0 at 14 kt, gusts 26", 15), (weather["LPPT"].Wind, weather["LPPT"].Celsius));
            Check.True(weather["LPPT"].Sky.StartsWith("Ceiling 1"), weather["LPPT"].Sky);
            Check.Equal(("Variable at 3 kt", "No low cloud"), (weather["egll"].Wind, weather["EGLL"].Sky));
            Check.Equal("Calm", weather["EGKK"].Wind);
        }),

        ("backup: moves everything to another PC and trusts nothing in it", f =>
        {
            var pictures = Path.Combine(f.Env.Data, "pictures");
            Directory.CreateDirectory(pictures);
            File.WriteAllText(Path.Combine(pictures, "a.png"), "picture");
            f.State.Pictures = new() { ["good"] = "a.png", ["bad"] = @"..\..\evil.exe" };
            f.State.Mods = new() { ["good"] = new ModChoice { Name = "Mine", Page = "https://flightsim.to/file/1" }, ["bad"] = new ModChoice { Page = "file:///C:/Windows/System32/calc.exe" } };
            f.State.Tools = new() { ["own-1"] = new ToolChoice { Name = "Gone", Path = @"Q:\gone.exe", Starts = true }, ["own-2"] = new ToolChoice { Name = "Here", Path = Environment.ProcessPath, Starts = true }, ["volanta"] = new ToolChoice { Starts = true } };
            f.State.Elsewhere = [@"C:\somewhere"];
            f.State.DownloadFolder = @"Q:\Downloads";
            var file = Path.Combine(f.Root, "my.feather");
            new Bundle { State = f.State, Graphics = new() { ["tlod"] = "1.50" }, Mods = [new("good", "Mine", "1.0", "https://flightsim.to/file/1", true)] }.Save(file, pictures);

            var bundle = Bundle.Read(file);
            Check.Equal("1.50", bundle.Graphics["tlod"]);
            Check.Equal("Mine", bundle.Mods.Single().Title);
            var here = new State { LibraryPath = @"D:\Mine", DriverVersion = "9" };
            var state = bundle.For(here);
            Check.Equal((@"D:\Mine", "9", true, 3), (state.LibraryPath!, state.DriverVersion!, state.IsSetUp, state.Presets.Count));
            Check.Same(["good"], state.Pictures.Keys);
            Check.Equal("https://flightsim.to/file/1", state.Mods["good"].Page!);
            Check.True(state.Mods["bad"].Page is null);
            Check.Same(["own-2", "volanta"], state.Tools.Keys);
            Check.False(state.Tools["own-2"].Starts, "a program from a backup never starts by itself");
            Check.Equal((0, null), (state.Elsewhere.Count, state.DownloadFolder));
            var other = Path.Combine(f.Root, "other pictures");
            Bundle.UnpackPictures(file, other);
            Check.Same(["a.png"], Directory.EnumerateFiles(other).Select(p => Path.GetFileName(p)));

            File.WriteAllText(file, "not a zip");
            Check.Throws<InvalidDataException>(() => Bundle.Read(file));
            f.Zip("x.zip", "x", "x", "x", "1");
            Check.Throws<InvalidDataException>(() => Bundle.Read(Path.Combine(f.Root, "x.zip")));
        }),
        ("studios: finds their apps through the Start menu", f =>
        {
            var programs = Path.Combine(f.Root, "Programs");
            var menu = Path.Combine(f.Env.Roaming, "Microsoft", "Windows", "Start Menu", "Programs");
            Directory.CreateDirectory(Path.Combine(menu, "PMDG"));
            string Program(string name)
            {
                var file = Path.Combine(programs, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "");
                return file;
            }
            void Link(string name, string target) => Studios.MakeShortcut(Path.Combine(menu, name + ".lnk"), target, "", "", target);
            Link("iniManager", Program(@"ini\iniManager.exe"));
            Link(@"PMDG\Uninstall PMDG Operations Center", Program(@"pmdg\unins000.exe"));
            Link(@"PMDG\PMDG Operations Center", Program(@"pmdg\OpsCenter.exe"));
            Link("Fenix Simulations", Path.Combine(programs, "gone.exe"));
            Link("Something else", Program("else.exe"));
            var found = new Studios(f.Env).Find();
            Check.Same(["inibuilds", "pmdg"], found.Keys);
            Check.Equal("OpsCenter.exe", Path.GetFileName(found["pmdg"]));
            Program(@"fenix\deps\FenixBootstrapper.exe");
            Program(@"fenix\FenixUninstaller.exe");
            Check.Equal("FenixBootstrapper.exe", Path.GetFileName(Studios.In(Studios.Catalog.Single(s => s.Id == "fenix"), Path.Combine(programs, "fenix"))));
            Check.True(Studios.In(Studios.Catalog[0], @"C:\") is null, "never searches a whole drive");
        }),
    ];

    /// <summary>A small server on this PC that sends parts of a file, and counts how much.</summary>
    internal sealed class Ranged : IDisposable
    {
        private readonly System.Net.HttpListener _server = new();
        public string Address { get; }
        public byte[] All { get; set; } = [];
        public long Sent { get; set; }
        public List<string> Encodings { get; } = [];

        public Ranged()
        {
            var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            free.Start();
            Address = $"http://localhost:{((System.Net.IPEndPoint)free.LocalEndpoint).Port}/";
            free.Stop();
            _server.Prefixes.Add(Address);
            _server.Start();
            _ = Answer();
        }

        private async Task Answer()
        {
            while (_server.IsListening)
            {
                var c = await _server.GetContextAsync();
                var range = System.Text.RegularExpressions.Regex.Match(c.Request.Headers["Range"] ?? "", @"^bytes=(\d+)-(\d+)$");
                var part = range.Success ? All[int.Parse(range.Groups[1].Value)..Math.Min(All.Length, int.Parse(range.Groups[2].Value) + 1)] : All;
                Sent += part.Length;
                Encodings.Add(c.Request.Headers["Accept-Encoding"] ?? "");
                (c.Response.StatusCode, c.Response.ContentLength64) = (range.Success ? 206 : 200, part.Length);
                await c.Response.OutputStream.WriteAsync(part);
                c.Response.Close();
            }
        }

        public void Dispose() => _server.Close();
    }
}
