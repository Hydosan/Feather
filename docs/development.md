# Development

C# and WPF on .NET 10. WebView2 is the only package, and only Get mods uses it.

| Folder | What's in it |
| --- | --- |
| `src/Feather.Core` | The engine: mods, installs, graphics, caches, tools, flights. No windows |
| `src/Feather` | The app. `AppModel*.cs` holds its state, `Pages` the screens, `Theme` the look |
| `tests/Feather.Tests` | Engine tests. They make a throwaway sim folder and never touch a real one |
| `setup` | The setup program, built with the C# compiler that comes with Windows |
| `art` | Draws the feather icons |

## Tests

```powershell
dotnet run --project tests\Feather.Tests
```

Add a word to run only the tests with that word in their name. Mods in the tests are made up, so they never appear in the docs.

## Checking the windows

Debug builds can drive their own window and save what they see. `--root` keeps everything in a folder you name.

```powershell
dotnet run --project tests\Feather.Tests -- --make C:\Temp\sim 0
dotnet run --project src\Feather -- --root C:\Temp\sim --probe C:\Temp\pictures --shots --theme Night
```

`--make` with `0` makes a sim folder without mods. `--shots` takes the pictures in `docs/pictures`, and `--shots link` only the one of a pasted link. Leave it out to run the window checks, or name one part to run only that:

| `--part` | What it checks |
| --- | --- |
| `dock` | Other programs shown inside Feather |
| `flights` | Presets, flight logging, the crash helper, backups. Needs `--pipe name`, with `Feather.Tests --link name` running |
| `mods` | Several mods at once, undo, updates, going back a version |
| `drop` | Dragging mods in, through the window's real drop target |
| `update` | The notice and the update itself, with a stand-in for GitHub. Needs `--repo example/feather` |
| `links` | Mods and tools from a pasted GitHub link, with a stand-in for GitHub |
| `design` | Every section of Settings |
| `motion` | What slides, fades, counts and fills up. It looks at GitHub for the recommended mods |
| `looks` | Every page at two window sizes. Add `--scale 1.3` for larger text or `--theme Contrast` |

Parts can run side by side when each has its own `--root`, `--data` and `--probe` folder.

## Setup program

```powershell
powershell -ExecutionPolicy Bypass -File setup\build.ps1
powershell -ExecutionPolicy Bypass -File setup\check.ps1 -Folder C:\Temp\setup-check
```

Without a window: `/quiet`, with `"/to:folder"`, `/desktop`, `/nostartmenu` and `/startup` as needed. What isn't named stays as it was. `check.ps1` also presses the setup window's real buttons, in test folders and with the window off the screen.

`build.ps1 -Repo owner/name` decides where Feather looks for its own updates. A release there needs a tag such as `v0.4.0`, a file named `Feather-Setup.exe`, and a few lines on what's new, which Feather shows before updating. Feather only runs the file when it matches the checksum GitHub publishes.

## Limits to keep

- GitHub allows 60 anonymous lookups an hour, so answers are kept and lists aren't fetched at the start.
- flightsim.to's terms forbid collecting its data. Open its pages, don't read them.
- A mod without a picture gets a plain feather, never a stand-in picture. The large ones in `Picks.cs` have to show exactly the mod they stand by.
- Motion ends by itself, and there is none when Windows has animations turned off.
