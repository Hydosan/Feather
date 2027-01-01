using System.IO;
using System.Windows;
using System.Windows.Controls;
using Feather.Controls;
using Microsoft.Win32;

namespace Feather.Pages;

/// <summary>Every choice Feather has. The ones worth a look before first use are also shown once at the start.</summary>
public partial class Options : UserControl
{
    private static int _lastGroup;

    public Options()
    {
        InitializeComponent();
        Groups.SelectedIndex = _lastGroup;
        if (!App.Model.CanUpdateItself) SelfRow.Visibility = Visibility.Collapsed;
    }

    /// <summary>The short form for the first start: one list, without what hardly anyone changes.</summary>
    public bool IsFirst
    {
        get;
        set
        {
            field = value;
            if (!value) return;
            Groups.Visibility = SortButton.Visibility = Visibility.Collapsed;
            foreach (var group in new[] { Flying, Mods, Itself })
            {
                group.Visibility = Visibility.Visible;
                foreach (var row in group.Children.OfType<OptionRow>().Where(r => r.Extra)) row.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void GroupChosen(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Groups || IsFirst || Itself is null || Groups.SelectedIndex < 0) return;
        _lastGroup = Groups.SelectedIndex;
        StackPanel[] all = [Flying, Mods, Itself];
        for (var i = 0; i < all.Length; i++) all[i].Visibility = i == Groups.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Config(object sender, RoutedEventArgs e) => ChooseConfig(this);
    private void Library(object sender, RoutedEventArgs e) => ChooseLibrary(this);
    private void Downloads(object sender, RoutedEventArgs e) => ChooseDownloads(this);
    private void SortNow(object sender, RoutedEventArgs e) => _ = App.Model.SortNow();

    private void SaveBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Save a backup", Filter = "Feather backup|*.feather", FileName = $"Feather {DateTime.Now:yyyy-MM-dd}.feather" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = App.Model.SaveBackup(dialog.FileName);
    }

    private void RestoreBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Restore a backup", Filter = "Feather backup|*.feather" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = App.Model.RestoreBackup(dialog.FileName);
    }

    private async void UpdateSelf(object sender, RoutedEventArgs e)
    {
        if (await App.Model.UpdateSelf()) App.Quit();
    }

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

    public static void ChooseLibrary(DependencyObject from)
    {
        if (Folder(from, "Choose the Feather folder", App.Model.LibraryPath) is { } folder) _ = App.Model.UseLibrary(folder);
    }

    public static void ChooseDownloads(DependencyObject from)
    {
        if (Folder(from, "Choose where downloads go", App.Model.DownloadFolder) is { } folder) _ = App.Model.UseDownloadFolder(folder);
    }
}
