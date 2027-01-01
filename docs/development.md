# Development

C# and WPF on .NET 10. WebView2 is the only package, and only Get mods uses it.

| Folder | What's in it |
| --- | --- |
| `src/Feather.Core` | The engine: mods, installs, graphics, caches, tools, flights. No windows |
| `src/Feather` | The app. `AppModel*.cs` holds its state, `Pages` the screens, `Theme` the look |
| `tests/Feather.Tests` | Engine tests. They make a throwaway sim folder and never touch a real one |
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

`--make` with `0` makes a sim folder without mods. `--shots` takes the pictures in `docs/pictures`. Leave it out to run the window checks.

## Limits to keep

- GitHub allows 60 anonymous lookups an hour, so answers are kept and lists aren't fetched at the start.
- flightsim.to's terms forbid collecting its data. Open its pages, don't read them.
- A mod without a picture gets a plain feather, never a stand-in picture.
