using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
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
            if (e.PropertyName is nameof(AppModel.Leaving)) ShowLeaving(_model.Leaving);
            if (e.PropertyName is "" or nameof(AppModel.Ambient)) Ambient.Picture = _model.Ambient;
            if (e.PropertyName is "" or nameof(AppModel.TextScale)) Scale();
        };
        Ambient.Picture = _model.Ambient;
        if (_model.Screen != Screen.Fly) Show(_model.Screen); // Settings can choose the first page.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _model.Leaving is not { } leaving) return;
            leaving.Done.TrySetResult();
            e.Handled = true;
        };
        SizeChanged += (_, _) => Scale();
        DpiChanged += (_, e) => Pictures.FitTo(Zoom * e.NewDpi.DpiScaleX);
        SourceInitialized += (_, _) => Pictures.FitTo(Zoom * VisualTreeHelper.GetDpi(this).DpiScaleX);
        Activated += (_, _) => _model.CameBack();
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
            else if (e.Key == Key.V && (Keyboard.FocusedElement is not TextBox box || box == Library.Find) && Pasted()) { }
            else if (e.Key == Key.F && _model.ShowsLibrary) { Nav.SelectedIndex = (int)Screen.Library; Library.FocusSearch(); }
            else return;
            e.Handled = true;
        };
    }

    /// <summary>Ctrl+V anywhere, with a GitHub link copied, shows what can be installed from it.</summary>
    internal bool Pasted()
    {
        if (AppModel.Copied() is not { } link) return false;
        _ = _model.PasteLink(_model.Screen == Screen.Tools, link);
        return true;
    }

    /// <summary>Draws everything larger when asked, as far as the window has room for it.</summary>
    private void Scale()
    {
        var scale = Math.Max(1, Math.Min(_model.TextScale, Math.Min(ActualWidth / 1000, ActualHeight / 620)));
        if (Math.Abs(scale - Zoom) < 0.005) return;
        Zoom = scale;
        Stage.LayoutTransform = scale == 1 ? Transform.Identity : new ScaleTransform(scale, scale);
        Chrome.CaptionHeight = 48 * scale;
        Pictures.FitTo(scale * VisualTreeHelper.GetDpi(this).DpiScaleX);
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

    // --- While the sim starts ---

    private async void ShowLeaving(Departure? leaving)
    {
        if (leaving is null)
        {
            await Takeoff.ToAsync(OpacityProperty, 0, 260);
            if (_model.Leaving is not null) return;
            Takeoff.Visibility = Visibility.Collapsed;
            TakeoffZoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            TakeoffZoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            return;
        }
        var onPicture = _model.Hero is not null && !App.IsContrast;
        TakeoffArt.Visibility = App.IsContrast ? Visibility.Hidden : Visibility.Visible;
        TakeoffShade.Visibility = onPicture ? Visibility.Visible : Visibility.Hidden;
        TakeoffWords.Resources.MergedDictionaries.Clear();
        if (onPicture) TakeoffWords.Resources.MergedDictionaries.Add(Pages.FlyPage.White);
        TakeoffWords.DataContext = leaving;
        (Takeoff.Visibility, Takeoff.VerticalAlignment) = (Visibility.Visible, VerticalAlignment.Top);
        Takeoff.To(OpacityProperty, 1, 0);
        var full = Host.ActualHeight + Strip.ActualHeight;
        // Starts as the picture on Home and grows down over the page.
        TakeoffZoom.To(ScaleTransform.ScaleXProperty, 1.06, 6000, 1);
        TakeoffZoom.To(ScaleTransform.ScaleYProperty, 1.06, 6000, 1);
        TakeoffWords.To(OpacityProperty, 1, 420, 0);
        await Takeoff.ToAsync(HeightProperty, full, 620, Fly.BannerHeight, inOut: true);
        // From here on it follows the window's own size.
        Takeoff.BeginAnimation(HeightProperty, null);
        Takeoff.VerticalAlignment = VerticalAlignment.Stretch;
    }

    private void StopLeaving(object sender, MouseButtonEventArgs e) => _model.Leaving?.Done.TrySetResult();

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
    private void OpenLinkPage(object sender, RoutedEventArgs e)
    {
        if (_model.Sheet is not LinkSheet { Page: { } page } sheet) return;
        sheet.Result.TrySetResult(false);
        _model.OpenPage(page);
    }

    private void ScrimClicked(object sender, MouseButtonEventArgs e) => _model.Sheet?.Result.TrySetResult(false);

    private void FocusText(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        box.Focus();
        box.SelectAll();
    }

    // --- Settings ---

    private void OpenSettings(object sender, RoutedEventArgs e) => _ = _model.Ask(new SettingsSheet(_model));
    internal void OpenSettingsForCheck() => OpenSettings(this, new RoutedEventArgs());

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

    // --- A newer Feather ---

    private void OpenUpdate(object sender, RoutedEventArgs e) { if (!_model.IsUpdatingItself) _ = _model.ShowUpdate(); }

    /// <summary>Downloads it, hands over to the setup program and closes. That opens Feather again when it's done.</summary>
    private async void UpdateFeather(object sender, RoutedEventArgs e)
    {
        if (await _model.UpdateSelf()) App.Quit();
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

    private static bool IsPicture(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".bmp" or ".gif" or ".webp";
    private static string[] Dropped(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];

    private string[] _hovering = [];
    private DropRow? _hint;
    private AnimationClock? _march;
    private CancellationTokenSource? _look;
    private Task<IReadOnlyList<Inspection>>? _looking;
    private bool _mayHaveLeft;

    protected override void OnPreviewDragEnter(DragEventArgs e) => Hover(e);
    protected override void OnPreviewDragOver(DragEventArgs e) => Hover(e);

    private void Hover(DragEventArgs e)
    {
        var paths = Dropped(e);
        e.Handled = true; // Text boxes would turn files away by themselves.
        if (paths.Length > 0) _ = ShowDrop(paths);
        e.Effects = paths.Length > 0 && _hint?.IsRefused != true ? DragDropEffects.Copy : DragDropEffects.None;
    }

    protected override void OnPreviewDragLeave(DragEventArgs e)
    {
        // Moving from one part of the window to the next also counts as leaving, so wait and see.
        _mayHaveLeft = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => { if (_mayHaveLeft) HideDrop(); });
    }

    protected override async void OnPreviewDrop(DragEventArgs e)
    {
        e.Handled = true;
        var paths = Dropped(e);
        if (paths.Length > 0) await LetGo(paths);
    }

    /// <summary>A picture dropped while a mod is open becomes that mod's picture.</summary>
    private AddonRow? PictureFor(string[] paths) => paths is [var one] && IsPicture(one) && _model is { Screen: Screen.Library, Selected: { } row } ? row : null;

    /// <summary>Covers the window with what's being dragged, and finds out meanwhile whether it can be installed.</summary>
    private async Task ShowDrop(string[] paths)
    {
        _mayHaveLeft = false;
        if (_hint is not null && paths.SequenceEqual(_hovering)) return;
        _look?.Cancel();
        _hovering = paths;
        var look = _look = new CancellationTokenSource();
        var hint = _hint = new DropRow("Drop to install", paths.Length == 1 ? Inspector.NameOf(paths[0]) : $"{paths.Length} items");
        DropHint.DataContext = hint;
        Browse.SetCovered(true);
        Studios.SetCovered(true);
        DropHint.Visibility = Visibility.Visible;
        DropHint.To(OpacityProperty, 1, 140);
        foreach (var way in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty }) DropScale.To(way, 1, 220, 0.96);
        if (Motion.Enabled) _march ??= DropFrame.Endlessly(Shape.StrokeDashOffsetProperty, new DoubleAnimation(0, -10, TimeSpan.FromSeconds(0.9)));

        if (_model.Sheet is not (null or SettingsSheet)) hint.Refuse("Close what's open first, then drag it in again.");
        else if (PictureFor(paths) is { } row)
        {
            (hint.Title, hint.Name) = ("Drop to use this picture", $"For {row.Title}");
            hint.Picture = await Task.Run(() => Pictures.Read(paths[0], 800));
        }
        else
        {
            try
            {
                _looking = _model.LookAt(paths, look.Token);
                var looks = await _looking;
                if (!look.IsCancellationRequested) await _model.Describe(hint, looks);
            }
            catch (OperationCanceledException) { /* It was dragged away again. */ }
        }
    }

    private async void HideDrop()
    {
        if (_hint is null) return;
        (_hint, _hovering) = (null, []);
        _look?.Cancel();
        Browse.SetCovered(_model.Sheet is not null);
        Studios.SetCovered(_model.Sheet is not null);
        await DropHint.ToAsync(OpacityProperty, 0, 140);
        if (_hint is not null) return;
        DropHint.Visibility = Visibility.Collapsed;
        DropFrame.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
        _march.End();
        _march = null;
    }

    private async Task LetGo(string[] paths)
    {
        var refused = _hint?.IsRefused == true && _model.Sheet is not (null or SettingsSheet);
        var looking = _hint is not null && paths.SequenceEqual(_hovering) ? _looking : null;
        _look = null; // What it found is still needed.
        _looking = null;
        HideDrop();
        if (refused) return;
        if (PictureFor(paths) is { } row) await _model.SetPicture(row, paths[0]);
        else await _model.Receive(paths, looking);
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
