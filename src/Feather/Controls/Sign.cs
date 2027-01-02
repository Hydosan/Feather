using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Feather.Controls;

public enum Mood { Unsaid, Good, Caution, No }

/// <summary>A small disc that says how something stands: a tick, an exclamation mark, a question mark or a cross.</summary>
public sealed class Sign : FrameworkElement
{
    public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(nameof(Mood), typeof(Mood), typeof(Sign), new FrameworkPropertyMetadata(Mood.Unsaid, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty OnProperty = DependencyProperty.Register(nameof(On), typeof(Brush), typeof(Sign), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty GoodProperty = DependencyProperty.Register(nameof(Good), typeof(Brush), typeof(Sign), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CautionProperty = DependencyProperty.Register(nameof(Caution), typeof(Brush), typeof(Sign), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PlainProperty = DependencyProperty.Register(nameof(Plain), typeof(Brush), typeof(Sign), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    public Mood Mood { get => (Mood)GetValue(MoodProperty); set => SetValue(MoodProperty, value); }
    /// <summary>The colour of the mark on the disc.</summary>
    public Brush? On { get => (Brush?)GetValue(OnProperty); set => SetValue(OnProperty, value); }
    public Brush? Good { get => (Brush?)GetValue(GoodProperty); set => SetValue(GoodProperty, value); }
    public Brush? Caution { get => (Brush?)GetValue(CautionProperty); set => SetValue(CautionProperty, value); }
    public Brush? Plain { get => (Brush?)GetValue(PlainProperty); set => SetValue(PlainProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        double side = Math.Min(ActualWidth, ActualHeight), unit = side / 24;
        if (side < 1) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - side) / 2, (ActualHeight - side) / 2));
        dc.DrawEllipse(Mood switch { Mood.Good => Good, Mood.Caution or Mood.No => Caution, _ => Plain }, null, new Point(side / 2, side / 2), side / 2, side / 2);
        if (Mood is Mood.Good or Mood.No)
        {
            var pen = new Pen(On, 2.2 * unit) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            Point At(double x, double y) => new(x * unit, y * unit);
            var mark = Mood == Mood.Good
                ? new PathGeometry([new PathFigure(At(6.8, 12.4), [new LineSegment(At(10.5, 16), true), new LineSegment(At(17.2, 8.6), true)], false)])
                : new PathGeometry([new PathFigure(At(8.2, 8.2), [new LineSegment(At(15.8, 15.8), true)], false), new PathFigure(At(15.8, 8.2), [new LineSegment(At(8.2, 15.8), true)], false)]);
            dc.DrawGeometry(null, pen, mark);
        }
        else
        {
            var text = new FormattedText(Mood == Mood.Caution ? "!" : "?", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, 15 * unit, On, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point((side - text.Width) / 2, (side - text.Height) / 2));
        }
        dc.Pop();
    }
}
