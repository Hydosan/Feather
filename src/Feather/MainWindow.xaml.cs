using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Feather.Controls;
using Feather.Core;

namespace Feather;

public partial class MainWindow : Window
{
    private const double JobHeight = 50;
    private readonly AppModel _model = App.Model;
    private UIElement _shown;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        _shown = Fly;
        Nav.SelectedIndex = 0;
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppModel.Screen)) Show(_model.Screen);
            if (e.PropertyName is nameof(AppModel.Sheet)) ShowSheet(_model.Sheet);
            if (e.PropertyName is "" or nameof(AppModel.Ambient)) Ambient.Picture = _model.Ambient;
            if (e.PropertyName is "" or nameof(AppModel.TextScale)) Scale();
        };
        Ambient.Picture = _model.Ambient;
        SizeChanged += (_, _) => Scale();
        Strip.Height = _model.Jobs.Count * JobHeight; // Loading may already have had something to say.
        _model.Jobs.CollectionChanged += (_, _) => Strip.To(HeightProperty, _model.Jobs.Count * JobHeight, 220, Strip.ActualHeight);
        Strip.SizeChanged += (_, _) => SheetCard.Margin = new Thickness(0, 0, 0, Strip.ActualHeight); // Messages stay readable below a sheet.
        StateChanged += (_, _) =>
        {
            // A maximised window without a system frame hangs over the screen edge by its border.
            Stage.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness();
            MaximiseButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || _model.Sheet is not null) return;
            if (e.Key is Key.Z && _model.HasUndo && Keyboard.FocusedElement is not TextBox) _ = _model.GoBack();
            else if (e.Key is >= Key.D1 and <= Key.D7) Nav.SelectedIndex = e.Key - Key.D1;
            else if (e.Key == Key.F && _model.ShowsLibrary) { Nav.SelectedIndex = (int)Screen.Library; Library.FocusSearch(); }
            else return;
            e.Handled = true;
        };
    }

    /// <summary>Draws everything larger when asked, as far as the window has room for it.</summary>
    private void Scale()
    {
        var scale = Math.Max(1, Math.Min(_model.TextScale, Math.Min(ActualWidth / 1000, ActualHeight / 620)));
        if (Math.Abs(scale - Zoom) < 0.005) return;
        Zoom = scale;
        Stage.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
        Chrome.CaptionHeight = 48 * scale;
        Browse.Zoom = scale;
    }

    public double Zoom { get; private set; } = 1;

    // --- Moving between screens ---

    private void Navigated(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized && Nav.SelectedIndex >= 0) _model.Screen = (Screen)Nav.SelectedIndex;
    }

    private void Show(Screen screen)
    {
        Nav.SelectedIndex = (int)screen;
        UIElement next = screen switch
        {
            Screen.Library => Library,
            Screen.Browse => Browse,
            Screen.Studios => Studios,
            Screen.Tune => Tune,
            Screen.Clean => Clean,
            Screen.Tools => Tools,
            _ => Fly,
        };
        if (next == _shown) return;
        // The new screen arrives from the direction of its place in the menu.
        var from = Host.Children.IndexOf(next) > Host.Children.IndexOf(_shown) ? 32 : -32;
        _shown.Visibility = Visibility.Collapsed;
        next.Visibility = Visibility.Visible;
        _shown = next;
        if (next != Browse && next != Studios)
        {
            // A web page is its own window. It would keep the place it had at the start of the slide,
            // and sit too high or too low until something moved it. So Get mods only fades in,
            // and so does Studios, which holds other programs' windows.
            var slide = new TranslateTransform();
            next.RenderTransform = slide;
            slide.To(TranslateTransform.YProperty, 0, 260, from);
        }
        next.To(OpacityProperty, 1, 200, 0);
    }

    // --- Sheets ---

    private async void ShowSheet(Sheet? sheet)
    {
        Browse.SetCovered(sheet is not null);
        Studios.SetCovered(sheet is not null);
        if (sheet is null)
        {
            SheetSlide.To(TranslateTransform.YProperty, 12, 130);
            await SheetLayer.ToAsync(OpacityProperty, 0, 130);
            if (_model.Sheet is not null) return;
            SheetLayer.Visibility = Visibility.Collapsed;
            SheetContent.Content = null;
            return;
        }
        SheetContent.Content = sheet;
        SheetLayer.Visibility = Visibility.Visible;
        SheetSlide.To(TranslateTransform.YProperty, 0, 240, 16);
        SheetLayer.To(OpacityProperty, 1, 160);
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!SheetCard.IsKeyboardFocusWithin) SheetCard.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        });
    }

    private void SheetYes(object sender, RoutedEventArgs e) => _model.Sheet?.Result.TrySetResult(true);
    private void SheetNo(object sender, RoutedEventArgs e) => _model.Sheet?.Result.TrySetResult(false);
    private void ScrimClicked(object sender, MouseButtonEventArgs e) => _model.Sheet?.Result.TrySetResult(false);

    private void FocusText(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        box.Focus();
        box.SelectAll();
    }

    // --- Settings ---

    private void OpenSettings(object sender, RoutedEventArgs e) => _ = _model.Ask(new SettingsSheet(_model));

    /// <summary>Asks once how things should be. Every choice is already made, so skipping is fine.</summary>
    public async Task Welcome()
    {
        if (_model.NeedsSetup) await _model.FinishSetup(await _model.Ask(new WelcomeSheet(_model)));
    }

    private void DeletePreset(object sender, RoutedEventArgs e) => Wish(PresetWish.Delete);
    private void PresetShortcut(object sender, RoutedEventArgs e) => Wish(PresetWish.Shortcut);

    private void Wish(PresetWish wish)
    {
        if (_model.Sheet is not PresetSheet sheet) return;
        sheet.Wants = wish;
        sheet.Result.TrySetResult(false);
    }

    private void FindMissing(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is MissingRow row && _model.Sheet is MissingSheet sheet) sheet.Open(row);
    }

    private void OpenFile(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SettingsFile file && _model.Sheet is ModSheet sheet) _model.EditFile(sheet, file);
    }

    private void RestoreFile(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is SettingsFile file && _model.Sheet is ModSheet sheet) _model.RestoreFile(sheet, file);
    }

    // --- The strip ---

    private void JobAction(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not JobRow job) return;
        _model.Jobs.Remove(job);
        job.Action?.Invoke();
    }

    private void DismissJob(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is JobRow job) _model.Jobs.Remove(job);
    }

    // --- Dropping files ---

    private static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp";
    private static string[] Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        if (Dropped(e).Length > 0) DropHint.To(OpacityProperty, 0.95, 140);
    }

    protected override void OnDragOver(DragEventArgs e)
    {
        e.Effects = Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        DropHint.To(OpacityProperty, 0, 140);
    }

    protected override async void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        DropHint.To(OpacityProperty, 0, 140);
        var paths = Dropped(e);
        // A picture dropped while a mod is open becomes that mod's picture.
        if (paths is [var one] && IsPicture(one) && _model is { Screen: Screen.Library, Selected: { } row }) await _model.SetPicture(row, one);
        else foreach (var path in paths) await _model.Install(path);
    }

    // --- Window buttons ---

    private void Minimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximise(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    /// <summary>Closing only puts the window away when Feather stays by the clock.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (App.StaysOpen)
        {
            e.Cancel = true;
            Hide();
            App.WentAway();
            return;
        }
        // Programs shown inside Feather get their own window back before this one goes.
        Studios.ReleaseAll();
        _model.Leave();
    }
}
