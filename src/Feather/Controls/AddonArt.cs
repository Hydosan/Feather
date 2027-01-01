using System.Windows;
using System.Windows.Media;

namespace Feather.Controls;

/// <summary>A picture that fills its space, or the plain feather when there is none.</summary>
public sealed class AddonArt : FrameworkElement
{
    public static readonly DependencyProperty PictureProperty = Register<ImageSource?>(nameof(Picture), null);
    public static readonly DependencyProperty RadiusProperty = Register(nameof(Radius), 12.0);
    public static readonly DependencyProperty BlankProperty = Register<Brush?>(nameof(Blank), null);
    public static readonly DependencyProperty MarkProperty = Register<Brush?>(nameof(Mark), null);
    public static readonly DependencyProperty KeepsLogosProperty = Register(nameof(KeepsLogos), false);
    private static Geometry? _feather;

    public ImageSource? Picture { get => (ImageSource?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public Brush? Blank { get => (Brush?)GetValue(BlankProperty); set => SetValue(BlankProperty, value); }
    /// <summary>Shows a square picture whole, because in a wide space that's usually a logo.</summary>
    public bool KeepsLogos { get => (bool)GetValue(KeepsLogosProperty); set => SetValue(KeepsLogosProperty, value); }
    public Brush? Mark { get => (Brush?)GetValue(MarkProperty); set => SetValue(MarkProperty, value); }

    private static DependencyProperty Register<T>(string name, T value) =>
        DependencyProperty.Register(name, typeof(T), typeof(AddonArt), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        if (Picture is { } picture)
        {
            var fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            if (KeepsLogos && picture.Width < picture.Height * 1.2 && w > h * 1.5)
            {
                var side = h * 0.64;
                dc.DrawRoundedRectangle(Blank, null, new Rect(0, 0, w, h), Radius, Radius);
                dc.DrawRoundedRectangle(fill, null, new Rect((w - side) / 2, (h - side) / 2, side, side), side * 0.18, side * 0.18);
                return;
            }
            dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, w, h), Radius, Radius);
            return;
        }
        dc.DrawRoundedRectangle(Blank, null, new Rect(0, 0, w, h), Radius, Radius);
        _feather ??= (Geometry)Application.Current.FindResource("Feather");
        var bounds = _feather.Bounds;
        var scale = Math.Min(w, h) * 0.46 / Math.Max(bounds.Width, bounds.Height);
        dc.PushTransform(new TranslateTransform(w / 2 - (bounds.X + bounds.Width / 2) * scale, h / 2 - (bounds.Y + bounds.Height / 2) * scale));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(Mark, null, _feather);
        dc.Pop();
        dc.Pop();
    }
}
