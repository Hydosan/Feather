using System.IO.Compression;
using System.Text.Json;
using Feather.Core;

/// <summary>
/// Throwaway files for the automated tests: a folder laid out like an FS2024 install.
/// The app never contains or shows any of this. Large files are sparse.
/// </summary>
internal static class TestSim
{
    private sealed record Sample(string Id, string Title, string Creator, string Version, string Type, long Mb, string[] Files, bool On = true, bool InCommunity = false);

    private static readonly Sample[] Samples =
    [
        new("northfield-aircraft-c208", "Caravan 208 Utility", "Northfield Simworks", "1.4.2", "AIRCRAFT", 1840, ["SimObjects/Airplanes/NF_C208/model/c208.gltf", "SimObjects/Airplanes/NF_C208/model/c208.bin", "SimObjects/Airplanes/NF_C208/aircraft.cfg"]),
        new("northfield-aircraft-dhc2", "Beaver Floatplane", "Northfield Simworks", "0.9.0", "AIRCRAFT", 960, ["SimObjects/Airplanes/NF_DHC2/model/dhc2.gltf", "SimObjects/Airplanes/NF_DHC2/model/dhc2.bin"], On: false),
        new("openjet-aircraft-a21n", "A321neo Community Edition", "OpenJet Collective", "2.1.0", "AIRCRAFT", 3120, ["SimObjects/Airplanes/OJ_A21N/model/a21n.gltf", "SimObjects/Airplanes/OJ_A21N/model/a21n.bin", "html_ui/OJ/a21n.js"]),
        new("tailwind-airport-kjfk", "KJFK New York Kennedy", "Tailwind Scenery", "3.0.1", "SCENERY", 4460, ["scenery/tailwind/kjfk.bgl", "scenery/tailwind/kjfk-modellib.bgl"]),
        new("freeware-kjfk-terminal4", "KJFK Terminal 4 Rework", "dkl_scenery", "1.1.0", "SCENERY", 380, ["scenery/dkl/kjfk-t4.bgl"]),
        new("tailwind-airport-eidw", "EIDW Dublin", "Tailwind Scenery", "1.2.0", "SCENERY", 2210, ["scenery/tailwind/eidw.bgl", "scenery/tailwind/eidw-modellib.bgl"]),
        new("alpine-airport-lowi", "LOWI Innsbruck", "Alpine Approach", "2.0.4", "SCENERY", 2950, ["scenery/alpine/lowi.bgl", "scenery/alpine/lowi-terrain.bgl"]),
        new("alpine-airstrip-lfkc", "LFKC Calvi", "Alpine Approach", "1.0.0", "SCENERY", 740, ["scenery/alpine/lfkc.bgl"], On: false),
        new("brush-livery-a21n-aurora", "A321neo Aurora Air", "brushwork", "1.0.0", "AIRCRAFT", 96, ["SimObjects/Airplanes/OJ_A21N/texture.aurora/fuselage.dds"]),
        new("brush-livery-a21n-harbour", "A321neo Harbour Lines", "brushwork", "1.0.2", "AIRCRAFT", 104, ["SimObjects/Airplanes/OJ_A21N/texture.harbour/fuselage.dds"]),
        new("brush-livery-c208-mail", "Caravan 208 Island Mail", "brushwork", "1.1.0", "LIVERY", 58, ["SimObjects/Airplanes/NF_C208/texture.mail/fuselage.dds"], On: false),
        new("skyline-landmarks-lisbon", "Lisbon Landmarks", "Skyline Atlas", "1.3.0", "SCENERY", 820, ["scenery/skyline/lisbon.bgl"], InCommunity: true),
        new("quiet-toolbar-checklist", "Toolbar Checklist", "Quiet Panels", "0.8.3", "MISC", 12, ["html_ui/InGamePanels/Checklist/checklist.js"], InCommunity: true),
        new("fieldwork-windsocks", "Better Windsocks", "Fieldwork", "1.0.5", "MODEL", 24, ["SimObjects/Landmarks/windsock/model/windsock.gltf"]),
    ];

