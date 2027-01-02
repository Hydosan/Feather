# Feather

A content manager and launcher for Microsoft Flight Simulator 2024. Mods, graphics, tools and the sim itself, in one native Windows app.

![Home](docs/pictures/home.png)

> **Early version.** Feather 0.3 passes its own tests, but it hasn't been used with a real copy of FS2024 yet. Keep a backup of your Community folder. See [what isn't tested](#what-isnt-tested-yet).

## What it does

**Home.** Start the sim with your mods, graphics and tools set in one click. Three checks show what needs doing first. Quick start asks the sim to skip its logos and intro video. Your newest SimBrief plan and the weather at both airports show here too.

**Library.** Every mod as a picture, with a switch. Mods stay in one sorted folder and are linked into the sim, so switching one on or off moves no files. It points out clashes, missing requirements and broken mods, groups liveries under their aircraft, and can go back to the version before an update.

**Get mods.** Recommended free mods, a daily mix from GitHub, and mod sites in a built-in browser with an ad blocker. Finished downloads are unpacked and filed for you.

![Get mods](docs/pictures/get-mods.png)

**Studios.** Apps such as iniManager, the Fenix app and PMDG Operations Center open inside Feather's window, next to your mods from that studio. They stay their own programs, with your sign-in and licences. FlyByWire's free airliners install directly.

![Studios](docs/pictures/studios-flybywire.png)

**Graphics.** Settings picked for your graphics card, each with what it costs. Your old file is backed up first.

![Graphics](docs/pictures/graphics.png)

**Presets.** A set of mods, a graphics choice and the tools to open, under one name.

![A new preset](docs/pictures/preset.png)

**Tools.** Free and open source tools from their own GitHub releases, which can open and close with the sim.

![Tools, in the light look](docs/pictures/tools-light.png)

**Clean up** finds old shader caches and other files the sim rebuilds by itself. A crash helper lists what changed since your last good flight, then narrows it down to one mod.

The pictures were taken on a PC without the sim, using a stand-in sim folder with no mods in it. The mods, tools and studios in them are real.

## Build it

You need Windows 10 or 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and the WebView2 runtime, which Windows 11 already has.

```powershell
dotnet publish src\Feather -c Release -o dist\Feather
```

Then open `dist\Feather\Feather.exe`. To make the setup program, `dist\Feather-Setup.exe`:

```powershell
powershell -ExecutionPolicy Bypass -File setup\build.ps1
```

It installs for you alone, needs no administrator, and can be removed in Windows' settings. It isn't signed, so Windows may warn about it. There's no ready-made download yet.

## Documentation

- [Guide](docs/guide.md): first start, and each screen
- [Development](docs/development.md): how the code is laid out, tests and pictures

## What isn't tested yet

- Flying with a real FS2024 install, including frame counting and flight logging
- Quick start. What it saves varies, and the Microsoft Store version may still play the video
- The studios' own apps inside Feather. It works with an old Windows program, a browser-based one and one that shows a start window first, but iniManager, the Fenix app and PMDG Operations Center themselves haven't been tried. Apps that run as administrator can't be held, so they keep their own window
- Updating Feather from a real release. The setup program's update has been tried, and Feather looks for newer versions in this project's releases, but there are none yet

Feather isn't affiliated with Microsoft, Asobo Studio, any mod site or any studio named here. Names and pictures of mods belong to their makers.
