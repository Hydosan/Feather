using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Feather.Controls;

/// <summary>A large picture. A new one fades in over the last, then drifts to rest over a few seconds.</summary>
public sealed class Scene : Grid
{
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(nameof(Picture), typeof(ImageSource), typeof(Scene), new PropertyMetadata(null, (d, _) => ((Scene)d).Change()));

    public ImageSource? Picture { get => (ImageSource?)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }
    /// <summary>How many pictures are on top of each other right now, for the window check.</summary>
    internal int Layers => Children.Count;

    public Scene()
    {
        ClipToBounds = true;
        Change();
    }

    private void Change()
    {
        var scale = new ScaleTransform(1, 1);
        var next = new AddonArt { Radius = 0, Picture = Picture, RenderTransformOrigin = new Point(0.5, 0.4), RenderTransform = scale };
        var old = Children.Cast<UIElement>().ToList();
        Children.Add(next);
        if (!IsVisible || !Motion.Enabled || old.Count == 0)
        {
            foreach (var layer in old) Children.Remove(layer);
            return;
        }
        var fade = new DoubleAnimation(0, 1, Motion.For(750)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        fade.Completed += (_, _) => { foreach (var layer in old) Children.Remove(layer); };
        next.BeginAnimation(OpacityProperty, fade);
        if (Picture is null) return;
        // It comes to rest by itself, so nothing keeps moving while you read.
        var drift = new DoubleAnimation(1.08, 1, TimeSpan.FromSeconds(9)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(drift, 40);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
    }
}

/// <summary>Words that start with a number. When only the number changes, it counts to the new one.</summary>
public sealed class Rolling : TextBlock
{
    public static readonly DependencyProperty WordsProperty = DependencyProperty.Register(nameof(Words), typeof(string), typeof(Rolling), new PropertyMetadata("", (d, e) => ((Rolling)d).Change((string?)e.OldValue ?? "", (string?)e.NewValue ?? "")));
    private static readonly DependencyProperty AtProperty = DependencyProperty.Register("At", typeof(double), typeof(Rolling), new PropertyMetadata(0.0, (d, _) => ((Rolling)d).Show()));
    private string _after = "";
    private bool _rolls;

    public string Words { get => (string)GetValue(WordsProperty); set => SetValue(WordsProperty, value); }

    private static (int? Number, string After) Split(string text)
    {
        var digits = text.TakeWhile(char.IsAsciiDigit).Count();
        return digits is > 0 and < 7 ? (int.Parse(text[..digits], System.Globalization.CultureInfo.InvariantCulture), text[digits..]) : (null, text);
    }

    private async void Change(string before, string now)
    {
        var (from, to) = (Split(before), Split(now));
        _rolls = false;
        if (from.Number is not { } a || to.Number is not { } b || a == b || !IsVisible || !Motion.Enabled)
        {
            Text = now;
            return;
        }
        (_after, _rolls) = (to.After, true);
        await this.ToAsync(AtProperty, b, 520, a);
        if (Words != now) return;
        _rolls = false;
        Text = now;
    }

    private void Show()
    {
        if (_rolls) Text = Math.Round((double)GetValue(AtProperty)) + _after;
    }
}
