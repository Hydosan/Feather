#if DEBUG
using System.IO;
using System.Windows.Controls;

namespace Feather;

/// <summary>
/// Debug builds only. Takes the pictures in docs/pictures: Feather.exe --root folder --probe pictures --shots.
/// With "link" behind it, only the one of a pasted link.
/// They show real mods, tools and studios. The folder stands in for a PC with the sim on it and holds no mods,
/// because a picture with made-up ones would promise something nobody can install.
/// </summary>
internal static partial class Probe
{
    public static async Task TakePictures(MainWindow window, string folder)
    {
        Directory.CreateDirectory(folder);
        var model = App.Model;
        async Task Shot(string name, int wait = 900)
        {
            await Task.Delay(wait);
            Save(window, Path.Combine(folder, name + ".png"));
        }

        while (!model.Loaded) await Task.Delay(50);
        await Until(() => model.Sheet is not null, 20);
        model.Sheet?.Result.TrySetResult(false);
        await Task.Delay(800);
        if (Environment.GetCommandLineArgs().Contains("link"))
        {
            await Link();
            App.Quit();
            return;
        }
        await Shot("home");

        var preset = model.EditPreset(null);
        await Until(() => model.Sheet is PresetSheet, 20);
        if (model.Sheet is PresetSheet sheet)
        {
            (sheet.Name, sheet.GraphicsIndex) = ("Airliners", 1);
            await Shot("preset");
            sheet.Result.TrySetResult(false);
        }
        await preset;

        model.Screen = Screen.Browse;
        await Until(() => !model.LoadingPicks, 300);
        await Until(() => model.Essentials.All(r => r.Picture is not null) && model.LivePicks.All(r => r.Picture is not null), 120);
        await Shot("get-mods");
        window.Browse.Picks.ScrollToEnd();
        await Shot("get-mods-more");

        model.Screen = Screen.Studios;
        foreach (var studio in model.StudioRows.ToList())
        {
            model.Studio = studio;
            await Shot("studios-" + studio.Id, 1200);
        }

        model.Screen = Screen.Tune;
        await Shot("graphics");
        model.Screen = Screen.Clean;
        await Shot("clean-up", 1500);
        model.Screen = Screen.Tools;
        await Shot("tools", 4000);
        model.Screen = Screen.Library;
        await Shot("library");
        await Link();

        model.Screen = Screen.Fly;
        _ = model.Ask(new SettingsSheet(model));
        await Task.Delay(500);
        Descendants<Pages.SettingsPage>(window.SheetCard).Single().Choose(3); // Names no folders on this PC.
        await Shot("settings");
        model.Sheet!.Result.TrySetResult(true);
        App.Quit();

        async Task Link()
        {
            model.Screen = Screen.Library;
            var link = model.PasteLink(forTools: false, "https://github.com/Delta-Simulations/MSFS-C-17");
            await Until(() => model.Sheet is LinkSheet { Picture: not null }, 100);
            await Shot("github-link");
            model.Sheet?.Result.TrySetResult(false);
            await link;
        }
    }
}
#endif
