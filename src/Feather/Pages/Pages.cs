using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Feather.Controls;
using Feather.Core;
using Microsoft.Win32;

namespace Feather.Pages;

public partial class NoSim : UserControl
{
    public NoSim() => InitializeComponent();
    private void Again(object sender, RoutedEventArgs e) => _ = App.Model.LookAgain();
    private void Find(object sender, RoutedEventArgs e)
    {
        if (App.Model.HasSim) Options.ChooseConfig(this);
        else Options.ChooseCommunity(this);
    }
}

/// <summary>Home: what you're about to fly with, what needs doing first, and the flight itself.</summary>
public partial class FlyPage : UserControl
{
    internal static readonly ResourceDictionary White = new() { Source = new Uri("/Feather;component/Theme/Night.xaml", UriKind.Relative) };
    private readonly AppModel _model = App.Model;

    public FlyPage()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Banner.Height = Math.Clamp(ActualHeight * 0.42, 210, 440);
        _model.PropertyChanged += (_, e) => { if (e.PropertyName is "" or nameof(AppModel.Hero)) Dress(); };
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is "" or nameof(AppModel.HeroTitle) && HeroName.Text is var old && old != _named)
            {
                // The words change with the picture, not before it.
                _named = old;
                HeroName.To(OpacityProperty, 1, 420, 0.15);
            }
        };
        App.LookChanged += Dress;
        Dress();
    }

    private string _named = "";
    internal double BannerHeight => Banner.ActualHeight > 0 ? Banner.ActualHeight : 320;

    /// <summary>On a picture the words are white in both looks. Without one they follow the page.</summary>
    private void Dress()
    {
        var onPicture = _model.Hero is not null && !App.IsContrast;
        Art.Visibility = App.IsContrast ? Visibility.Hidden : Visibility.Visible;
        Shade.Visibility = Credit.Visibility = onPicture ? Visibility.Visible : Visibility.Hidden;
        Backdrop.Visibility = onPicture ? Visibility.Visible : Visibility.Hidden;
        BackdropCredit.Visibility = onPicture && _model.HeroCredit is not null ? Visibility.Visible : Visibility.Hidden;
        if (onPicture == Words.Resources.MergedDictionaries.Contains(White)) return;
        if (onPicture) Words.Resources.MergedDictionaries.Add(White);
        else Words.Resources.MergedDictionaries.Clear();
    }

    private static T? Of<T>(object sender) where T : class => ((FrameworkElement)sender).DataContext as T;

    private void OpenTile(object sender, RoutedEventArgs e)
    {
        if (Of<PresetTile>(sender) is { } tile) _model.OpenTile(tile);
    }

    private void EditPreset(object sender, RoutedEventArgs e)
    {
        if (Of<PresetTile>(sender)?.Preset is { } preset) _ = _model.EditPreset(preset);
    }

    private void OpenCheck(object sender, RoutedEventArgs e)
    {
        if (Of<CheckRow>(sender) is not { } check) return;
        if (check.Screen == Screen.Library && !check.IsDone) (_model.Kind, _model.Filter) = (_model.Kinds[0], _model.Filters[^1]);
        _model.Screen = check.Screen;
    }

    private void Go(object sender, RoutedEventArgs e) => _ = _model.NeedsReady ? _model.GetReady() : _model.Fly();

    private void OtherWays(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = MoreWays, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string text, Func<Task> run)
        {
            var item = new MenuItem { Header = text };
            item.Click += (_, _) => _ = run();
            menu.Items.Add(item);
        }
        if (_model.NeedsReady) Add("Fly as it is now", () => _model.Fly());
        Add("Fly once without mods", _model.FlyWithoutMods);
        if (_model.ActivePreset is { } preset) Add("Change this preset", () => _model.EditPreset(preset));
        menu.IsOpen = true;
    }

    private void Answer(object sender, RoutedEventArgs e) => _ = ((Act)((Button)sender).Tag).Run();
    private void Measure(object sender, RoutedEventArgs e) => _ = _model.Measure();
    private void OpenStarters(object sender, RoutedEventArgs e) => _model.Screen = Screen.Browse;
    private void GetPlan(object sender, RoutedEventArgs e) => _ = _model.GetPlan();
    private void PlanKey(object sender, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) _ = _model.GetPlan(); }
    private void ForgetPlan(object sender, RoutedEventArgs e) => _model.ForgetPlan();

    private void OpenCrash(object sender, RoutedEventArgs e)
    {
        if (Of<FlightRow>(sender) is { } flight) _ = _model.ShowCrash(flight.Session);
    }

    private void OpenShot(object sender, RoutedEventArgs e)
    {
        if (Of<ShotRow>(sender) is { } shot) _model.OpenShot(shot);
    }
}

