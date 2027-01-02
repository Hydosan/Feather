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

    private static readonly Brush Dark = Solid(0x26, 0x29, 0x2F), Pale = Solid(0xE8, 0xEA, 0xED);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ImageSource, object> Tones = [];
    private static SolidColorBrush Solid(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }

    /// <summary>A white logo needs something dark behind it in the light look, and a black one something pale in the dark look.</summary>
    private Brush? Behind(ImageSource picture) => Tones.GetValue(picture, p => Tone(p)) is double tone ? tone > 0.72 && App.IsLight ? Dark : tone is >= 0 and < 0.10 && !App.IsLight ? Pale : Blank : Blank;

    /// <summary>How light a see-through picture is, from 0 to 1. Minus one for a picture that covers its whole square.</summary>
    private static object Tone(ImageSource picture)
    {
        const int n = 24;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) dc.DrawImage(picture, new Rect(0, 0, n, n));
        var small = new System.Windows.Media.Imaging.RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
        small.Render(drawing);
        var bytes = new byte[n * n * 4];
        small.CopyPixels(bytes, n * 4, 0);
        double light = 0, solid = 0;
        for (var i = 0; i < bytes.Length; i += 4)
        {
            solid += bytes[i + 3] / 255.0;
            light += (0.0722 * bytes[i] + 0.7152 * bytes[i + 1] + 0.2126 * bytes[i + 2]) / 255.0; // Already weighed by how solid it is.
        }
        return solid < 1 || solid > n * n * 0.9 ? -1.0 : light / solid;
    }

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
                dc.DrawRoundedRectangle(Behind(picture), null, new Rect(0, 0, w, h), Radius, Radius);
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
