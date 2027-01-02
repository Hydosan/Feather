using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace Feather.Controls;

/// <summary>One bar split into parts by size. It grows to its full length when it's first shown.</summary>
public sealed class ShareBar : FrameworkElement
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(ShareBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, e) => ((ShareBar)d).Follow(e)));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(ShareBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register("Shown", typeof(double), typeof(ShareBar), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable? ItemsSource { get => (IEnumerable?)GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public ShareBar() => IsVisibleChanged += (_, _) => { if (IsVisible) this.To(ShownProperty, 1, 620, 0); };

    private void Follow(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is INotifyCollectionChanged old) old.CollectionChanged -= Changed;
        if (e.NewValue is INotifyCollectionChanged now) now.CollectionChanged += Changed;
    }

    private void Changed(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, x = 0;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, Math.Max(0, w * (double)GetValue(ShownProperty)), h), h / 2, h / 2));
        // Small parts stay wide enough to see, and the large ones make room for them.
        const double least = 9;
        var parts = ItemsSource?.OfType<ShareRow>().ToList() ?? [];
        var small = parts.Count(p => p.Share * w < least);
        var rest = parts.Where(p => p.Share * w >= least).Sum(p => p.Share);
        foreach (var part in parts)
        {
            var width = part.Share * w < least ? least : part.Share / rest * (w - small * least);
            dc.PushOpacity(part.Tone);
            dc.DrawRectangle(Fill, null, new Rect(x, 0, Math.Max(1, width - 2), h));
            dc.Pop();
            x += width;
        }
        dc.Pop();
    }
}