public partial class LibraryPage : UserControl
{
    private double DetailWidth => ActualWidth < 1100 ? 310 : 356;
    private readonly AppModel _model = App.Model;
    private bool _isOpen;
    private AddonRow? _shown;

    public LibraryPage()
    {
        InitializeComponent();
        _model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is "" or nameof(AppModel.Selected) or nameof(AppModel.IsChoosing)) ShowDetail();
        };
        SizeChanged += (_, _) => { if (_isOpen) DetailColumn.Width = new GridLength(DetailWidth); };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && IsPicking) { StopPicking(); e.Handled = true; } };
    }

    private void PasteLink(object sender, RoutedEventArgs e) => _ = _model.PasteLink(forTools: false);
    public void FocusSearch() => Dispatcher.BeginInvoke(() => { Find.Focus(); Find.SelectAll(); });

    // --- Several mods at once ---

    public bool IsPicking => Items.SelectionMode == SelectionMode.Multiple;

    private void Picked(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == Items) _model.Choose([.. Items.SelectedItems.Cast<AddonRow>()]);
    }

    private void TogglePicking(object sender, RoutedEventArgs e)
    {
        if (IsPicking) { StopPicking(); return; }
        Items.SelectionMode = SelectionMode.Multiple;
        PickButton.Content = "Done";
    }

    private void StopPicking()
    {
        Items.SelectionMode = SelectionMode.Extended;
        Items.UnselectAll();
        PickButton.Content = "Select";
    }

    private void ClearChoice(object sender, RoutedEventArgs e) => StopPicking();
    private void PickAll(object sender, RoutedEventArgs e) => Items.SelectAll();
    private void ChosenOn(object sender, RoutedEventArgs e) => _ = _model.SwitchChosen(true);
    private void ChosenOff(object sender, RoutedEventArgs e) => _ = _model.SwitchChosen(false);
    private void RemoveChosen(object sender, RoutedEventArgs e) => _ = _model.RemoveChosen();

    private void Menu(object sender, IEnumerable<(string Text, Action Run)> choices)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (text, run) in choices)
        {
            var item = new MenuItem { Header = text.Replace("_", "__") };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ChosenPreset(object sender, RoutedEventArgs e) => Menu(sender, _model.Presets.Select(p => (p.Name, (Action)(() => _model.AddChosenTo(p)))));
    private void ChosenKind(object sender, RoutedEventArgs e) => Menu(sender, ModSheet.Kinds.Select(k => (k.Name, (Action)(() => _ = _model.MoveChosen(k.Kind)))));

    private void ShowDetail()
    {
        var (row, several) = (_model.Selected, _model.IsChoosing);
        var tile = row is not null && row != _shown && !several ? PlaceOf(row) : null;
        Detail.Visibility = several ? Visibility.Collapsed : Visibility.Visible;
        Several.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
        var open = several || row is not null;
        if (open != _isOpen)
        {
            _isOpen = open;
            DetailColumn.Width = new GridLength(open ? DetailWidth : 0);
            if (open) DetailSlide.To(TranslateTransform.XProperty, 0, 260, 40);
        }
        if (row == _shown) return;
        _shown = row;
        if (row is null || several) return;
        Detail.ScrollToTop();
        Detail.To(OpacityProperty, 1, 200, 0);
        // The grid just got narrower, so keep the chosen picture in sight.
        Dispatcher.BeginInvoke(() =>
        {
            Items.ScrollIntoView(row);
            if (tile is { } from && _shown == row) _ = Grow(from, row);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Where a mod's picture is in the grid, while it's in sight.</summary>
    private Rect? PlaceOf(AddonRow row)
    {
        if (!Motion.Enabled || !IsVisible || row.Picture is null || Items.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item || Find<AddonArt>(item) is not { ActualWidth: > 0 } art) return null;
        var at = new Rect(art.TranslatePoint(new Point(), Root), art.RenderSize);
        return at.Bottom > 0 && at.Top < Root.ActualHeight ? at : null;

        static T? Find<T>(DependencyObject under) where T : class
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
            {
                var child = VisualTreeHelper.GetChild(under, i);
                if ((child as T ?? Find<T>(child)) is { } found) return found;
            }
            return null;
        }
    }

    private int _flight;
    /// <summary>How many pictures have grown into the details, for the window check.</summary>
    internal int Grown { get; private set; }

    /// <summary>Lets the picture travel from its tile to its place in the details, so it's clear which mod this is.</summary>
    private async Task Grow(Rect from, AddonRow row)
    {
        if (DetailArt.ActualWidth < 1) return;
        var flight = ++_flight;
        var at = DetailArt.TranslatePoint(new Point(), Root);
        var to = new Rect(at.X - DetailSlide.X, at.Y, DetailArt.ActualWidth, DetailArt.ActualHeight);
        var (scale, move) = (new ScaleTransform(), new TranslateTransform());
        Flyer.RenderTransform = new TransformGroup { Children = { scale, move } };
        (Flyer.Width, Flyer.Height, Flyer.Picture, Flyer.Visibility) = (to.Width, to.Height, row.Picture, Visibility.Visible);
        DetailArt.Opacity = 0;
        scale.To(ScaleTransform.ScaleXProperty, 1, 320, from.Width / to.Width);
        scale.To(ScaleTransform.ScaleYProperty, 1, 320, from.Height / to.Height);
        move.To(TranslateTransform.XProperty, to.X, 320, from.X);
        await move.ToAsync(TranslateTransform.YProperty, to.Y, 320, from.Y);
        if (flight != _flight) return; // Another one set off in the meantime.
        Grown++;
        DetailArt.Opacity = 1;
        (Flyer.Visibility, Flyer.Picture) = (Visibility.Collapsed, null);
    }

    /// <summary>Everything that isn't needed every day.</summary>
    private void More(object sender, RoutedEventArgs e) => With(r => Menu(sender, MoreFor(r)));

    internal IEnumerable<(string Text, Action Run)> MoreFor(AddonRow row)
    {
        yield return ("Open its folder", () => _model.Reveal(row.Addon.Path));
        if (row.Page is { } page) yield return ("Open its page", () => _model.OpenPage(page));
        yield return ("Check its files", () => _ = _model.Check(row));
        if (row.Previous is { } previous) yield return ($"Go back to {previous}", () => _ = _model.RollBack(row));
        if (row.HasOwnPicture) yield return ("Use its own picture again", () => _ = _model.SetPicture(row, null));
        yield return ("Remove", () => _ = _model.Remove(row));
    }

    private async void InstallFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Install mods", Filter = "Mod archives|*.zip;*.7z;*.rar;*.tar;*.gz;*.tgz", Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        await _model.Receive(dialog.FileNames);
    }

    private void GetMods(object sender, RoutedEventArgs e) => _model.Screen = Screen.Browse;

    private void ChangePicture(object sender, RoutedEventArgs e)
    {
        if (_model.Selected is not { } row) return;
        var dialog = new OpenFileDialog { Title = $"Choose a picture for {row.Title}", Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = _model.SetPicture(row, dialog.FileName);
    }

    private void With(Action<AddonRow> act)
    {
        if (_model.Selected is { } row) act(row);
    }

    private void CheckUpdates(object sender, RoutedEventArgs e) => _ = _model.CheckUpdates(tell: true);
    private void UpdateAll(object sender, RoutedEventArgs e) => _ = _model.UpdateAll();
    private void Favourite(object sender, RoutedEventArgs e) => With(r => r.IsFavourite = !r.IsFavourite);
    private void Update(object sender, RoutedEventArgs e) => With(r => _ = _model.UpdateMod(r));
    private void Configure(object sender, RoutedEventArgs e) => With(r => _ = _model.Configure(r));
    private void OpenLivery(object sender, RoutedEventArgs e) { if (((FrameworkElement)sender).DataContext is AddonRow livery) _model.Selected = livery; }
    private void LookFor(object sender, RoutedEventArgs e) => With(r => { if (r.Lacks is { } package) _model.LookFor(package); });
    private void Fix(object sender, RoutedEventArgs e) => _ = _model.FixAddons();
}

/// <summary>One recommended mod or tool.</summary>
public partial class PickCard : UserControl
{
    public PickCard() => InitializeComponent();
    private void Install(object sender, RoutedEventArgs e) { if (DataContext is PickRow row) _ = App.Model.InstallPick(row); }
    private void Open(object sender, RoutedEventArgs e) { if (DataContext is PickRow row) App.Model.OpenPage(row.Pick.Page); }
}

/// <summary>A recommended mod shown large.</summary>
public partial class LeadCard : UserControl
{
    public LeadCard()
    {
        InitializeComponent();
        Loaded += (_, _) => { App.LookChanged += Dress; Dress(); };
        Unloaded += (_, _) => App.LookChanged -= Dress;
        MouseEnter += (_, _) => Grow(1.03);
        MouseLeave += (_, _) => Grow(1);
    }

    private void Grow(double to)
    {
        Zoom.To(ScaleTransform.ScaleXProperty, to, 420);
        Zoom.To(ScaleTransform.ScaleYProperty, to, 420);
    }

    private void Dress()
    {
        Art.Visibility = Shade.Visibility = App.IsContrast ? Visibility.Hidden : Visibility.Visible;
        Words.Resources.MergedDictionaries.Clear();
        if (!App.IsContrast) Words.Resources.MergedDictionaries.Add(FlyPage.White);
    }

    private void Install(object sender, RoutedEventArgs e) { if (DataContext is PickRow row) _ = App.Model.InstallPick(row); }
    private void Open(object sender, RoutedEventArgs e) { if (DataContext is PickRow row) App.Model.OpenPage(row.Pick.Page); }
}

public partial class TunePage : UserControl
{
    public TunePage() => InitializeComponent();
    private void Apply(object sender, RoutedEventArgs e) => _ = App.Model.ApplyTuning();
    private void Restore(object sender, RoutedEventArgs e) => _ = App.Model.RestoreBackup();
    private void Measure(object sender, RoutedEventArgs e) => _ = App.Model.Measure();
    private void OpenWindows(object sender, RoutedEventArgs e) => Tools.Open(App.Model.Hardware.GameMode ? "ms-settings:display-advancedgraphics" : "ms-settings:gaming-gamemode");
}

public partial class CleanPage : UserControl
{
    public CleanPage() => InitializeComponent();
    private void CleanClicked(object sender, RoutedEventArgs e) => _ = App.Model.Clean();
}

public partial class ToolsPage : UserControl
{
    public ToolsPage() => InitializeComponent();
    private void Retry(object sender, RoutedEventArgs e) => _ = App.Model.LoadTools();
    private void PasteLink(object sender, RoutedEventArgs e) => _ = App.Model.PasteLink(forTools: true);

    private void Use(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ToolRow row) _ = App.Model.UseTool(row);
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ToolRow row) _ = App.Model.RemoveTool(row);
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose a program", Filter = "Programs|*.exe", InitialDirectory = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles) };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = App.Model.AddTool(dialog.FileName);
    }

    private void OpenPage(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is ToolRow row) Tools.Open(row.Tool.Page);
    }

    private void OpenAutoFps(object sender, RoutedEventArgs e) => Tools.Open("https://github.com/ResetXPDR/MSFS_AutoFPS");
}
