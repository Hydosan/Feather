using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Feather.Controls;

/// <summary>A button that is its own progress bar: it fills up while it works, and shows a tick when it's done.</summary>
public sealed class FillButton : Button
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(FillButton), new PropertyMetadata(-1.0, (d, _) => ((FillButton)d).Refill()));
    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(nameof(IsBusy), typeof(bool), typeof(FillButton), new PropertyMetadata(false, (d, _) => ((FillButton)d).Turn()));
    public static readonly DependencyProperty BusyLabelProperty = DependencyProperty.Register(nameof(BusyLabel), typeof(string), typeof(FillButton));
    public static readonly DependencyProperty IsDoneProperty = DependencyProperty.Register(nameof(IsDone), typeof(bool), typeof(FillButton), new PropertyMetadata(false));
    private static readonly DependencyProperty FromProperty = DependencyProperty.Register("From", typeof(double), typeof(FillButton), new PropertyMetadata(0.0, (d, _) => ((FillButton)d).Cut()));
    private static readonly DependencyProperty ToProperty = DependencyProperty.Register("To", typeof(double), typeof(FillButton), new PropertyMetadata(1.0, (d, _) => ((FillButton)d).Cut()));
    private FrameworkElement? _fill;
    private bool _sweeps;
    private AnimationClock[] _ways = [];

    public FillButton() => IsVisibleChanged += (_, _) =>
    {
        if (!IsBusy) return;
        // A sweep has no end, and one that nobody sees would keep the whole window drawing.
        _sweeps = false;
        if (!IsVisible) foreach (var way in new[] { FromProperty, ToProperty }) BeginAnimation(way, null);
        else Refill();
        if (!IsVisible) Rest();
    };

    private void Rest()
    {
        foreach (var way in _ways) way.End();
        _ways = [];
    }

    /// <summary>0 to 1, or below 0 when nobody knows how long it takes.</summary>
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public bool IsBusy { get => (bool)GetValue(IsBusyProperty); set => SetValue(IsBusyProperty, value); }
    /// <summary>What it says while it works.</summary>
    public string? BusyLabel { get => (string?)GetValue(BusyLabelProperty); set => SetValue(BusyLabelProperty, value); }
    public bool IsDone { get => (bool)GetValue(IsDoneProperty); set => SetValue(IsDoneProperty, value); }
    /// <summary>How much of it is filled, for the checks.</summary>
    internal double Filled => (double)GetValue(ToProperty) - (double)GetValue(FromProperty);

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _fill = GetTemplateChild("PART_Fill") as FrameworkElement;
        if (_fill is not null) _fill.SizeChanged += (_, _) => Cut();
        Turn();
    }

    private void Turn()
    {
        _sweeps = false;
        if (IsBusy)
        {
            // Empties first, so it's clear that something began.
            this.To(FromProperty, 0, 0);
            this.To(ToProperty, 0, 160, 1);
            Rest();
            Refill();
            return;
        }
        this.To(FromProperty, 0, 160);
        this.To(ToProperty, 1, 260);
        Rest();
    }

    private void Refill()
    {
        if (!IsBusy || !IsVisible) return;
        if (Progress >= 0)
        {
            if (_sweeps) this.To(FromProperty, 0, 120);
            _sweeps = false;
            this.To(ToProperty, Math.Clamp(Progress, 0, 1), 260);
            Rest();
            return;
        }
        if (_sweeps) return;
        _sweeps = true;
        if (!Motion.Enabled)
        {
            this.To(ToProperty, 0.5, 0);
            return;
        }
        DoubleAnimationUsingKeyFrames Way(double from, double to) => new()
        {
            Duration = TimeSpan.FromSeconds(1.5),
            KeyFrames = { new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)), new EasingDoubleKeyFrame(0, KeyTime.FromPercent(from)), new EasingDoubleKeyFrame(1, KeyTime.FromPercent(to), new SineEase { EasingMode = EasingMode.EaseInOut }), new LinearDoubleKeyFrame(1, KeyTime.FromPercent(1)) },
        };
        Rest();
        _ways = [this.Endlessly(FromProperty, Way(0.3, 1)), this.Endlessly(ToProperty, Way(0, 0.7))];
    }

    private void Cut()
    {
        if (_fill is null) return;
        double from = (double)GetValue(FromProperty), to = (double)GetValue(ToProperty), w = _fill.ActualWidth;
        _fill.Clip = from <= 0 && to >= 1 ? null : new RectangleGeometry(new Rect(from * w, 0, Math.Max(0, to - from) * w, _fill.ActualHeight));
    }
}
