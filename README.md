# Feather

A content manager and launcher for Microsoft Flight Simulator 2024. Mods, graphics, tools and the sim itself, in one native Windows app.

![Home](docs/pictures/home.png)

> **Early version.** Feather 0.4 passes its own tests, but it hasn't been used with a real copy of FS2024 yet. Keep a backup of your Community folder. See [what isn't tested](#what-isnt-tested-yet).

## Download

Get `Feather-Setup.exe` from the [latest release](https://github.com/Hydosan/Feather/releases/latest). You choose the folder, the shortcuts and whether it starts with Windows. It installs for you alone, needs no administrator, and can be removed in Windows' settings.

It needs Windows 10 or 11 and Microsoft's free .NET 10 Desktop Runtime. Setup tells you if that's missing. The setup program isn't signed, so Windows may warn about it. To check your download, compare it with the checksum GitHub shows beside the file.

## What it does

**Home.** Start the sim with your mods, graphics and tools set in one click. Three checks show what needs doing first. Quick start asks the sim to skip its logos and intro video. Your newest SimBrief plan and the weather at both airports show here too.

**Drag a mod in.** Drop a zip, 7z, rar or folder on the window. Feather shows what it is while you still hold it, whether it was made for FS2024, and asks before installing. Programs, mods for other sims and stray folders are turned away with the reason.

**Paste a GitHub link.** Copy the link of a mod or a tool on GitHub and press Ctrl+V. Feather finds the right file in the project's releases, downloads it, checks what's in it and installs it.

![Installing from a GitHub link](docs/pictures/github-link.png)

**Library.** Every mod as a picture, with a switch. Mods stay in one sorted folder and are linked into the sim, so switching one on or off moves no files. It points out clashes, missing requirements and broken mods, groups liveries under their aircraft, and can go back to the version before an update.

**Get mods.** Recommended free mods, a daily mix from GitHub, and mod sites in a built-in browser with an ad blocker. Finished downloads are unpacked and filed for you.

![Get mods](docs/pictures/get-mods.png)

**Studios.** Apps such as iniManager, the Fenix app and PMDG Operations Center open inside Feather's window, next to your mods from that studio. They stay their own programs, with your sign-in and licences. FlyByWire's free airliners install directly.

![Studios](docs/pictures/studios-flybywire.png)

**Graphics.** Settings picked for your graphics card, each with what it costs. Your old file is backed up first.

![Graphics](docs/pictures/graphics.png)

**Presets.** A set of mods, a graphics choice and the tools to open, under one name.

![A new preset](docs/pictures/preset.png)

**Tools.** Free and open source tools from their own GitHub releases, which can open and close with the sim. Add others with their link.

![Tools, in the light look](docs/pictures/tools-light.png)

**Updates.** When a newer Feather is released here, a button appears in the title bar. It shows what's new, then downloads, installs and opens the new version by itself.

**Settings** has your PC, your folders and what takes up space in them, the look, startup and backups.

![Settings](docs/pictures/settings.png)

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

## Documentation

- [Guide](docs/guide.md): installing, first start, and each screen
- [Development](docs/development.md): how the code is laid out, tests and pictures

## What isn't tested yet

- Flying with a real FS2024 install, including frame counting and flight logging
- Quick start. What it saves varies, and the Microsoft Store version may still play the video
- The studios' own apps inside Feather. It works with an old Windows program, a browser-based one and one that shows a start window first, but iniManager, the Fenix app and PMDG Operations Center themselves haven't been tried. Apps that run as administrator can't be held, so they keep their own window
- Updating Feather from one release to the next. 0.4.1 is the first one that 0.4 can update to. The notice, the download and its check have been tried with a stand-in for GitHub, and so has the setup program's own update
- Setup programs of tools you add with a link. Feather recognises them afterwards by what's new in Windows' list of apps, which has only been tried with a stand-in for that list
- How mods say which sim they're for. Feather reads what the sim's own tools write into a mod. Many mods say nothing, and then it tells you so

Feather isn't affiliated with Microsoft, Asobo Studio, any mod site or any studio named here. Names and pictures of mods belong to their makers.
