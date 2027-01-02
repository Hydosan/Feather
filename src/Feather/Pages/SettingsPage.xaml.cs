using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Feather.Controls;
using Feather.Core;
using Microsoft.Win32;

namespace Feather.Pages;

/// <summary>Everything that can be set, by subject, with what Feather knows about this PC and its folders.</summary>
public partial class SettingsPage : UserControl
{
    private static int _last;
    private readonly AppModel _model = App.Model;
    private readonly (StackPanel Page, string Title, string Text)[] _pages;

    public SettingsPage()
    {
        InitializeComponent();
        _pages =
        [
            (Flying, "Flying", "Your PC, and how the sim starts on it."),
            (Mods, "Mods", "Where they live and how they're kept up to date."),
            (Getting, "Get mods", "What happens when you download one."),
            (Look, "Look", "How Feather looks."),
            (Starting, "Starting", "When Feather runs, and quick ways into the sim."),
            (Saving, "Backup", "For a new PC, or to be on the safe side."),
            (Itself, "About Feather", "Its version, updates and keys."),
        ];
        VersionText.Text = $"Feather {AppModel.Version}";
        Keys.ItemsSource = new[]
        {
            new FactRow("Ctrl 1 to 7", "Open a page"), new FactRow("Ctrl F", "Search your mods"),
            new FactRow("Ctrl Z", "Undo the last change"), new FactRow("Esc", "Close what's open"),
            new FactRow("Ctrl click", "Select several mods"), new FactRow("Enter", "Go ahead"),
        };
        if (!_model.CanUpdateItself) SelfButtons.Visibility = SelfRows.Visibility = Visibility.Collapsed;
        Sections.SelectedIndex = _last;
        _ = _model.MeasureSpace();
    }

    /// <summary>Opens on one of the sections, counted from the top.</summary>
    public static void OpenOn(int section) => _last = section;
    internal int Count => _pages.Length;
    internal void Choose(int section) => Sections.SelectedIndex = section;

    private void SectionChosen(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Sections || _pages is null || Sections.SelectedIndex < 0) return;
        var down = Sections.SelectedIndex >= _last;
        _last = Sections.SelectedIndex;
        for (var i = 0; i < _pages.Length; i++) _pages[i].Page.Visibility = i == _last ? Visibility.Visible : Visibility.Collapsed;
        (SectionTitle.Text, SectionText.Text) = (_pages[_last].Title, _pages[_last].Text);
        Scroll.ScrollToTop();
        if (!IsLoaded) return;
        Pages.To(OpacityProperty, 1, 180, 0);
        Slide.To(TranslateTransform.YProperty, 0, 240, down ? 18 : -18);
    }

    private void Done(object sender, RoutedEventArgs e) => _model.Sheet?.Result.TrySetResult(true);

    private void Community(object sender, RoutedEventArgs e) => Options.ChooseCommunity(this);
    private void Library(object sender, RoutedEventArgs e) => Options.ChooseLibrary(this);
    private void Downloads(object sender, RoutedEventArgs e) => Options.ChooseDownloads(this);
    private void OpenLibrary(object sender, RoutedEventArgs e) => _model.OpenFolder(_model.LibraryPath);
    private void OpenCommunity(object sender, RoutedEventArgs e) => _model.OpenFolder(_model.CommunityPath);
    private void OpenDownloads(object sender, RoutedEventArgs e) => _model.OpenFolder(_model.DownloadFolder);
    private void OpenData(object sender, RoutedEventArgs e) => _model.OpenDataFolder();
    private void SortNow(object sender, RoutedEventArgs e) => _ = _model.SortNow();
    private void BlockSite(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is string site) _model.BlockAdsOn(site, block: true); }
    private void AddShortcut(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is Preset preset) _ = _model.MakeShortcut(preset); }
    private void RestoreSim(object sender, RoutedEventArgs e) => _ = _model.RestoreBackup();
    private void SetUpAgain(object sender, RoutedEventArgs e) => _ = _model.SetUpAgain();

    private void SaveBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Title = "Save a backup", Filter = "Feather backup|*.feather", FileName = $"Feather {DateTime.Now:yyyy-MM-dd}.feather" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = _model.SaveBackup(dialog.FileName);
    }

    private void RestoreBackup(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Restore a backup", Filter = "Feather backup|*.feather" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = _model.RestoreBackup(dialog.FileName);
    }

    private void Check(object sender, RoutedEventArgs e) => _ = _model.CheckSelf(asked: true);
    private void Update(object sender, RoutedEventArgs e) => _ = _model.ShowUpdate();
    private void News(object sender, RoutedEventArgs e) => _ = _model.ShowNews();

    private void OpenProject(object sender, RoutedEventArgs e)
    {
        _model.Sheet?.Result.TrySetResult(true);
        _model.OpenPage(_model.SelfPage);
    }
}
