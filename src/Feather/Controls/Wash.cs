using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Feather.Controls;

/// <summary>The part of the window that text scaling applies to. Sheets measure themselves against it.</summary>
public sealed class Stage : System.Windows.Controls.Grid;

/// <summary>
/// Lets a picture's own colours fall over the top of the window, soft and out of focus. Brightness is held to a
/// narrow band, so text on top stays as easy to read as on the plain background.
/// </summary>
public sealed class Wash : FrameworkElement
{
    private const int Across = 40, Down = 22;
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(nameof(Picture), typeof(ImageSource), typeof(Wash), new PropertyMetadata(null, (d, _) => ((Wash)d).Refresh()));
    private readonly Image _old = new(), _new = new();

    /// <summary>The picture to take colours from. Without one the background stays plain.</summary>
    public ImageSource? Picture { get => (ImageSource?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }

    private sealed class Image : FrameworkElement
    {
        public Brush? Fill { get; set { field = value; InvalidateVisual(); } }
        protected override void OnRender(DrawingContext dc) { if (Fill is not null) dc.DrawRectangle(Fill, null, new Rect(RenderSize)); }
    }

    public Wash()
    {
        IsHitTestVisible = false;
        AddVisualChild(_old);
        AddVisualChild(_new);
        OpacityMask = new LinearGradientBrush([new(Colors.Black, 0), new(Color.FromArgb(170, 0, 0, 0), 0.45), new(Colors.Transparent, 1)], 90);
        OpacityMask.Freeze();
        App.LookChanged += Refresh;
    }

    protected override int VisualChildrenCount => 2;
    protected override Visual GetVisualChild(int index) => index == 0 ? _old : _new;
    protected override Size MeasureOverride(Size size) => new();
    protected override Size ArrangeOverride(Size size)
    {
        _old.Arrange(new Rect(size));
        _new.Arrange(new Rect(size));
        return size;
    }

    public void Refresh()
    {
        var fill = Picture is BitmapSource picture && !SystemParameters.HighContrast ? new ImageBrush(Soften(picture, !App.IsLight)) { Stretch = Stretch.Fill } : null;
        if (fill is not null)
        {
            RenderOptions.SetBitmapScalingMode(fill, BitmapScalingMode.Linear);
            fill.Freeze();
        }
        _old.Fill = _new.Fill;
        _new.Fill = fill;
        _old.To(OpacityProperty, 0, 500, 1);
        _new.To(OpacityProperty, 1, 500, 0);
    }

    /// <summary>The picture as a small blur of its colours, darkened for the dark look and lightened for the light one.</summary>
    internal static BitmapSource Soften(BitmapSource picture, bool dark)
    {
        var drawing = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(drawing, BitmapScalingMode.HighQuality);
        using (var dc = drawing.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Gray, null, new Rect(0, 0, Across, Down)); // Some pictures have see-through parts.
            dc.DrawImage(picture, new Rect(0, 0, Across, Down));
        }
        var small = new RenderTargetBitmap(Across, Down, 96, 96, PixelFormats.Pbgra32);
        small.Render(drawing);
        var bytes = new byte[Across * Down * 4];
        small.CopyPixels(bytes, Across * 4, 0);
        var light = new double[Across * Down, 3];
        for (var i = 0; i < Across * Down; i++)
            for (var c = 0; c < 3; c++) light[i, c] = ToLight(bytes[i * 4 + 2 - c]);
        for (var pass = 0; pass < 4; pass++) light = Blur(light);

        for (var i = 0; i < Across * Down; i++)
        {
            double r = light[i, 0], g = light[i, 1], b = light[i, 2], y = Math.Max(0.0005, Luminance(r, g, b));
            if (dark)
            {
                // Keeps the colour and sets how bright it is.
                var k = (0.010 + 0.022 * Math.Sqrt(Math.Min(1, y))) / y;
                (r, g, b) = (r * k, g * k, b * k);
            }
            else
            {
                var top = Math.Max(0.001, Math.Max(r, Math.Max(g, b)));
                // Black has no colour of its own, so it stays out of it.
                (r, g, b) = top <= 0.001 ? (1, 1, 1) : (r / top, g / top, b / top);
                // A tint of it on white, never darker than small grey text can stand.
                var tint = 0.42;
                while (tint > 0.02 && 1 - tint * (1 - Luminance(r, g, b)) < 0.80) tint -= 0.02;
                (r, g, b) = (1 - tint * (1 - r), 1 - tint * (1 - g), 1 - tint * (1 - b));
            }
            (bytes[i * 4 + 2], bytes[i * 4 + 1], bytes[i * 4], bytes[i * 4 + 3]) = (ToByte(r), ToByte(g), ToByte(b), 255);
        }
        var soft = BitmapSource.Create(Across, Down, 96, 96, PixelFormats.Bgra32, null, bytes, Across * 4);
        soft.Freeze();
        return soft;
    }

    private static double[,] Blur(double[,] from)
    {
        var to = new double[Across * Down, 3];
        for (var y = 0; y < Down; y++)
            for (var x = 0; x < Across; x++)
                for (var c = 0; c < 3; c++)
                {
                    double sum = 0;
                    for (var dy = -2; dy <= 2; dy++)
                        for (var dx = -2; dx <= 2; dx++) sum += from[Math.Clamp(y + dy, 0, Down - 1) * Across + Math.Clamp(x + dx, 0, Across - 1), c];
                    to[y * Across + x, c] = sum / 25;
                }
        return to;
    }

    private static double ToLight(byte value) => value / 255.0 is <= 0.04045 and var low ? low / 12.92 : Math.Pow((value / 255.0 + 0.055) / 1.055, 2.4);
    private static byte ToByte(double light) => (byte)Math.Round(255 * Math.Clamp(light <= 0.0031308 ? light * 12.92 : 1.055 * Math.Pow(light, 1 / 2.4) - 0.055, 0, 1));
    private static double Luminance(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    /// <summary>How well one colour reads on another, from 1 to 21.</summary>
    internal static double Contrast(Color a, Color b)
    {
        double L(Color c) => Luminance(ToLight(c.R), ToLight(c.G), ToLight(c.B));
        var (x, y) = (L(a), L(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