    public static Env Create(string root)
    {
        var env = Env.Under(root);
        var sim = Path.Combine(env.Roaming, "Microsoft Flight Simulator 2024");
        var packages = Path.Combine(root, "MSFS 2024");
        var community = Path.Combine(packages, "Community");
        var library = Path.Combine(root, "Feather Library");
        Directory.CreateDirectory(sim);
        Directory.CreateDirectory(community);
        Directory.CreateDirectory(library);
        File.WriteAllText(Path.Combine(sim, "UserCfg.opt"), UserCfgText(packages).ReplaceLineEndings("\r\n"));

        foreach (var s in Samples)
        {
            var folder = Path.Combine(s.InCommunity ? community : library, s.Id);
            WritePackage(folder, s.Title, s.Creator, s.Version, s.Type, s.Files, s.Mb << 20);
            if (!s.InCommunity && s.On) Junction.Create(Path.Combine(community, s.Id), folder);
        }

        // Unpacked one folder too deep, which the sim silently ignores.
        WritePackage(Path.Combine(community, "regional-airport-essa-v2", "regional-airport-essa"),
            "ESSA Stockholm Arlanda", "Regional Works", "2.0.0", "SCENERY", ["scenery/regional/essa.bgl"], 1310L << 20);

        // A link whose files were deleted by hand.
        var gone = Path.Combine(root, "Old Mods", "retired-pack");
        Directory.CreateDirectory(gone);
        Junction.Create(Path.Combine(community, "retired-pack"), gone);
        Directory.Delete(gone);

        Files.CreateSparse(Path.Combine(sim, "ROLLINGCACHE.CCC"), 16L << 30);
        Files.CreateSparse(Path.Combine(sim, "SceneryIndexes", "index0.dat"), 210L << 20);
        Files.CreateSparse(Path.Combine(sim, "WASM", "MSFS2024", "openjet-aircraft-a21n", "systems.dll"), 88L << 20);
        Files.CreateSparse(Path.Combine(sim, "WASM", "MSFS2024", "openjet-aircraft-a21n", "work", "airframe-hours.ini"), 4096);
        Files.CreateSparse(Path.Combine(packages, "StreamedPackages", "streamed-airport.pkg"), 9L << 30);
        for (var i = 0; i < 24; i++)
        {
            var shader = Path.Combine(env.Local, "NVIDIA", "DXCache", $"sample-{i:00}.nvph");
            Files.CreateSparse(shader, (90L + i * 7) << 20);
            if (i % 3 != 0) Age(shader, 45 + i);
        }
        Files.CreateSparse(Path.Combine(env.Local, "D3DSCache", "sample", "cache.val"), 46L << 20);

        var ids = Samples.Where(s => s.On || s.InCommunity).Select(s => s.Id).ToList();
        new State
        {
            LibraryPath = library,
            Presets =
            [
                new Preset { Name = "Everything", Addons = ids },
                new Preset { Name = "Airliners", Addons = [.. ids.Where(i => i.Contains("a21n") || i.Contains("airport") || i.StartsWith("quiet"))] },
                new Preset { Name = "Bush flying", Addons = ["northfield-aircraft-c208", "northfield-aircraft-dhc2", "alpine-airstrip-lfkc", "alpine-airport-lowi", "fieldwork-windsocks", "brush-livery-c208-mail"] },
            ],
        }.Save(env);
        return env;
    }

