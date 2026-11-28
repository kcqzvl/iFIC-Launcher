using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace iFIC.Launcher.App;

internal sealed class SmoothScrollViewer : ScrollViewer
{
    private readonly Action<TimeSpan> advanceFrame;
    private readonly bool horizontal;
    private readonly double step;
    private readonly bool snapToStep;
    private double target;
    private double direction;
    private double wheelFraction;
    private double velocity;
    private long? previousFrame;
    private bool scrolling;
    private bool framePending;
    private bool settingOffset;

    internal SmoothScrollViewer(bool horizontal = false, double step = 54, bool snapToStep = false)
    {
        this.horizontal = horizontal;
        this.step = step;
        this.snapToStep = snapToStep;
        advanceFrame = Advance;
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
    }

    internal void StopWheel()
    {
        scrolling = false;
        previousFrame = null;
        wheelFraction = 0;
        velocity = 0;
    }

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private double Position => horizontal ? Offset.X : Offset.Y;
    private double Limit => horizontal ? Math.Max(0, Extent.Width - Viewport.Width)
        : Math.Max(0, Extent.Height - Viewport.Height);

    private void OnWheel(object? sender, PointerWheelEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None || args.Delta == default) return;
        // Inner lists and editable controls get first choice of their own wheel gestures.
        for (var source = args.Source as Visual; source is not null && source != this; source = source.GetVisualParent())
            if (source is ScrollViewer or Slider or ComboBox || source is NumericUpDown { AllowSpin: true }) return;

        var delta = horizontal && args.Delta.X != 0 ? args.Delta.X : args.Delta.Y;
        if (delta == 0 || Limit <= 0) return;
        var sign = Math.Sign(delta);
        if (!scrolling || sign != direction)
        {
            target = Position;
            velocity = 0;
        }
        if (snapToStep)
        {
            if (sign != direction) wheelFraction = 0;
            direction = sign;
            wheelFraction += delta;
            delta = Math.Truncate(wheelFraction + sign * .001);
            wheelFraction -= delta;
            args.Handled = true;
            if (delta == 0) return;
            target = sign > 0 ? Math.Ceiling(target / step) * step : Math.Floor(target / step) * step;
        }
        var next = Math.Clamp(target - delta * step, 0, Limit);
        if (Math.Abs(next - Position) < .01 && !scrolling) return;
        if (TopLevel.GetTopLevel(this) is not { } root) return;
        args.Handled = true;
        target = next;
        direction = sign;
        scrolling = true;
        RequestFrame(root);
    }

    private void RequestFrame(TopLevel root)
    {
        previousFrame ??= Stopwatch.GetTimestamp();
        if (framePending) return;
        framePending = true;
        root.RequestAnimationFrame(advanceFrame);
    }

    private void Advance(TimeSpan _)
    {
        framePending = false;
        if (!scrolling || TopLevel.GetTopLevel(this) is not { } root) return;
        var now = Stopwatch.GetTimestamp();
        var elapsed = previousFrame is { } last ? Math.Min(Stopwatch.GetElapsedTime(last, now).TotalSeconds, .064) : 0;
        previousFrame = now;
        target = Math.Clamp(target, 0, Limit);
        var distance = Position - target;
        // Critical damping preserves speed across wheel ticks and brakes without overshooting.
        var response = snapToStep ? 34 : 29;
        var rate = velocity + response * distance;
        var decay = Math.Exp(-response * elapsed);
        var remaining = (distance + rate * elapsed) * decay;
        velocity = (velocity - response * rate * elapsed) * decay;
        var finished = Math.Abs(remaining) < .25 || distance * remaining <= 0;
        var next = finished ? target : target + remaining;
        settingOffset = true;
        Offset = horizontal ? new Vector(next, Offset.Y) : new Vector(Offset.X, next);
        settingOffset = false;
        if (finished)
        {
            scrolling = false;
            previousFrame = null;
            velocity = 0;
        }
        else RequestFrame(root);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == OffsetProperty && !settingOffset) StopWheel();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        StopWheel();
        base.OnDetachedFromVisualTree(args);
    }
}
