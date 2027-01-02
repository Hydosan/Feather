using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Feather.Core;

/// <summary>What happens when something goes wrong halfway, or when what comes from elsewhere isn't what it should be.</summary>
internal static class SafetyTests
{
    private static string Sum(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static HttpResponseMessage Says(HttpStatusCode code, string text = "") => new(code) { Content = new StringContent(text) };

    /// <summary>A connection that breaks or stands still after some bytes.</summary>
    private sealed class Shaky(byte[] bytes, int good, bool stalls) : MemoryStream(bytes)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
        {
            if (Position < good) return await base.ReadAsync(buffer[..(int)Math.Min(buffer.Length, good - Position)], cancel);
            if (stalls) await Task.Delay(Timeout.Infinite, cancel);
            throw new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.");
        }
    }

    /// <summary>Serves a file that only comes in whole after a few tries. Returns what each request asked for.</summary>
    private static List<string> Serve(string address, byte[] file, int breaks, bool stalls = false, bool parts = true)
    {
        var asked = new List<string>();
        OnlyThisPc.Answers[address] = request =>
        {
            var from = parts ? (int)(request.Headers.Range?.Ranges.Single().From ?? 0) : 0;
            asked.Add(request.Headers.Range?.ToString() ?? "all");
            var rest = file[from..];
            var answer = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StreamContent(asked.Count <= breaks ? new Shaky(rest, rest.Length / 2, stalls) : new MemoryStream(rest)),
            };
            if (from > 0) answer.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, file.Length - 1, file.Length);
            return answer;
        };
        return asked;
    }

    private static byte[] Zip(params (string Name, string Text)[] files)
    {
        var all = new MemoryStream();
        using (var zip = new ZipArchive(all, ZipArchiveMode.Create, true))
            foreach (var (name, text) in files) using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write(text);
        return all.ToArray();
    }

    private static T Waited<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static string Why(Action work)
    {
        try { work(); }
        catch (Exception e) { return $"{e.GetType().Name}: {e.Message}"; }
        return "nothing went wrong";
    }

    public static readonly (string Name, Action<Fixture> Run)[] All =
    [
        ("downloads: one that breaks off goes on where it was", f =>
        {
            var file = new byte[500_000];
            new Random(1).NextBytes(file);
            var to = Path.Combine(f.Root, "x.zip");
            Release Of(string address, string? sum = null, long? size = null) => new("1", DateTime.UtcNow, "x.zip", address, size ?? file.Length, sum ?? Sum(file));
            void Get(Release release, long? known = null) => GitHub.Download(release, to, null, default, known).GetAwaiter().GetResult();

            foreach (var stalls in new[] { false, true })
            {
                var address = $"https://test/breaks-{stalls}.zip";
                var asked = Serve(address, file, 2, stalls);
                Get(Of(address));
                Check.Equal("all, bytes=250000-, bytes=375000-", string.Join(", ", asked));
                Check.True(File.ReadAllBytes(to).AsSpan().SequenceEqual(file), "and is the same file");
                File.Delete(to);
            }

            // A server that always sends everything, and a file nobody can check, both start over.
            Check.Equal("all, bytes=250000-", string.Join(", ", Started("whole", parts: false)));
            Check.Equal("all, all", string.Join(", ", Started("unchecked", sum: "")));
            List<string> Started(string name, bool parts = true, string? sum = null)
            {
                var asked = Serve($"https://test/{name}.zip", file, 1, parts: parts);
                Get(Of($"https://test/{name}.zip", sum), file.Length);
                Check.True(File.ReadAllBytes(to).AsSpan().SequenceEqual(file), name);
                File.Delete(to);
                return asked;
            }

            // One that breaks off right at the end is complete, and a large one may break off often.
            var end = Serve("https://test/end.zip", file, 1);
            var last = OnlyThisPc.Answers["https://test/end.zip"];
            OnlyThisPc.Answers["https://test/end.zip"] = request => { var answer = last(request); answer.Content = new StreamContent(new Shaky(file, file.Length, false)); return answer; };
            Get(Of("https://test/end.zip"));
            Check.Equal("all", string.Join(", ", end));
            var large = new byte[130 << 20];
            new Random(2).NextBytes(large);
            var often = 0;
            OnlyThisPc.Answers["https://test/large.zip"] = request =>
            {
                var from = (int)(request.Headers.Range?.Ranges.Single().From ?? 0);
                often++;
                var answer = new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new StreamContent(new Shaky(large[from..], 20 << 20, false)) };
                if (from > 0) answer.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, large.Length - 1, large.Length);
                return answer;
            };
            Get(Of("https://test/large.zip", Sum(large), large.Length));
            Check.Equal(7, often);
            File.Delete(to);

            // It doesn't go on for ever, and nothing half-finished stays.
            var gone = Serve("https://test/gone.zip", file, 99);
            Check.True(Why(() => Get(Of("https://test/gone.zip"))).Contains("stopped coming in"), "says what happened");
            Check.Equal(4, gone.Count);
            var missing = 0;
            OnlyThisPc.Answers["https://test/missing.zip"] = _ => { missing++; return Says(HttpStatusCode.NotFound); };
            Check.True(Why(() => Get(Of("https://test/missing.zip"))).StartsWith("HttpRequestException"), "a file that isn't there");
            Check.Equal(1, missing);
            // More than was announced is stopped, and something else is thrown away.
            Serve("https://test/more.zip", file, 0);
            Check.True(Why(() => Get(Of("https://test/more.zip", size: 1000))).Contains("isn't the size"), "too much");
            Check.True(Why(() => Get(Of("https://test/more.zip", sum: new string('0', 64)))).Contains("checksum"), "another file");
            Check.Same([], Directory.EnumerateFiles(f.Root, "x.zip*").Select(p => Path.GetFileName(p)!));
        }),

        ("downloads: nothing asks for a packed file", _ =>
        {
            using var web = new More.Ranged();
            web.All = [1, 2, 3];
            using var http = GitHub.CreateClient();
            http.GetAsync(web.Address + "x").GetAwaiter().GetResult().Dispose();
            Check.Equal("", web.Encodings.Single());
        }),

        ("lookups: GitHub's hourly limit is remembered until it ends", f =>
        {
            var (asked, full) = (0, true);
            OnlyThisPc.Answers["https://api.github.com/limit/one"] = _ =>
            {
                asked++;
                if (!full) return Says(HttpStatusCode.OK, "{\"n\":1}");
                var no = Says(HttpStatusCode.Forbidden);
                // This PC's clock can be wrong, so GitHub's own counts.
                no.Headers.Date = DateTimeOffset.UnixEpoch.AddSeconds(5000);
                no.Headers.Add("x-ratelimit-remaining", "0");
                no.Headers.Add("x-ratelimit-reset", "6200");
                return no;
            };
            var github = new GitHub(f.Env);
            string Read(string name = "limit-one") => Waited(github.Read("limit/one", name, TimeSpan.Zero));
            var said = Why(() => Read());
            Check.True(said.StartsWith("IOException") && said.Contains($"Try again after {github.LimitedUntil!.Value.ToLocalTime():HH:mm}"), said);
            Check.True(Math.Abs((github.LimitedUntil!.Value - DateTime.UtcNow).TotalMinutes - 21) < 0.2, "20 minutes and one to be sure");
            full = false;
            Check.True(Why(() => Read()).Contains("Try again after"), "still waiting");
            Check.Equal(1, asked);
            // What isn't counted can still be read.
            OnlyThisPc.Answers["https://github.com/limit/file"] = _ => Says(HttpStatusCode.OK, "{}");
            Check.Equal("{}", Waited(github.Ask("https://github.com/limit/file", "limit-file", TimeSpan.Zero)).Json);

            static DateTime? Limit(HttpStatusCode code, params (string, string)[] headers)
            {
                var no = Says(code);
                foreach (var (name, value) in headers) no.Headers.TryAddWithoutValidation(name, value);
                return GitHub.LimitOf(no);
            }
            Check.True(Limit(HttpStatusCode.Forbidden) is null, "turned down for another reason");
            Check.True(Limit(HttpStatusCode.TooManyRequests) is not null, "too many at once");
            Check.True(Limit(HttpStatusCode.Forbidden, ("retry-after", "999999")) < DateTime.UtcNow.AddMinutes(62), "never more than an hour");
            Check.True(Limit(HttpStatusCode.Forbidden, ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", "nonsense")) is null, "nonsense");
        }),

        ("lookups: an older answer says how old it is, and a broken one is asked again", f =>
        {
            var github = new GitHub(f.Env);
            var kept = Path.Combine(f.Env.Data, "releases", "old-one.json");
            var (answer, code) = ("{\"n\":1}", HttpStatusCode.OK);
            OnlyThisPc.Answers["https://test/old/one"] = _ => Says(code, answer);
            Answer Ask(double hours = 0) => Waited(github.Ask("https://test/old/one", "old-one", TimeSpan.FromHours(hours)));
            Check.Equal(("{\"n\":1}", null), (Ask().Json, Ask().Problem));
            var then = DateTime.UtcNow.AddHours(-3);
            File.SetLastWriteTimeUtc(kept, then);

            code = HttpStatusCode.BadGateway;
            Check.True(Ask() is { Json: "{\"n\":1}", Problem.Length: > 0 } old && Math.Abs((old.At - then).TotalSeconds) < 1, "GitHub is down");
            (code, answer) = (HttpStatusCode.OK, "<html>Sign in to this Wi-Fi</html>");
            Check.True(Ask() is { Json: "{\"n\":1}", Problem: { } why } && why.Contains("can't read"), "a sign-in page in between");
            Check.Equal("{\"n\":1}", File.ReadAllText(kept));
            answer = "{\"n\":2}";
            Check.Equal("{\"n\":1}", Ask(5).Json);
            File.WriteAllText(kept, "{\"n\":"); // Cut off by a crash.
            Check.Equal("{\"n\":2}", Ask(5).Json);
            (code, answer) = (HttpStatusCode.NotFound, "<html>");
            Check.Equal("{}", Ask().Json);
        }),

        ("lookups: a strange list or pattern is an error Feather can explain", _ =>
        {
            const string One = """{"tag_name":"v1","published_at":"2026-12-20T00:00:00Z","assets":[{"name":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!","size":1,"browser_download_url":"https://github.com/a/b/releases/download/v1/x"}]}""";
            foreach (var (json, pattern) in new[] { ("[1,2]", "x"), ("{\"assets\":7}", "x"), ("{\"assets\":[{}]}", "x"), (One.Replace("\"size\":1,", ""), "a"), (One.Replace("2026-12-20T00:00:00Z", "soon"), "a"), (One, "("), (One, "^(a+)+$") })
            {
                var clock = Stopwatch.StartNew();
                var why = Why(() => GitHub.Find("a/b", pattern, json));
                Check.True(why is "nothing went wrong" || why.StartsWith("InvalidDataException"), $"{pattern} in {json}: {why}");
                Check.True(clock.Elapsed.TotalSeconds < 5, "quickly");
            }
        }),

        ("updates: each release says what it is without using up lookups", f =>
        {
            const string Repo = "own/updates", Info = $"https://github.com/{Repo}/releases/latest/download/feather.json", List = $"https://api.github.com/repos/{Repo}/releases/latest";
            var sum = new string('a', 64);
            string Json(string version, string sha, long size = 5) => JsonSerializer.Serialize(new { version, published = "2027-01-02T10:00:00Z", size, sha256 = sha, news = "- One thing", url = "https://example.com/evil.exe" });
            var listed = 0;
            OnlyThisPc.Answers[List] = _ => { listed++; return Says(HttpStatusCode.OK, $$"""{"tag_name":"v0.5.0","published_at":"2027-01-02T00:00:00Z","assets":[{"name":"Feather-Setup.exe","browser_download_url":"https://github.com/{{Repo}}/releases/download/v0.5.0/Feather-Setup.exe","size":5,"digest":"sha256:ab"}]}"""); };
            var self = new SelfUpdate(f.Env, new GitHub(f.Env), Repo, "0.4.2");
            Release? Look() => Waited(self.Look(TimeSpan.Zero)).Release;

            OnlyThisPc.Answers[Info] = _ => Says(HttpStatusCode.OK, Json("0.6.0", sum));
            var release = Look()!;
            Check.Equal(("0.6.0", sum, 5L, "- One thing", 0), (release.Version, release.Sha256, release.Size, release.News, listed));
            Check.Equal($"https://github.com/{Repo}/releases/download/v0.6.0/Feather-Setup.exe", release.Url); // Whatever the file says.
            Check.True(self.IsNewer(release));

            // Anything odd in it, or a release from before it existed, falls back to GitHub's list.
            foreach (var odd in new[] { Json("../../evil", sum), Json("0.6.0", "ab"), Json("0.6.0", sum, -1), Json("0.6.0\n", sum), "{}", "[]", "{\"version\":6}" })
            {
                OnlyThisPc.Answers[Info] = _ => Says(HttpStatusCode.OK, odd);
                Check.Equal("0.5.0", Look()?.Version, odd);
            }
            OnlyThisPc.Answers[Info] = _ => Says(HttpStatusCode.NotFound);
            Check.Equal("0.5.0", Look()?.Version);

            // Without a connection the earlier answer still counts, but not as a fresh one.
            OnlyThisPc.Answers[Info] = OnlyThisPc.Answers[List] = _ => throw new HttpRequestException("No such host is known.");
            Check.True(Waited(self.Look(TimeSpan.Zero)) is { Release.Version: "0.5.0", Problem.Length: > 0 });
        }),

        ("files: a folder that is a link loses only the link", f =>
        {
            var real = Path.Combine(f.Root, "real");
            Directory.CreateDirectory(real);
            File.WriteAllText(Path.Combine(real, "mine.txt"), "mine");
            var link = Path.Combine(f.Root, "link");
            Junction.Create(link, real);
            Files.DeleteTree(link);
            Check.True(!Path.Exists(link) && File.Exists(Path.Combine(real, "mine.txt")));

            // A copy would leave the link out, so such a folder isn't moved to another drive.
            var mod = Path.Combine(f.Root, "mod");
            Directory.CreateDirectory(Path.Combine(mod, "deep"));
            Files.EnsureWhole(mod);
            Junction.Create(Path.Combine(mod, "deep", "link"), real);
            Check.Throws<IOException>(() => Files.EnsureWhole(mod));
            Check.Throws<IOException>(() => Files.EnsureSpace(f.Root, long.MaxValue));
        }),

        ("files: new ones go over old ones completely or not at all", f =>
        {
            var (from, to) = (Path.Combine(f.Root, "new"), Path.Combine(f.Root, "tool"));
            void Write(string folder, params (string Name, string Text)[] files)
            {
                foreach (var (name, text) in files)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, name))!);
                    File.WriteAllText(Path.Combine(folder, name), text);
                }
            }
            string Here() => string.Join(", ", Directory.EnumerateFiles(to, "*", SearchOption.AllDirectories).Select(p => $"{Path.GetRelativePath(to, p).Replace('\\', '/')}={Text(p)}").Order());
            static string Text(string file) { using var read = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return read.ReadToEnd(); }
            Write(to, ("a.exe", "1"), ("lib/z.dll", "1"), ("settings.ini", "mine"));
            var before = Here();
            Write(from, ("a.exe", "2"), ("lib/z.dll", "2"), ("lib/new.dll", "2"));
            using (new FileStream(Path.Combine(to, "lib", "z.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Check.Throws<IOException>(() => Files.Overlay(from, to));
            Check.Equal(before, Here());
            Write(from, ("a.exe", "2"), ("lib/z.dll", "2"), ("lib/new.dll", "2"));
            Files.Overlay(from, to);
            Check.Equal("a.exe=2, lib/new.dll=2, lib/z.dll=2, settings.ini=mine", Here());
        }),

        ("files: old downloads are cleared and recent ones stay", f =>
        {
            var folder = Path.Combine(f.Root, "downloads");
            foreach (var name in new[] { "old", "fresh" })
            {
                Directory.CreateDirectory(Path.Combine(folder, name));
                File.WriteAllText(Path.Combine(folder, name, "setup.exe"), "x");
            }
            File.WriteAllText(Path.Combine(folder, "old.zip"), "x");
            var long_ = DateTime.UtcNow.AddDays(-5);
            File.SetCreationTimeUtc(Path.Combine(folder, "old", "setup.exe"), long_);
            Directory.SetCreationTimeUtc(Path.Combine(folder, "old"), long_);
            File.SetCreationTimeUtc(Path.Combine(folder, "old.zip"), long_);
            File.SetLastWriteTimeUtc(Path.Combine(folder, "fresh", "setup.exe"), long_); // The date its makers gave it.
            Files.ClearOlder(folder, TimeSpan.FromDays(2));
            Check.Same(["fresh"], Directory.EnumerateFileSystemEntries(folder).Select(p => Path.GetFileName(p)!));
        }),

        ("installer: unpacking stops before the drive is full", f =>
        {
            var source = Path.Combine(f.Root, "big");
            Directory.CreateDirectory(source);
            var noise = new byte[3 << 20];
            new Random(3).NextBytes(noise);
            for (var i = 0; i < 5; i++) File.WriteAllBytes(Path.Combine(source, $"{i}.bin"), noise);
            var archive = Path.Combine(f.Root, "big.7z");
            using (var tar = Process.Start(new ProcessStartInfo("tar", ["-cf", archive, "--format=7zip", "--options=7zip:compression=bzip2", "-C", source, "."]) { CreateNoWindow = true })!) tar.WaitForExit();
            foreach (var enough in new[] { 0, 1, 2 })
            {
                // There's room at first, and then there isn't.
                var looks = 0;
                var full = new Installer(f.Library) { Free = _ => looks++ < enough ? long.MaxValue : 0 };
                var why = Why(() => full.Stage(archive, []));
                Check.True(why.StartsWith("IOException") && why.Contains("Not enough space"), $"{enough}: {why}");
                Check.Equal(enough + 1, looks);
                Check.False(Directory.Exists(Path.Combine(f.Library.Root, ".staging")), "and leaves nothing behind");
            }
        }),

        ("tools: a newer version goes over the old one and keeps its settings", f =>
        {
            var tool = Tools.Catalog.Single(t => t.Id == "nvidia-inspector");
            var tools = new Tools(f.Env, new GitHub(f.Env)) { Folder = Path.Combine(f.Root, "Lib", "Tools"), Apps = () => [] };
            void Offer(string version, byte[] zip)
            {
                var url = $"https://github.com/{tool.Repo}/releases/download/{version}/nvidiaProfileInspector.zip";
                OnlyThisPc.Answers[url] = _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
                var kept = Path.Combine(f.Env.Data, "releases", tool.Repo.Replace('/', '-') + ".json");
                Files.Save(kept, $$"""{"tag_name":"{{version}}","published_at":"2026-12-20T00:00:00Z","assets":[{"name":"nvidiaProfileInspector.zip","size":{{zip.Length}},"digest":"sha256:{{Sum(zip)}}","browser_download_url":"{{url}}"}]}""");
            }
            Offer("1.0", Zip(("nvidiaProfileInspector.exe", "one"), ("Reference.xml", "one")));
            tools.Install(tool).GetAwaiter().GetResult();
            var program = tools.PortableProgram(tool)!;
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(program)!, "CustomSettingNames.xml"), "mine");
            Check.True(File.ReadAllText(program + ":Zone.Identifier").Contains("ZoneId=3"), "Windows checks it before it runs");

            Offer("2.0", Zip(("readme.txt", "not a program")));
            Check.True(Why(() => tools.Install(tool).GetAwaiter().GetResult()).Contains("doesn't contain the program"), "a wrong file");
            Check.Equal("one", File.ReadAllText(program));
            Offer("3.0", Zip(("nvidiaProfileInspector.exe", "three"), ("Reference.xml", "three")));
            tools.Install(tool).GetAwaiter().GetResult();
            Check.Equal(("three", "mine", program), (File.ReadAllText(program), File.ReadAllText(Path.Combine(Path.GetDirectoryName(program)!, "CustomSettingNames.xml")), tools.PortableProgram(tool)));
        }),

        ("backup: nothing in one reaches out, runs or breaks Feather", f =>
        {
            var file = Path.Combine(f.Root, "theirs.feather");
            var here = Environment.ProcessPath!.Replace("\\", "\\\\");
            File.WriteAllBytes(file, Zip(("feather.json", """
                {"Format":1,"Mods":[null,{"Id":"x","Title":"X","Version":"1","Page":null,"On":true},{"Id":null}],"Graphics":null,
                 "State":{"Presets":[null,{"Id":"p","Name":null,"Addons":null,"Tools":null,"Settings":null}],"Mods":{"a":null},"Pictures":null,
                  "Tools":{"own-1":{"Path":"\\\\evil\\share\\x.exe","Starts":true},"own-2":{"Path":"//evil/share/x.exe","Starts":true},"own-3":{"Path":"$here$","Starts":true},"github-some-tool":{"Starts":true},"github-bad":{"Starts":true},"gone":null},
                  "Studios":{"pmdg":"\\\\evil\\share\\y.exe","fenix":"$here$"},"DownloadFolder":"\\\\evil\\share",
                  "LinkedTools":{"github-some-tool":{"Repo":"some/tool","Name":"Tool","Program":"..\\..\\evil.exe","InstalledName":"W"},"github-bad":{"Repo":"../../x","Name":"Bad"},"github-other":{"Repo":"some/tool"},"null":null}}}
                """.Replace("$here$", here))));
            var clock = Stopwatch.StartNew();
            var bundle = Bundle.Read(file);
            var state = bundle.For(new State { DownloadFolder = f.Root });
            Check.True(clock.Elapsed.TotalSeconds < 3, "no time spent looking for another computer");
            Check.Same(["github-some-tool", "own-3"], state.Tools.Keys);
            Check.True(state.Tools.Values.All(t => !t.Starts), "nothing starts by itself");
            Check.Same(["fenix"], state.Studios.Keys);
            Check.Equal(f.Root, state.DownloadFolder!);
            Check.Same(["github-some-tool"], state.LinkedTools.Keys);
            Check.Equal(("", null), (state.LinkedTools["github-some-tool"].InstalledName, state.LinkedTools["github-some-tool"].Program));
            Check.Equal((1, 1, 0, ""), (bundle.Mods.Count, state.Presets.Count, state.Presets[0].Addons.Count, state.Presets[0].Name));
            Check.Equal((0, 0, 0), (bundle.Graphics.Count, state.Mods.Count, state.Pictures.Count));
        }),

        ("state: a spoiled file goes back to the last good one", f =>
        {
            var file = Path.Combine(f.Env.Data, "state.json");
            f.State.Presets = [new Preset { Name = "Mine" }];
            f.State.Save(f.Env);
            Check.Equal("Mine", State.Load(f.Env).Presets.Single().Name);
            foreach (var spoiled in new[] { "", "\0\0\0\0", "{ nope", "null" })
            {
                File.WriteAllText(file, spoiled);
                Check.Equal("Mine", State.Load(f.Env).Presets.Single().Name, $"after \u201C{spoiled}\u201D");
            }
            File.WriteAllText(file, """{"Presets":null,"Mods":null,"Tools":{"x":null},"Hunt":{"Before":null}}""");
            var bare = State.Load(f.Env);
            Check.Equal((0, 0, 0, 0), (bare.Presets.Count, bare.Mods.Count, bare.Tools.Count, bare.Hunt!.Before.Count));
        }),

        ("library: what a crash left behind is put right", f =>
        {
            var mods = f.Library.Scan().Where(a => a.Place == Place.Library).OrderBy(a => a.Size).Take(3).ToList();
            var (replaced, done, swapped) = (mods[0], mods[1], mods[2]);
            // An update stopped after the old version was moved aside, and another just before the old one was let go.
            Directory.Move(replaced.Path, replaced.Path + ".replaced");
            Files.Copy(done.Path, done.Path + ".replaced", null);
            // Going back a version stopped with the one in use still aside.
            var earlier = Path.Combine(f.Library.Root, Library.PreviousFolder, swapped.Id);
            Files.Copy(swapped.Path, earlier, null);
            Directory.Move(swapped.Path, earlier + ".swap");
            Directory.CreateDirectory(Path.Combine(f.Library.Root, ".staging", "half"));
            f.Library.Recover();
            foreach (var mod in new[] { replaced, done }) Check.True(Directory.Exists(mod.Path) && !Path.Exists(mod.Path + ".replaced"), mod.Id);
            Check.True(f.Library.Scan().Any(a => a.Id == swapped.Id && a.Place == Place.Library) && Directory.Exists(earlier) && !Path.Exists(earlier + ".swap"), "the swapped one is back");
            Check.False(Path.Exists(Path.Combine(f.Library.Root, ".staging")));
            Check.Same([done.Path + ".replaced"], f.Recycled);
        }),

        ("library: one mod that can't be read doesn't hide the others", f =>
        {
            var all = f.Library.Scan().Select(a => a.Id).ToList();
            var mod = f.Library.Scan().First(a => a.Place == Place.Library);
            var fresh = new Library(f.Install, f.State.LibraryPath!, f.State, _ => { });
            using (new FileStream(Path.Combine(mod.Path, "manifest.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check.Same(all, fresh.Scan().Select(a => a.Id));
            Check.Equal(mod.Title, fresh.Scan().Single(a => a.Id == mod.Id).Title); // And it's read again once it can be.
        }),

        ("library: files are compared by what they are, and a switch notices changes", f =>
        {
            Check.Equal(Library.Mark("Scenery/A/x.BGL"), Library.Mark(@"scenery\a\X.bgl"));
            Check.False(Library.Mark("a/b.bgl") == Library.Mark("b/a.bgl"));
            Check.Equal(200_000, Enumerable.Range(0, 200_000).Select(i => Library.Mark($"scenery/some/tile_{i}.bgl")).Distinct().Count());

            var mod = f.Library.Scan().First(a => a is { Place: Place.Library, Enabled: true });
            Check.True(f.Library.IsStill(mod));
            Junction.Remove(f.Library.EntryFor(mod.Id));
            Check.False(f.Library.IsStill(mod), "someone took its link away");
            f.Library.SetEnabled(f.Get(mod.Id), true);
            Check.True(f.Library.IsStill(mod));
            Directory.Move(mod.Path, mod.Path + "-gone");
            Check.False(f.Library.IsStill(mod), "someone moved its folder");
        }),

        ("text: nothing a stranger writes makes Feather slow", f =>
        {
            foreach (var piece in new[] { "<", "<img ", "<img src=", "![", "[", "[a](", "![a](", "<!--", "```", "<table>", "<details ", "**", "https://x ", " by @a", "\n# ", "a. B", "&#1;", "\u0130" })
            {
                var text = string.Concat(Enumerable.Repeat(piece, 200_000 / piece.Length));
                var clock = Stopwatch.StartNew();
                _ = (new Release("1", DateTime.UtcNow, "x", "", 0, "") { News = text }).ShortNews;
                Picks.Words(text[..Math.Min(100_000, text.Length)]);
                _ = Picks.PicturesIn(text[..Math.Min(100_000, text.Length)], "a/b").Count();
                Check.True(clock.ElapsedMilliseconds < 4000, $"{piece.Trim()} took {clock.ElapsedMilliseconds} ms");
            }
        }),
    ];
}
