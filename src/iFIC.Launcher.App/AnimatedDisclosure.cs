using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace iFIC.Launcher.App;

internal sealed class DisclosureBody : Decorator
{
    private static readonly StyledProperty<double> RevealProperty =
        AvaloniaProperty.Register<DisclosureBody, double>("Reveal");
    private readonly DoubleTransition transition = new() { Property = RevealProperty, Easing = new CubicEaseOut() };

    static DisclosureBody() => AffectsMeasure<DisclosureBody>(RevealProperty);

    internal DisclosureBody(Control child, bool expanded)
    {
        ClipToBounds = true;
        Child = child;
        SetExpanded(expanded, animate: false);
    }

    internal void SetExpanded(bool expanded, bool animate = true)
    {
        if (expanded) IsVisible = true;
        IsHitTestVisible = expanded;
        if (Child is { } child) child.IsEnabled = expanded;
        transition.Duration = TimeSpan.FromMilliseconds(expanded ? 220 : 175);
        Transitions = animate ? Transitions ?? new Transitions { transition } : null;
        SetValue(RevealProperty, expanded ? 1d : 0d);
        if (!animate && !expanded) IsVisible = false;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != RevealProperty) return;
        var amount = GetValue(RevealProperty);
        Opacity = Math.Min(1, amount * 1.35);
        if (amount <= 0 && !IsHitTestVisible) IsVisible = false;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Child is not { } child) return default;
        child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return new Size(child.DesiredSize.Width, child.DesiredSize.Height * GetValue(RevealProperty));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is { } child) child.Arrange(new Rect(0, 0, finalSize.Width, child.DesiredSize.Height));
        return finalSize;
    }
}

internal sealed partial class LauncherWindow
{
    private Control Disclosure(string title, Control content, bool expanded, Action<bool>? changed = null,
        Control? details = null)
    {
        var body = new DisclosureBody(content, expanded);
        var arrow = Icon("chevron-left", 12, Blue);
        var rotation = new RotateTransform(expanded ? -90 : 0)
        {
            Transitions = new Transitions { new DoubleTransition
            {
                Property = RotateTransform.AngleProperty, Duration = TimeSpan.FromMilliseconds(180),
                Easing = new CubicEaseOut()
            } }
        };
        arrow.RenderTransform = rotation;
        var highlight = new AcrylicSurface(palette, null)
        {
            IsHitTestVisible = false,
            Opacity = expanded ? .46 : 0,
            Transitions = new Transitions { new DoubleTransition
            {
                Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(135), Easing = new CubicEaseOut()
            } }
        };
        highlight.SetFrame(new(8), new(1));
        var label = new Border
        {
            Padding = new Thickness(10, 6),
            Child = Bar(Stack(3, Label(title, Pale, 15, FontWeight.SemiBold), details ?? new Border { IsVisible = false }), arrow)
        };
        var header = new ToggleButton
        {
            IsChecked = expanded,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = default,
            Cursor = new Cursor(StandardCursorType.Hand),
            Template = AcrylicSurface.ButtonTemplate,
            Content = new Grid { Children = { highlight, label } }
        };
        Avalonia.Automation.AutomationProperties.SetName(header, title);
        header.IsCheckedChanged += (_, _) =>
        {
            var open = header.IsChecked == true;
            body.SetExpanded(open);
            rotation.Angle = open ? -90 : 0;
            changed?.Invoke(open);
        };
        header.PropertyChanged += (_, args) =>
        {
            if (args.Property == ToggleButton.IsCheckedProperty || args.Property == ToggleButton.IsPressedProperty ||
                args.Property == IsPointerOverProperty || args.Property == IsFocusedProperty)
            {
                var highlighted = header.IsPointerOver || header.IsFocused;
                highlight.Opacity = header.IsPressed ? .82 : header.IsChecked == true
                    ? (highlighted ? .64 : .46) : (highlighted ? .30 : 0);
            }
        };
        // The spacing is clipped with the contents so a closed section has no empty row.
        return Stack(0, header, body);
    }

    private void StyleDownloadRow(Button row)
    {
        row.Template = AcrylicSurface.ButtonTemplate;
        row.Background = Brushes.Transparent;
        row.MinHeight = 34;
        row.CornerRadius = new(7);
        row.Padding = new Thickness(10, 3);
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        row.Cursor = new Cursor(StandardCursorType.Hand);
        row.PropertyChanged += (_, args) =>
        {
            if (args.Property == ToggleButton.IsPressedProperty || args.Property == IsPointerOverProperty ||
                args.Property == IsFocusedProperty)
                row.Background = row.IsPressed ? palette.Action
                    : row.IsPointerOver || row.IsFocused ? palette.Highlight : Brushes.Transparent;
        };
    }
}
