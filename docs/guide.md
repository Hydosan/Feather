# Guide

## Installing

![The setup window](pictures/installer.png)

Open `Feather-Setup.exe` and choose:

- **Install to.** Type a folder or press **Browse**. Feather makes its own folder inside the one you pick. Folders that need an administrator, such as Program Files, and folders with other files in them can't be used, because Feather updates itself there.
- **Start menu, desktop, start with Windows.** The last one waits by the clock until you need it.

This is only where the program goes. Where your mods go is asked when Feather first starts.

To change any of this later, open the setup program again. Another folder moves Feather there, along with its shortcuts. Your mods, presets and settings stay where they are. To remove Feather, use Windows' settings under Apps.

## First start

Feather looks for Flight Simulator 2024 from Steam, the Microsoft Store and the Xbox app. A short list shows the settings it picked. Change what you like, or press Skip. Everything is in Settings later.

The first line is your **Community folder**, the one FS2024 reads mods from. Feather reads its place from the sim's own settings. If it's wrong, press **Change** and pick the folder named Community, or the sim's Packages folder around it. FS2020 has a folder with the same name, and Feather says so if you pick that one.

If the sim isn't found, start it once and press **Look again**, or choose its Community folder yourself. Mods then work right away. For graphics, Feather also needs the sim's settings file, `UserCfg.opt`. It looks for it by itself, and the Graphics page asks for it if it isn't found. You can collect mods before the sim is installed.

## Home

- **Get ready** does the fixable checks. The button then changes so you can start the sim.
- The arrow beside it has other ways to start, such as once without mods.
- **New preset** saves the mods that are on, a graphics choice and the tools to open. Point at a preset and press the pencil to change it.
- **Next flight** takes your SimBrief name or pilot ID.
- After you press Fly, Feather shows what you're flying with until the sim is there. Click anywhere or press Esc to go back sooner.
- With no mods yet, Home shows a few free ones to start with, in their makers' own pictures.

![Home, in the light look](pictures/home-light.png)

## Library

- Click a mod for its details and liveries. **Mod settings** has its name, category and files, and **More** has the rest, such as checking its files or removing it.
- **Select**, or Ctrl and Shift with a click, picks several mods to change together.
- Ctrl+Z takes back the last change. Ctrl+F searches. Ctrl+V installs from a GitHub link you copied.

![An empty library](pictures/library.png)

## Installing a mod you downloaded

Drag a zip, 7z, rar or folder from Explorer onto Feather's window, on any page. Before you let go, it shows the mod's picture and name, and one of these:

| Sign | What it means |
| --- | --- |
| Tick | Made for FS2024 |
| Question mark | The mod doesn't say which sim it's for. Many don't |
| Exclamation mark | Made for FS2020. Many of those work, but not all |
| Cross | Not a mod, or for another sim. Nothing happens when you let go |

Then it asks before installing. Several mods come as one list where you can untick some. Your download stays where it is. 7z and rar files can only be looked into after you let go.

## Installing from a GitHub link

![A project's link and what was found behind it](pictures/github-link.png)

Copy the link of a GitHub project, then press **Paste a GitHub link** in Library, Get mods or Tools. Ctrl+V on any page does the same. Feather looks at the project and picks the file, and you press **Install**. Links to one release or one file work too.

- **It picks by looking inside.** Files for FS2024 go before ones for FS2020. Painting kits, source code and files for other systems are left out. When more than one file fits, you can choose.
- **Mods** are checked like ones you drag in. Feather only asks again when there's something to know, such as a mod made for FS2020.
- **Programs** go on your Tools list, where they can be opened, updated and removed. One with a setup opens it, and Feather finds the program afterwards. Windows checks these when they first open and may warn about ones it doesn't know.
- **No release?** If the project's own files are a finished mod, Feather installs those. If not, it says so and offers the project's page.

Feather hasn't tested what's behind a link, so only install programs from makers you trust. Older files have no checksum on GitHub. Feather tells you then, and checks only their size. GitHub allows about 60 lookups an hour, and each link takes two to four.

## Get mods

**Recommended** has well-known free mods and a daily mix of active GitHub projects. Feather hasn't tested that mix, so read a project's page first. The other tabs are the mod sites themselves. Feather doesn't copy flightsim.to's lists, it opens them.

![Active on GitHub](pictures/get-mods-more.png)

## Studios

Choose a studio and open its app. **Give it its own window** lets it out again. If Feather doesn't find an app you have, use **Choose app**.

## Graphics

Choose Smoother, Balanced or Sharper, check the list, and apply. **I prefer my own settings** leaves yours alone. **Restore a backup** puts an earlier file back.

## Settings

![Settings](pictures/settings.png)

| Section | What's in it |
| --- | --- |
| Flying | Your PC, the Community folder, quick start, graphics, SimBrief |
| Mods | What your mods take up, the Feather and Community folders, sorting, mod updates |
| Get mods | Downloads and ads |
| Look | Light or dark, text size, colours from pictures |
| Starting | The first page, staying by the clock, desktop shortcuts for presets |
| Backup | Save or restore everything Feather knows, in one file. Restoring never makes a program start by itself |
| About Feather | Its version and updates, and the keys |

Feather follows Windows' high contrast themes by itself.

Closing the window can leave Feather by the clock, so your tools still follow the sim. Right-click its icon there to quit, or turn this off under **Starting**.

## Updating Feather

Feather looks for a newer version when it starts and every hour. When there is one, **Update** appears in the title bar. Press it to read what's new, then **Update** once more. Feather downloads it, checks it, closes, and opens again as the new version. Your mods, presets and settings stay as they are.

If an older Feather is still open, the new one and the setup program both offer to close it first.

This works for copies installed with the setup program. A copy you built yourself doesn't look for updates.