    public static void WritePackage(string folder, string title, string creator, string version, string type, string[] files, long bytes)
    {
        var each = bytes / files.Length;
        foreach (var file in files) Files.CreateSparse(Path.Combine(folder, file), each);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new
        {
            dependencies = Array.Empty<object>(),
            content_type = type,
            title,
            manufacturer = "",
            creator,
            package_version = version,
            minimum_game_version = "1.5.27",
        }));
        File.WriteAllText(Path.Combine(folder, "layout.json"), JsonSerializer.Serialize(new
        {
            content = files.Select(f => new { path = f, size = each, date = 133800000000000000 }),
        }));
    }

    /// <summary>The sim as it is right after installing it, with this many mods already in the library.</summary>
    /// <param name="large">As heavy as real ones: hundreds of files listed in each, and pictures 1280 wide.</param>
    public static void CreatePlain(string root, int count, bool large = false)
    {
        if (Directory.Exists(root)) Files.DeleteTree(root);
        var env = Env.Under(root);
        var sim = Path.Combine(env.Roaming, "Microsoft Flight Simulator 2024");
        var packages = Path.Combine(root, "MSFS 2024");
        Directory.CreateDirectory(sim);
        Directory.CreateDirectory(Path.Combine(packages, "Community"));
        File.WriteAllText(Path.Combine(sim, "UserCfg.opt"), UserCfgText(packages).ReplaceLineEndings("\r\n"));
        if (count == 0) return;

        var library = Path.Combine(root, "Feather Library");
        byte[][] images = large ? [TestImage(1, 1280, 720), TestImage(2, 1280, 720), TestImage(3, 1280, 720)] : [TestImage(1), TestImage(2), TestImage(3)];
        Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var folder = Path.Combine(library, $"test-{i:0000}");
            WritePackage(folder, $"Test {i:0000}", "Test", "1.0", "SCENERY", [$"scenery/t/{i}.bgl"], 1024);
            if (large) File.WriteAllText(Path.Combine(folder, "layout.json"), JsonSerializer.Serialize(new { content = Enumerable.Range(0, 400).Select(n => new { path = $"scenery/studio-{i:0000}/objects/texture/building-{n:000}-albedo.png.dds", size = 1 << 20, date = 133800000000000000 }) }));
            if (i % 4 == 3) return;
            var info = Path.Combine(folder, "ContentInfo", $"test-{i:0000}");
            Directory.CreateDirectory(info);
            File.WriteAllBytes(Path.Combine(info, "Thumbnail.png"), images[i % 3]);
        });
        new State { LibraryPath = library }.Save(env);
    }

    /// <summary>Everything the window check needs: a sim folder, a plain test image for some packages, and archives to install.</summary>
    public static void CreateForWindow(string root)
    {
        if (Directory.Exists(root)) Files.DeleteTree(root);
        var env = Create(root);
        var state = State.Load(env);
        var n = 0;
        foreach (var package in Library.FindPackages(state.LibraryPath!).Order().Where((_, i) => i % 4 != 3))
        {
            var info = Path.Combine(package, "ContentInfo", Path.GetFileName(package));
            Directory.CreateDirectory(info);
            File.WriteAllBytes(Path.Combine(info, "Thumbnail.png"), TestImage(n++));
        }
        File.WriteAllBytes(Path.Combine(root, "chosen.png"), TestImage(n));
        void Pack(string zip, params (string Folder, string Id, string Title)[] packages)
        {
            var source = Path.Combine(root, "packing", Path.GetFileNameWithoutExtension(zip));
            foreach (var (folder, id, title) in packages) WritePackage(Path.Combine(source, folder, id), title, "Test", "1.0", "SCENERY", [$"scenery/p/{id}.bgl"], 2048);
            ZipFile.CreateFromDirectory(source, Path.Combine(root, zip));
        }
        Pack("two.zip", ("4k", "test-two", "Two, large"), ("2k", "test-two", "Two, small"));
        Pack("one.zip", ("", "test-one", "One"));
    }

    /// <summary>A PNG of flat diagonal bands, different for each number.</summary>
    private static byte[] TestImage(int n, int w = 480, int h = 270)
    {
        var raw = new byte[h * (1 + w * 3)];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var band = (x + y) / 60 % 2;
                for (var c = 0; c < 3; c++) raw[y * (1 + w * 3) + 1 + x * 3 + c] = (byte)(90 + 70 * ((n * 37 + c * 91) % 100) / 100 + band * 40);
            }
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, true)) z.Write(raw);
        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            var body = System.Text.Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            png.Write(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(data.Length)));
            png.Write(body);
            var crc = uint.MaxValue;
            foreach (var b in body) { crc ^= b; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1; }
            png.Write(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder((int)~crc)));
        }
        Chunk("IHDR", [0, 0, (byte)(w >> 8), (byte)(w & 255), 0, 0, (byte)(h >> 8), (byte)(h & 255), 8, 2, 0, 0, 0]);
        Chunk("IDAT", packed.ToArray());
        Chunk("IEND", []);
        return png.ToArray();
    }

    public static void Age(string file, int days)
    {
        var then = DateTime.UtcNow.AddDays(-days);
        File.SetLastWriteTimeUtc(file, then);
        File.SetLastAccessTimeUtc(file, then);
    }

    private static string UserCfgText(string packages) => $$"""
        Version 66
        {Video
        	Adapter "Test graphics card"
        	Monitor 0
        	Windowed 0
        	FullscreenBorderless 1
        	Resolution 1920 1080
        	AntiAliasing TAA
        	DLSSMode AUTO
        	Reflex ON
        	FrameGeneration NONE
        	PrimaryScaling 1.000000
        	SecondaryScaling 1.000000
        	SharpenAmount 1.000000
        	DynamicSettings 1
        	TargetFrameRate 30
        	VSync 1
        }
        {Graphics
        	Version 2.1.0
        	Preset High
        	{Texture
        		MaxAnisotropy 8
        		Quality 1
        	}
        	{Terrain
        		LoDFactor 2.000000
        		POMMaxDist 20.000000
        	}
        	{OffscreenTerrainPreCaching
        		Enabled 1
        		Quality 2
        	}
        	{ObjectsLoD
        		LoDFactor 1.000000
        	}
        	{Shadows
        		MaxSliceCount 4
        		Size 1536
        	}
        	{HeightFieldShadows
        		Enabled 1
        		Size 512
        	}
        	{Water
        		FFTSize 512
        	}
        	{VolumetricClouds
        		Enabled 1
        		Quality 2
        	}
        	{RaytracedShadows
        		Enabled 1
        	}
        	{ReflectionProbe
        		Size 256
        	}
        	{WindShield
        		Quality 2
        	}
        	{SSAO
        		Enabled 1
        		FullRes 0
        		Quality 2
        	}
        	{DisplacementMapping
        		Enabled 1
        	}
        	{Procedural
        		TreesQuality 2
        		PlantsQuality 2
        		RocksQuality 2
        		GrassQuality 2
        	}
        	{Traffic
        		AircraftTrafficQuantity 1
        		ParkedAircraftQuantity 1
        		RoadQuality 2
        		SeaQuality 2
        	}
        	{Fauna
        		Quantity 1
        	}
        	{GlassCockpitsRefreshRate
        		Quality 1
        	}
        }
        {GraphicsVR
        	Version 2.1.0
        	Preset VRMedium
        	{Terrain
        		LoDFactor 0.500000
        	}
        	{Texture
        		Quality 2
        	}
        }
        InstalledPackagesPath "{{packages}}"
        """;
}
