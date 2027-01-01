using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Feather.Controls;

/// <summary>Clips whatever it holds to rounded corners.</summary>
public sealed class Rounded : Decorator
{
    public double Radius { get; set; } = 14;

    protected override Size ArrangeOverride(Size size)
    {
        Clip = new RectangleGeometry(new Rect(size), Radius, Radius);
        return base.ArrangeOverride(size);
    }
}

/// <summary>How many equal tiles fit across, and how big each one is.</summary>
internal readonly record struct TileLayout(int Columns, double Width, double Height, double Gap)
{
    public static TileLayout For(double across, double least, double ratio, double below, double gap)
    {
        var columns = Math.Max(1, (int)((across + gap) / (least + gap)));
        var width = Math.Max(1, (across - gap * (columns - 1)) / columns);
        return new(columns, width, width * ratio + below, gap);
    }

    public double Row => Height + Gap;
    public int Rows(int count) => (count + Columns - 1) / Columns;
    public Rect At(int index, double offset) => new(index % Columns * (Width + Gap), index / Columns * Row - offset, Width, Height);
}

/// <summary>A handful of large tiles in even columns.</summary>
public sealed class Tiles : Panel
{
    public double Least { get; set; } = 360;
    public double Ratio { get; set; } = 0.5;
    public double Gap { get; set; } = 18;
    /// <summary>A fixed height added to each tile.</summary>
    public double Below { get; set; }

    private TileLayout Layout(double across)
    {
        if (double.IsInfinity(across)) across = Least;
        return TileLayout.For(across, Least, Ratio, Below, Gap);
    }

    protected override Size MeasureOverride(Size available)
    {
        var layout = Layout(available.Width);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(layout.Width, layout.Height));
        return new Size(double.IsInfinity(available.Width) ? layout.Width : available.Width, Math.Max(0, layout.Rows(InternalChildren.Count) * layout.Row - Gap));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var layout = Layout(size.Width);
        for (var i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(layout.At(i, 0));
        return size;
    }
}

/// <summary>
/// A scrolling picture grid that only builds the tiles in view, so a library with
/// thousands of mods opens as fast as a small one.
/// </summary>
public sealed class TileGrid : VirtualizingPanel, IScrollInfo
{
    public double Least { get; set; } = 215;
    public double Ratio { get; set; } = 0.5625;
    /// <summary>Room for text under each picture.</summary>
    public double Below { get; set; } = 50;
    public double Gap { get; set; } = 16;

    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register("Offset", typeof(double), typeof(TileGrid),
        new PropertyMetadata(0.0, (d, _) => { var grid = (TileGrid)d; grid.InvalidateMeasure(); grid.ScrollOwner?.InvalidateScrollInfo(); }));

    private TileLayout _layout;
    private Size _extent, _view;
    private double _target;

    private double Offset => (double)GetValue(OffsetProperty);

