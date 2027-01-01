using System.Windows;
using Feather.Controls;

namespace Feather;

/// <summary>The small window shown while Feather loads. Its bar follows the real work.</summary>
public partial class SplashWindow : Window
{
    private readonly TaskCompletionSource _drawn = new();
    private Task _last = Task.CompletedTask;

    public SplashWindow()
    {
        InitializeComponent();
        ContentRendered += (_, _) => _drawn.TrySetResult();
        Closed += (_, _) => { IsClosed = true; _drawn.TrySetResult(); };
    }

    public bool IsClosed { get; private set; }
    public Task Drawn => _drawn.Task;
    /// <summary>Done when every step so far has been on screen.</summary>
    public Task Settled => _last;

    public void Step(double value, string text) => _last = Show(_last, value, text);

    private async Task Show(Task before, double value, string text)
    {
        await before;
        if (value <= Bar.Value) return; // The bar never runs backwards.
        Bar.Value = value;
        if (text == Status.Text) return;
        Status.Text = text;
        // Loading can be over in a blink. This keeps each step readable instead of a flicker.
        if (Motion.Enabled) await Task.Delay(180);
    }
}
