using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Feather.Controls;

/// <summary>Animation timing. Everything becomes instant when Windows' animation effects are off.</summary>
public static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation;
    public static Duration For(int ms) => new(TimeSpan.FromMilliseconds(Enabled ? ms : 0));
    private static readonly CubicEase Out = new() { EasingMode = EasingMode.EaseOut };
    private static readonly CubicEase InOut = new() { EasingMode = EasingMode.EaseInOut };

    public static void To(this IAnimatable target, DependencyProperty property, double value, int ms, double? from = null, bool inOut = false) =>
        _ = target.ToAsync(property, value, ms, from, inOut);

    /// <summary>
    /// Moves something until it's ended. WPF lets go of a movement without an end only when it next cleans up memory,
    /// and draws the whole window sixty times a second until then. So whoever starts one has to end it.
    /// </summary>
    public static AnimationClock Endlessly(this IAnimatable target, DependencyProperty property, AnimationTimeline way)
    {
        way.RepeatBehavior = RepeatBehavior.Forever;
        var clock = way.CreateClock();
        target.ApplyAnimationClock(property, clock);
        return clock;
    }

    public static void End(this AnimationClock? clock) => clock?.Controller?.Remove();

    public static Task ToAsync(this IAnimatable target, DependencyProperty property, double value, int ms, double? from = null, bool inOut = false)
    {
        var done = new TaskCompletionSource();
        var animation = new DoubleAnimation(value, For(ms)) { From = from, EasingFunction = inOut ? InOut : Out };
        animation.Completed += (_, _) => done.TrySetResult();
        target.BeginAnimation(property, animation);
        return done.Task;
    }
}

/// <summary>Choices in a row or a column, with a mark that slides to the chosen one.</summary>
public sealed class SegmentBar : ListBox
{
    public static readonly DependencyProperty IsVerticalProperty = DependencyProperty.Register(nameof(IsVertical), typeof(bool), typeof(SegmentBar));
    private readonly TranslateTransform _at = new();
    private FrameworkElement? _mark;
    private bool _placed;

    public bool IsVertical { get => (bool)GetValue(IsVerticalProperty); set => SetValue(IsVerticalProperty, value); }

    public SegmentBar()
    {
        SizeChanged += (_, _) => Place(false);
        Loaded += (_, _) => Place(false);
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _mark = GetTemplateChild("PART_Mark") as FrameworkElement;
        if (_mark is not null) _mark.RenderTransform = _at;
    }

    protected override void OnSelectionChanged(SelectionChangedEventArgs e)
    {
        base.OnSelectionChanged(e);
        Place(true);
    }

    private void Place(bool animate)
    {
        if (_mark is null) return;
        if (SelectedIndex < 0)
        {
            // Nothing is chosen, so the mark goes away and comes back without sliding.
            _mark.To(OpacityProperty, 0, 0);
            _placed = false;
            return;
        }
        if (ItemContainerGenerator.ContainerFromIndex(SelectedIndex) is not ListBoxItem { ActualWidth: > 0 } item) return;
        if (VisualTreeHelper.GetParent(item) is not UIElement panel) return;
        var at = item.TranslatePoint(new Point(), panel);
        var ms = animate && _placed ? 240 : 0;
        var length = IsVertical ? item.ActualHeight : item.ActualWidth;
        _at.To(IsVertical ? TranslateTransform.YProperty : TranslateTransform.XProperty, IsVertical ? at.Y : at.X, ms);
        _mark.To(IsVertical ? HeightProperty : WidthProperty, length, ms, _placed ? null : length);
        _mark.To(OpacityProperty, 1, 0);
        _placed = true;
    }
}

/// <summary>A thin progress line. Sweeps when the length of the work is unknown.</summary>
public sealed class Meter : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(Meter),
        new FrameworkPropertyMetadata(0.0, (d, e) => ((Meter)d).Retarget((double)e.NewValue)));

    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(Meter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(Meter),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(nameof(Track), typeof(Brush), typeof(Meter),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>0 to 1, or below 0 when unknown.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush? Track { get => (Brush?)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    public Meter() => IsVisibleChanged += (_, _) => { if (Value < 0) Retarget(Value); };

    private AnimationClock? _sweep;

    private void Retarget(double value)
    {
        if (value < 0 && Motion.Enabled && IsVisible)
        {
            _sweep ??= this.Endlessly(ShownProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromSeconds(1.4))));
            return;
        }
        if (value < 0) BeginAnimation(ShownProperty, null);
        else this.To(ShownProperty, Math.Clamp(value, 0, 1), 300);
        _sweep.End();
        _sweep = null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, r = h / 2, shown = (double)GetValue(ShownProperty);
        dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, h), r, r);
        if (Value < 0)
        {
            var width = w * 0.3;
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), r, r));
            dc.DrawRoundedRectangle(Fill, null, new Rect(shown * (w + width) - width, 0, width, h), r, r);
            dc.Pop();
        }
        else if (shown > 0)
        {
            dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(h, w * shown), h), r, r);
        }
    }
}

public sealed class HideConverter : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>A length with a fixed part taken off, so sheets always fit in the window.</summary>
public sealed class LessConverter : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) => Math.Max(120, (double)value - double.Parse((string)parameter, CultureInfo.InvariantCulture));
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>One setting: a title, a line about it, and the control to change it.</summary>
public sealed class OptionRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(OptionRow));
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(OptionRow));
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
}

/// <summary>Visible when there is something to show: text, an object, or a list with items.</summary>
public sealed class AnyConverter : IValueConverter
{
    public object Convert(object? value, Type type, object? parameter, CultureInfo culture)
    {
        var any = value switch { null => false, string s => s.Length > 0, int n => n > 0, ICollection c => c.Count > 0, _ => true };
        return any == (parameter is not "none") ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
