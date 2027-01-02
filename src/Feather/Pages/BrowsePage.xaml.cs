using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Feather.Controls;
using Feather.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Feather.Pages;

/// <summary>A place to get mods. Url is null for Feather's own recommended page.</summary>
public sealed record Site(string Name, string? Url);

/// <summary>
/// Recommended mods, and the real mod sites in a built-in browser. Everything stays in this window:
/// links that open a new window open on top of the page, and downloads go to the chosen folder.
/// </summary>
public partial class BrowsePage : UserControl
{
    private static readonly Site[] All =
    [
        new("Recommended", null),
        new("flightsim.to", "https://flightsim.to/"),
        new("AVSIM", "https://library.avsim.net/"),
        new("GitHub", "https://github.com/topics/msfs2024"),
    ];

    /// <summary>One open page. Pages that links open sit on top of the one they came from.</summary>
    private sealed class Sheet(WebView2 view)
    {
        public WebView2 View => view;
        public CoreWebView2 Web => view.CoreWebView2;
        public int Blocked { get; set; }
        public int Downloads { get; set; }
        /// <summary>Closed for the person, but kept until its downloads are done.</summary>
        public bool Retired { get; set; }
        public string? Script { get; set; }
    }

    private readonly AppModel _model = App.Model;
    private readonly List<Sheet> _open = [];
    private CoreWebView2Environment? _engine;
    private Task<bool>? _starting;
    private bool _covered;
    private bool _syncing;

