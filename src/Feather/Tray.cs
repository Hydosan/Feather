using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Feather;

/// <summary>The feather by the clock. A click opens Feather, and its menu starts a flight.</summary>
public sealed partial class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon = new() { Text = "Feather" };
    private readonly ContextMenu _menu = new();
    private readonly MainWindow _window;

    public Tray(MainWindow window)
    {
        _window = window;
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) App.ShowWindow(); };
        _icon.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) OpenMenu(); };
        _icon.BalloonTipClicked += (_, _) => { App.ShowWindow(); _clicked?.Invoke(); };
        UseLook();
        _icon.Visible = true;
    }

    public void UseLook()
    {
        using var file = Application.GetResourceStream(new Uri($"/Feather;component/Icons/{(App.TaskbarIsLight ? "Black" : "White")}.ico", UriKind.Relative)).Stream;
        var old = _icon.Icon;
        _icon.Icon = new System.Drawing.Icon(file, Forms.SystemInformation.SmallIconSize);
        old?.Dispose();
    }

    private Action? _clicked;

    public void Tell(string title, string text, Action? clicked = null)
    {
        _clicked = clicked;
        _icon.ShowBalloonTip(6000, title, text, Forms.ToolTipIcon.None);
    }

    private void OpenMenu()
    {
        Fill(_menu);
        _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        // A menu only closes when you click elsewhere if its program is in front.
        SetForegroundWindow(new WindowInteropHelper(_window).EnsureHandle());
        _menu.IsOpen = true;
    }

    /// <summary>One entry for each preset, then the rest.</summary>
    internal static void Fill(ContextMenu menu)
    {
        var model = App.Model;
        menu.Items.Clear();
        void Add(string text, Action run, bool enabled = true)
        {
            var item = new MenuItem { Header = text.Replace("_", "__"), IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        Add("Open Feather", App.ShowWindow);
        menu.Items.Add(new Separator());
        foreach (var preset in model.Presets) Add($"Fly {preset.Name}", () => _ = model.Fly(preset), model is { HasSim: true, SimRunning: false });
        Add(model.SimRunning ? "The sim is running" : model.Presets.Count > 0 ? "Fly with the mods on now" : "Fly", () => _ = model.Fly(), model is { HasSim: true, SimRunning: false });
        menu.Items.Add(new Separator());
        Add("Close Feather", App.Quit);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
