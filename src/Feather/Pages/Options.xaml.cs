using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Feather.Pages;

/// <summary>The short list for the first start. Settings has these and the rest.</summary>
public partial class Options : UserControl
{
    public Options() => InitializeComponent();

    private void Community(object sender, RoutedEventArgs e) => ChooseCommunity(this);
    private void Library(object sender, RoutedEventArgs e) => ChooseLibrary(this);
    private void Downloads(object sender, RoutedEventArgs e) => ChooseDownloads(this);

    public static void ChooseConfig(DependencyObject from)
    {
        var dialog = new OpenFileDialog { Title = "Find UserCfg.opt", Filter = "Sim settings|UserCfg.opt" };
        if (dialog.ShowDialog(Window.GetWindow(from)) == true) _ = App.Model.UseConfig(dialog.FileName);
    }

    private static string? Folder(DependencyObject from, string title, string start)
    {
        var dialog = new OpenFolderDialog { Title = title };
        // Start in the nearest folder that exists.
        for (string? near = start; near is not null; near = Path.GetDirectoryName(near))
        {
            if (!Directory.Exists(near)) continue;
            dialog.InitialDirectory = near;
            break;
        }
        return dialog.ShowDialog(Window.GetWindow(from)) == true ? dialog.FolderName : null;
    }

    public static void ChooseCommunity(DependencyObject from)
    {
        if (Folder(from, "Choose the Community folder of Flight Simulator 2024", App.Model.CommunityPath) is { } folder) _ = App.Model.UseCommunity(folder);
    }

    public static void ChooseLibrary(DependencyObject from)
    {
        if (Folder(from, "Choose the Feather folder", App.Model.LibraryPath) is { } folder) _ = App.Model.UseLibrary(folder);
    }

    public static void ChooseDownloads(DependencyObject from)
    {
        if (Folder(from, "Choose where downloads go", App.Model.DownloadFolder) is { } folder) _ = App.Model.UseDownloadFolder(folder);
    }
}