    public BrowsePage()
    {
        InitializeComponent();
        _syncing = true; // Nothing is fetched until the page is opened.
        Sites.ItemsSource = All;
        Sites.SelectedIndex = 0;
        _syncing = false;
        // The new month's list is nearly empty at first.
        TopMonth.Tag = $"https://flightsim.to/top-mods/{DateTime.Now.AddDays(-6):yyyy-MM}";
        IsVisibleChanged += (_, _) => { if (IsVisible) _ = _model.LoadPicks(); };
        _model.PageWanted += url => _ = Open(url);
        _model.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(AppModel.BlocksAds)) _ = AdsChanged(); };
        App.LookChanged += () => { foreach (var sheet in _open) UseLook(sheet.Web); };
    }

    private Sheet? Top => _open.LastOrDefault();
    public WebView2? View => Top?.View;
    public int PageCount => _open.Count;
    public bool ShowsPicks => Picks.Visibility == Visibility.Visible;

    /// <summary>The web view draws above everything else in the window, so it steps aside for sheets.</summary>
    public void SetCovered(bool covered)
    {
        _covered = covered;
        Arrange();
    }

    /// <summary>Web pages grow with the rest of Feather when text is set larger.</summary>
    public double Zoom { get; set { field = value; Arrange(); } } = 1;

    private void Arrange()
    {
        foreach (var sheet in _open) if (Math.Abs(sheet.View.ZoomFactor - Zoom) > 0.005) sheet.View.ZoomFactor = Zoom;
        foreach (var sheet in _open) sheet.View.Visibility = sheet == Top && !_covered ? Visibility.Visible : Visibility.Hidden;
    }

    private void ShowPicks(bool picks)
    {
        Picks.Visibility = picks ? Visibility.Visible : Visibility.Collapsed;
        Web.Visibility = Bar.Visibility = SaveBar.Visibility = picks ? Visibility.Collapsed : Visibility.Visible;
        Message.Visibility = picks ? Visibility.Collapsed : Visibility.Visible;
    }

    // --- Opening pages ---

    /// <summary>Shows an address in the browser, starting it the first time.</summary>
    public async Task Open(string url)
    {
        if (!IsWeb(url)) return;
        ShowPicks(false);
        if (!await (_starting ??= Start()))
        {
            _starting = null; // Lets a second try work, for example after installing WebView2.
            return;
        }
        while (_open.Count > 1) Close(_open[^1]);
        _open[0].Web.Navigate(url);
    }

    private async Task<bool> Start()
    {
        Message.Text = "Starting the browser";
        try
        {
            _engine = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_model.DataFolder, "browser"));
            Push(await Create());
            return true;
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            Web.Children.Clear();
            Message.Text = e is WebView2RuntimeNotFoundException
                ? "This needs Microsoft Edge WebView2, which is missing from this PC. Install it from Microsoft, then come back."
                : $"The browser couldn't start. {e.Message}";
            return false;
        }
    }

    private async Task<Sheet> Create()
    {
        var view = new WebView2 { AllowExternalDrop = false, Visibility = Visibility.Hidden };
        Web.Children.Add(view);
        await view.EnsureCoreWebView2Async(_engine);
        var sheet = new Sheet(view);
        await Prepare(sheet);
        return sheet;
    }

    private void Push(Sheet sheet)
    {
        if (sheet.Retired || _open.Contains(sheet)) return;
        _open.Add(sheet);
        Arrange();
        ShowAddress();
    }

    private void Close(Sheet sheet)
    {
        sheet.Retired = true;
        _open.Remove(sheet);
        sheet.View.Visibility = Visibility.Hidden;
        Arrange();
        if (_open.Count > 0) ShowAddress();
        Discard(sheet);
    }

    private void Discard(Sheet sheet)
    {
        // Closing the page would stop its downloads.
        if (!sheet.Retired || sheet.Downloads > 0 || !Web.Children.Contains(sheet.View)) return;
        Web.Children.Remove(sheet.View);
        sheet.View.Dispose();
    }

    private async Task Prepare(Sheet sheet)
    {
        var web = sheet.Web;
        var settings = web.Settings;
        settings.AreDevToolsEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        UseLook(web);

        // By itself the control closes the whole window when a page closes itself. Here only that page closes.
        if (typeof(CoreWebView2).GetField("privateWindowCloseRequested", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(web) is EventHandler<object> closesFeather)
            web.WindowCloseRequested -= closesFeather;

        // Getting a second mod from the same page is fine. Cameras, notifications and the rest aren't needed.
        web.PermissionRequested += (_, e) => e.State = e.PermissionKind == CoreWebView2PermissionKind.MultipleAutomaticDownloads ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        web.NavigationStarting += (_, e) =>
        {
            if (!IsWeb(e.Uri)) { e.Cancel = true; return; }
            if (!e.IsRedirected) sheet.Blocked = 0;
            if (sheet != Top) return;
            Loading.Value = -1;
            Loading.To(OpacityProperty, 1, 120);
        };
        web.NavigationCompleted += (_, _) =>
        {
            if (sheet != Top) return;
            Loading.To(OpacityProperty, 0, 200);
            Loading.Value = 0;
            Message.Text = "";
        };
        web.SourceChanged += (_, _) => ShowAddress();
        web.HistoryChanged += (_, _) => ShowAddress();
        web.WindowCloseRequested += (_, _) => { if (_open.IndexOf(sheet) > 0 || !_open.Contains(sheet)) Close(sheet); };
        web.NewWindowRequested += (_, e) => OpenOnTop(sheet, e);
        web.DownloadStarting += (_, e) => Downloading(sheet, e);

        foreach (var host in AdBlocker.AdHosts) web.AddWebResourceRequestedFilter($"*://*{host}/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        web.WebResourceRequested += (_, e) =>
        {
            // The filters above are loose, so the exact check is here.
            if (!AdBlocker.IsAd(e.Request.Uri) || !_model.BlocksAdsOn(AdBlocker.SiteOf(web.Source))) return;
            e.Response = _engine!.CreateWebResourceResponse(null, 403, "Blocked", "");
            sheet.Blocked++;
            if (sheet == Top) ShowShield();
        };
        await UseScript(sheet);
    }

    private static void UseLook(CoreWebView2 web) =>
        web.Profile.PreferredColorScheme = App.IsLight ? CoreWebView2PreferredColorScheme.Light : CoreWebView2PreferredColorScheme.Dark;

    /// <summary>Opens a link's new window on top of this page, still inside Feather. Back returns here.</summary>
    private async void OpenOnTop(Sheet from, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (!IsWeb(e.Uri) && e.Uri.Length > 0) return;
        // No browser lets a page open windows by itself, and windows from ad networks are ads.
        if (!e.IsUserInitiated || _model.BlocksAdsOn(AdBlocker.SiteOf(from.Web.Source)) && AdBlocker.IsAd(e.Uri))
        {
            from.Blocked++;
            ShowShield();
            return;
        }
        var wait = e.GetDeferral();
        try
        {
            var sheet = await Create();
            e.NewWindow = sheet.Web;
            // Many download buttons open an empty window that only starts the download, so wait for a real page.
            sheet.Web.ContentLoading += (_, _) => { if (sheet.Web.Source != "about:blank") Push(sheet); };
            _ = Task.Delay(2500).ContinueWith(_ => Push(sheet), TaskScheduler.FromCurrentSynchronizationContext());
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException)
        {
            _model.Say("That link couldn't open. Try it again.", failed: true);
        }
        finally
        {
            wait.Complete();
        }
    }

    private static bool IsWeb(string url) =>
        url == "about:blank" || Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    // --- Ads ---

    private async Task UseScript(Sheet sheet)
    {
        if (sheet.Script is not null) sheet.Web.RemoveScriptToExecuteOnDocumentCreated(sheet.Script);
        sheet.Script = await sheet.Web.AddScriptToExecuteOnDocumentCreatedAsync(AdBlocker.PageScript(_model.AdsAllowedOn, _model.BlocksAds));
    }

    private async Task AdsChanged()
    {
        foreach (var sheet in _open.ToList())
        {
            await UseScript(sheet);
            sheet.Web.Reload();
        }
        ShowShield();
    }

    private void ShowShield()
    {
        if (Top is not { } sheet) return;
        var site = AdBlocker.SiteOf(sheet.Web.Source);
        var blocks = _model.BlocksAdsOn(site);
        ShieldText.Text = !blocks ? "Ads on" : sheet.Blocked == 0 ? "No ads" : $"{sheet.Blocked} blocked";
        Shield.ToolTip = blocks ? $"Show ads on {site}. They help pay for the site." : $"Block ads on {site}";
        System.Windows.Automation.AutomationProperties.SetName(Shield, blocks ? $"Show ads on {site}" : $"Block ads on {site}");
    }

    private void ToggleAds(object sender, RoutedEventArgs e)
    {
        if (Top is not { } sheet) return;
        var site = AdBlocker.SiteOf(sheet.Web.Source);
        _model.BlockAdsOn(site, !_model.BlocksAdsOn(site));
    }

    // --- Downloads ---

    private void Downloading(Sheet sheet, CoreWebView2DownloadStartingEventArgs e)
    {
        // The page people were on when they pressed download. An empty window is only a stepping stone.
        var page = (sheet.Web.Source == "about:blank" || sheet != Top && _open.Count > 0 ? Top : sheet)?.Web.Source;
        var folder = _model.DownloadFolder;
        string file;
        try
        {
            Directory.CreateDirectory(folder);
            file = FreeName(folder, Path.GetFileName(e.ResultFilePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            e.Cancel = true;
            _model.Say($"Feather can't save to {folder}. Choose another download folder above the page.", failed: true);
            return;
        }
        e.ResultFilePath = file;
        var name = Path.GetFileName(file);
        // Programs keep the browser's own download list, because that's where its safety warnings are.
        e.Handled = !IsProgram(file);

        var download = e.DownloadOperation;
        var total = (double)(download.TotalBytesToReceive ?? 0);
        var job = _model.Begin($"Downloading {name}");
        job.ActionLabel = "Cancel";
        job.Action = download.Cancel;
        sheet.Downloads++;
        if (!_open.Contains(sheet)) Close(sheet);

        // A file the browser wants to ask about stops here with all its bytes in. Show its question.
        var asked = false;
        var stuck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        stuck.Tick += (_, _) =>
        {
            stuck.Stop();
            if (asked || download.State != CoreWebView2DownloadState.InProgress || total <= 0 || download.BytesReceived < total) return;
            asked = true;
            job.Text = $"{name} is waiting for your answer in the download list.";
            Top?.Web.OpenDefaultDownloadDialog();
        };
        download.BytesReceivedChanged += (_, _) =>
        {
            job.Progress = total > 0 ? download.BytesReceived / total : -1;
            stuck.Stop();
            stuck.Start();
        };
        download.StateChanged += async (_, _) =>
        {
            if (download.State == CoreWebView2DownloadState.InProgress) return;
            stuck.Stop();
            (job.ActionLabel, job.Action) = (null, null);
            sheet.Downloads--;
            Discard(sheet);
            if (download.State == CoreWebView2DownloadState.Interrupted)
            {
                if (download.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled) _model.Jobs.Remove(job);
                else _model.Fail(job, $"{name} stopped downloading. Try again from its page.");
                return;
            }
            await _model.Downloaded(file, job, page is not null && IsWeb(page) && page != "about:blank" ? new Uri(page).GetLeftPart(UriPartial.Path) : null);
        };
    }

    private static string FreeName(string folder, string name)
    {
        var file = Path.Combine(folder, name);
        for (var n = 2; File.Exists(file); n++) file = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        return file;
    }

    private static bool IsProgram(string file) => Path.GetExtension(file).ToLowerInvariant()
        is ".exe" or ".msi" or ".msix" or ".appx" or ".msixbundle" or ".appinstaller" or ".bat" or ".cmd" or ".ps1" or ".vbs" or ".js" or ".jar" or ".scr" or ".com" or ".reg" or ".lnk" or ".hta" or ".iso" or ".dll";

    private void ChooseDownloads(object sender, RoutedEventArgs e) => Options.ChooseDownloads(this);

    // --- Recommended ---

    private void PasteLink(object sender, RoutedEventArgs e) => _ = _model.PasteLink(forTools: false);
    private void Refresh(object sender, RoutedEventArgs e) => _ = _model.LoadPicks(again: true);
    private void OpenList(object sender, RoutedEventArgs e) => _ = Open((string)((FrameworkElement)sender).Tag);

    // --- Toolbar ---

    private void ShowAddress()
    {
        if (Top is not { } sheet) return;
        var web = sheet.Web;
        if (!Address.IsKeyboardFocused) Address.Text = web.Source == "about:blank" ? "" : web.Source;
        Back.IsEnabled = web.CanGoBack || _open.Count > 1;
        Forward.IsEnabled = web.CanGoForward;
        ShowShield();
        if (ShowsPicks) return;
        _syncing = true;
        Sites.SelectedIndex = Array.FindIndex(All, s => s.Url is not null && AdBlocker.SiteOf(s.Url) == AdBlocker.SiteOf(web.Source));
        _syncing = false;
    }

    private void SiteChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !IsInitialized || Sites.SelectedItem is not Site site) return;
        if (site.Url is null)
        {
            ShowPicks(true);
            _ = _model.LoadPicks();
        }
        // Going back to the site that is already open keeps its place.
        else if (Top is { } sheet && AdBlocker.SiteOf(sheet.Web.Source) == AdBlocker.SiteOf(site.Url)) ShowPicks(false);
        else _ = Open(site.Url);
    }

    private void GoBack(object sender, RoutedEventArgs e)
    {
        if (Top is not { } sheet) return;
        if (sheet.Web.CanGoBack) sheet.Web.GoBack();
        else if (_open.Count > 1) Close(sheet);
    }

    private void GoForward(object sender, RoutedEventArgs e) => Top?.Web.GoForward();
    private void Reload(object sender, RoutedEventArgs e) => Top?.Web.Reload();

    private void AddressFocused(object sender, KeyboardFocusChangedEventArgs e) => Dispatcher.BeginInvoke(Address.SelectAll);

    private void AddressKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Address.Text.Trim() is not { Length: > 0 } text || text.Contains(' ')) return;
        _ = Open(text.Contains("://") ? text : "https://" + text);
        View?.Focus();
    }
}
