using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Feather.Controls;
using Microsoft.Win32;

namespace Feather.Pages;

/// <summary>The studios' own apps, shown in here as if they were part of Feather, beside their mods from the library.</summary>
public partial class StudiosPage : UserControl
{
    private readonly AppModel _model = App.Model;
    private readonly Dictionary<StudioRow, AppDock> _docks = [];
    /// <summary>Apps that belong in here, and until when to wait for a window.</summary>
    private readonly Dictionary<StudioRow, DateTime> _wanted = [];
    private readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private bool _covered;

    public StudiosPage()
    {
        InitializeComponent();
        _look.Tick += (_, _) => Look();
        IsVisibleChanged += (_, _) => { if (IsVisible) { Look(); _look.Start(); } else if (_wanted.Count == 0) _look.Stop(); };
        _model.PropertyChanged += (_, e) => { if (e.PropertyName is "" or nameof(AppModel.Studio)) { Arrange(); if (IsVisible) Look(); } };
    }

    /// <summary>Another program's window draws above everything in this one, so it steps aside for sheets.</summary>
    public void SetCovered(bool covered)
    {
        _covered = covered;
        Arrange();
    }

    private void Arrange()
    {
        foreach (var (row, dock) in _docks) dock.Visibility = row == _model.Studio && row.IsInside && !_covered ? Visibility.Visible : Visibility.Hidden;
    }

    /// <summary>Follows what the apps do by themselves: show a start window first, restart after an update, or close.</summary>
    private void Look()
    {
        foreach (var row in _model.StudioRows.Where(r => r == _model.Studio || _wanted.ContainsKey(r)).ToList())
        {
            if (row.Program is not { } program) continue;
            if (_docks.GetValueOrDefault(row)?.HasGuest == true)
            {
                row.IsInside = row.IsOpen = true;
                continue;
            }
            var window = AppDock.WindowOf(program);
            row.IsOpen = window != 0;
            row.IsInside = false;
            if (!_wanted.TryGetValue(row, out var until)) continue;
            if (window != 0) Bring(row, window);
            else if (DateTime.UtcNow > until) _wanted.Remove(row);
        }
        Arrange();
    }

    private void Bring(StudioRow row, nint window)
    {
        if (!_docks.TryGetValue(row, out var dock))
        {
            _docks[row] = dock = new AppDock();
            Docks.Children.Add(dock);
            dock.UpdateLayout();
        }
        if (dock.Handle == 0) return; // Its place isn't made yet. The next look does it.
        if (dock.Take(window))
        {
            row.IsInside = true;
            row.Trouble = null;
            // It may close itself later, for example to update, and then its next window belongs here too.
            _wanted[row] = DateTime.UtcNow.AddMinutes(2);
            return;
        }
        _wanted.Remove(row);
        row.Trouble = $"Windows doesn't let Feather hold {row.AppName}, most likely because it runs as administrator. It works in its own window.";
    }

    public async Task Open(StudioRow row)
    {
        row.Trouble = null;
        _wanted[row] = DateTime.UtcNow.AddMinutes(1.5);
        _look.Start();
        if (!row.IsOpen) await _model.OpenStudio(row);
        Look();
    }

    /// <summary>Gives every program its own window back, before this one closes.</summary>
    public void ReleaseAll()
    {
        _look.Stop();
        _wanted.Clear();
        foreach (var dock in _docks.Values) dock.Release();
    }

    internal AppDock? DockOf(StudioRow row) => _docks.GetValueOrDefault(row);

    private void OpenApp(object sender, RoutedEventArgs e) { if (_model.Studio is { } row) _ = Open(row); }

    private void LetOut(object sender, RoutedEventArgs e)
    {
        if (_model.Studio is not { } row) return;
        _wanted.Remove(row);
        _docks.GetValueOrDefault(row)?.Release();
        Look();
    }

    private void CloseApp(object sender, RoutedEventArgs e)
    {
        if (_model.Studio is not { } row) return;
        _wanted.Remove(row);
        _docks.GetValueOrDefault(row)?.CloseGuest();
    }

    private void OpenMod(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not AddonRow row) return;
        _model.Kind = row.IsBought ? _model.Kinds[^1] : _model.Kinds[0];
        (_model.Filter, _model.Search) = (_model.Filters[0], "");
        _model.Screen = Screen.Library;
        _model.Selected = row;
    }

    private void OpenSite(object sender, RoutedEventArgs e) { if (_model.Studio is { } row) _model.OpenPage(row.Studio.Page); }

    private void Choose(object sender, RoutedEventArgs e)
    {
        if (_model.Studio is not { } row) return;
        var dialog = new OpenFileDialog { Title = $"Choose {row.AppName}", Filter = "Programs|*.exe", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = _model.UseStudioProgram(row, dialog.FileName);
    }
}
