using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace iFIC.Launcher.App;

internal sealed class SlidingPanel : Border
{
    private static readonly StyledProperty<double> RevealProperty =
        AvaloniaProperty.Register<SlidingPanel, double>(nameof(Reveal));

    private readonly bool revealToLeft;
    private readonly bool interactive;
    private readonly DoubleTransition transition;
    private readonly RectangleGeometry revealClip = new();
    private readonly TimeSpan openingDuration;
    private readonly TimeSpan closingDuration;

    internal SlidingPanel(bool revealToLeft, bool interactive = false, int duration = 185, int closeDuration = 145)
    {
        this.revealToLeft = revealToLeft;
        this.interactive = interactive;
        IsVisible = false;
        IsHitTestVisible = false;
        openingDuration = TimeSpan.FromMilliseconds(duration);
        closingDuration = TimeSpan.FromMilliseconds(closeDuration);
        transition = new DoubleTransition
        {
            Property = RevealProperty,
            Duration = openingDuration,
            Easing = new CubicEaseOut()
        };
        Transitions = new Transitions { transition };
    }

    internal bool IsOpen { get; private set; }
    internal TimeSpan ClosingDuration => closingDuration;

    internal static void FadeIn(Control target, int milliseconds, double from = .68)
    {
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(milliseconds),
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, from) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d) } }
            }
        };
        _ = animation.RunAsync(target);
    }

    private double Reveal
    {
        get => GetValue(RevealProperty);
        set => SetValue(RevealProperty, value);
    }

    internal void Show(bool open, bool animate = true)
    {
        if (IsOpen == open && animate) return;
        IsOpen = open;
        if (open) IsVisible = true;
        IsHitTestVisible = open && interactive;
        transition.Duration = open ? openingDuration : closingDuration;
        var transitions = Transitions;
        if (!animate) Transitions = null;
        Reveal = open ? 1 : 0;
        if (!animate) Transitions = transitions;
        UpdateClip();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RevealProperty || change.Property == BoundsProperty) UpdateClip();
    }

    private void UpdateClip()
    {
        var progress = Math.Clamp(Reveal, 0, 1);
        var width = Bounds.Width * progress;
        if (progress == 1) Clip = null;
        else
        {
            revealClip.Rect = new Rect(revealToLeft ? Bounds.Width - width : 0, 0, width, Bounds.Height);
            Clip = revealClip;
        }
        Opacity = progress * (2 - progress);
        if (!IsOpen && progress == 0) IsVisible = false;
    }
}