    protected override Size MeasureOverride(Size available)
    {
        var count = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        var across = double.IsInfinity(available.Width) ? Least * 3 : available.Width;
        // Two across still reads better than one huge picture when space is tight.
        var half = (across - Gap) / 2;
        var layout = TileLayout.For(across, half is >= 200 && half < Least ? half : Least, Ratio, Below, Gap);
        // Another tile size moves everything, so work out where the row being looked at ends up.
        var old = _layout;
        var reflowed = old.Columns > 0 && layout != old;
        var kept = _target;
        if (reflowed)
        {
            var rows = Math.Floor(_target / old.Row);
            kept = layout.Columns == old.Columns ? _target / old.Row * layout.Row : Math.Floor(rows * old.Columns / layout.Columns) * layout.Row;
        }
        // If the chosen tile was in view, it stays in view.
        var chosen = (ItemsControl.GetItemsOwner(this) as Selector)?.SelectedIndex ?? -1;
        var held = old.Columns > 0 && chosen >= 0 && chosen < count && old.At(chosen, _target) is var was && was.Top >= -1 && was.Bottom <= _view.Height + 1;
        _layout = layout;
        var extent = new Size(across, Math.Max(0, _layout.Rows(count) * _layout.Row));
        var view = new Size(across, double.IsInfinity(available.Height) ? extent.Height : available.Height);
        if (extent != _extent || view != _view)
        {
            (_extent, _view) = (extent, view);
            if (held)
            {
                var top = layout.At(chosen, 0).Top;
                kept = Math.Clamp(kept, Math.Min(top, Math.Max(0, top + layout.Height - view.Height)), top);
            }
            if (reflowed || held) ScrollTo(kept, 0);
            else if (Limit(_target) != _target) ScrollTo(_target, 0);
            ScrollOwner?.InvalidateScrollInfo();
        }

        var children = InternalChildren; // Touching this first is what creates the generator.
        var generator = ItemContainerGenerator;
        // One spare row each way, so arrow keys always have somewhere to go.
        var first = Math.Max(0, ((int)(Offset / _layout.Row) - 1) * _layout.Columns);
        var last = Math.Min(count - 1, ((int)((Offset + view.Height) / _layout.Row) + 2) * _layout.Columns - 1);

        for (var i = children.Count - 1; i >= 0; i--)
        {
            var at = new GeneratorPosition(i, 0);
            var index = generator.IndexFromGeneratorPosition(at);
            if (index >= first && index <= last || children[i].IsKeyboardFocusWithin) continue;
            generator.Remove(at, 1);
            RemoveInternalChildRange(i, 1);
        }
        if (first <= last)
        {
            var start = generator.GeneratorPositionFromIndex(first);
            var slot = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
            {
                for (var index = first; index <= last; index++, slot++)
                {
                    var child = (UIElement)generator.GenerateNext(out var made);
                    if (made)
                    {
                        if (slot >= children.Count) AddInternalChild(child);
                        else InsertInternalChild(slot, child);
                        generator.PrepareItemContainer(child);
                    }
                }
            }
        }
        foreach (UIElement child in children) child.Measure(new Size(_layout.Width, _layout.Height));
        return view;
    }

    protected override Size ArrangeOverride(Size size)
    {
        var generator = ItemContainerGenerator;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var index = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            InternalChildren[i].Arrange(_layout.At(index, Offset));
        }
        return size;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        if (args.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or NotifyCollectionChangedAction.Move && args.ItemUICount > 0)
            RemoveInternalChildRange((args.Action == NotifyCollectionChangedAction.Move ? args.OldPosition : args.Position).Index, args.ItemUICount);
        base.OnItemsChanged(sender, args);
    }

    private double Limit(double offset) => Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _view.Height));

    private void ScrollTo(double offset, int ms)
    {
        _target = Limit(offset);
        if (ms > 0 && Motion.Enabled)
        {
            this.To(OffsetProperty, _target, ms);
            return;
        }
        // Even an instant animation waits for the next frame, which is too late while laying out.
        SetValue(OffsetProperty, _target);
        BeginAnimation(OffsetProperty, null);
    }

    protected override void BringIndexIntoView(int index)
    {
        if (_layout.Columns == 0) return;
        var top = index / _layout.Columns * _layout.Row;
        if (top < _target) ScrollTo(top, 200);
        else if (top + _layout.Height > _target + _view.Height) ScrollTo(top + _layout.Height - _view.Height, 200);
        UpdateLayout();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (!InternalChildren[i].IsAncestorOf(visual) && InternalChildren[i] != visual) continue;
            BringIndexIntoView(ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)));
            break;
        }
        return rectangle;
    }

    public ScrollViewer? ScrollOwner { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; } = true;
    public double ExtentHeight => _extent.Height;
    public double ExtentWidth => _extent.Width;
    public double ViewportHeight => _view.Height;
    public double ViewportWidth => _view.Width;
    public double HorizontalOffset => 0;
    public double VerticalOffset => Offset;
    public void SetHorizontalOffset(double offset) { }
    public void SetVerticalOffset(double offset) => ScrollTo(offset, 0);
    public void LineUp() => ScrollTo(_target - 60, 120);
    public void LineDown() => ScrollTo(_target + 60, 120);
    public void PageUp() => ScrollTo(_target - _view.Height, 220);
    public void PageDown() => ScrollTo(_target + _view.Height, 220);
    public void MouseWheelUp() => ScrollTo(_target - 150, 180);
    public void MouseWheelDown() => ScrollTo(_target + 150, 180);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
}
