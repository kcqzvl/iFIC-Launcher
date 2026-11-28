using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace iFIC.Launcher.App;

internal sealed class ThemeColorEditor
{
    private readonly Color initial;
    private readonly int initialOpacity;
    private readonly Func<string, string, string> translate;
    private readonly bool allowOpacity;

    internal ThemeColorEditor(Color color, int opacity, Func<string, string, string> translate, bool allowOpacity = true)
    {
        initial = color;
        initialOpacity = opacity;
        this.translate = translate;
        this.allowOpacity = allowOpacity;
    }

    internal Task<(Color Color, int Opacity)?> Open(Window owner)
    {
        var title = translate("颜色选择器", "Color picker");
        var saveHint = translate("回车保存，Esc 取消。", "Enter to save, Esc to cancel.");
        var dialog = new Window
        {
            Title = title, Width = 650, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var hsv = initial.ToHsv();
        var draftOpacity = initialOpacity;
        var syncing = false;
        var square = new Spectrum(hueBar: false) { Height = 264 };
        var hueBar = new Spectrum(hueBar: true) { Width = 22, Height = 264 };
        Avalonia.Automation.AutomationProperties.SetName(square, translate("饱和度与亮度", "Saturation and brightness"));
        Avalonia.Automation.AutomationProperties.SetName(hueBar, translate("色相", "Hue"));
        var preview = Swatch();
        var saved = Swatch();
        UpdateSwatch(saved, initial, initialOpacity);
        var fields = new StackPanel { Spacing = 6 };
        var rgb = new[]
        {
            Channel(translate("红色 (R)", "Red (R)"), 255),
            Channel(translate("绿色 (G)", "Green (G)"), 255),
            Channel(translate("蓝色 (B)", "Blue (B)"), 255)
        };
        var hsvFields = new[]
        {
            Channel(translate("色相 (H)", "Hue (H)"), 360, "°"),
            Channel(translate("饱和度 (S)", "Saturation (S)"), 100, "%"),
            Channel(translate("亮度 (V)", "Brightness (V)"), 100, "%")
        };
        fields.Children.Insert(3, Rule());
        fields.Children.Add(Rule());
        var opacity = allowOpacity ? Channel(translate("不透明度", "Opacity"), 100, "%") : null;
        var hex = new TextBox { Width = 110, MaxLength = allowOpacity ? 9 : 7, FontFamily = FontFamily.Default };
        Avalonia.Automation.AutomationProperties.SetName(hex, "HEX");
        if (allowOpacity) fields.Children.Add(Rule());
        fields.Children.Add(new DockPanel { Children = { DockLeft(new TextBlock
            { Text = "HEX", VerticalAlignment = VerticalAlignment.Center, Margin = new(0,0,10,0) }), hex } });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        fields.Children.Add(error);

        var colorGrid = new Grid { ColumnDefinitions = new("*,22"), ColumnSpacing = 8 };
        colorGrid.Children.Add(square);
        Grid.SetColumn(hueBar, 1);
        colorGrid.Children.Add(hueBar);
        var swatches = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10 };
        swatches.Children.Add(new StackPanel { Spacing = 5, Children =
            { new TextBlock { Text = translate("当前颜色", "Current color") }, saved } });
        var next = new StackPanel { Spacing = 5, Children = { new TextBlock { Text = translate("新颜色", "New color") }, preview } };
        Grid.SetColumn(next, 1);
        swatches.Children.Add(next);
        var left = new StackPanel { Spacing = 10, Children = { colorGrid, swatches } };
        var columns = new Grid { ColumnDefinitions = new("*,218"), ColumnSpacing = 20 };
        columns.Children.Add(left);
        Grid.SetColumn(fields, 1);
        columns.Children.Add(fields);
        var confirm = new Button { Content = translate("确认", "Confirm"), IsDefault = true, Classes = { "accent" } };
        confirm.Click += (_, _) =>
        {
            if (!CommitHex()) return;
            dialog.Close(((Color Color, int Opacity)?)(hsv.ToRgb(), draftOpacity));
        };
        var close = new Button { Content = translate("关闭", "Close"), IsCancel = true };
        close.Click += (_, _) => dialog.Close();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right, Children = { confirm, close } };
        dialog.Content = new Border { Padding = new(20, 14), Child =
            new StackPanel { Spacing = 12, Children =
                { new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeight.SemiBold }, columns, actions } } };

        foreach (var channel in rgb) channel.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            var color = Color.FromRgb((byte)Read(rgb[0]), (byte)Read(rgb[1]), (byte)Read(rgb[2]));
            var value = color.ToHsv();
            hsv = new HsvColor(1, value.S == 0 ? hsv.H : value.H, value.S, value.V);
            Refresh(rgb);
        };
        foreach (var channel in hsvFields) channel.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            hsv = new HsvColor(1, Read(hsvFields[0]) % 360, Read(hsvFields[1]) / 100d, Read(hsvFields[2]) / 100d);
            Refresh(hsvFields);
        };
        if (opacity is not null) opacity.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            draftOpacity = Read(opacity);
            Refresh();
        };
        InlineEdit.Bind(hex, saveHint, CommitHex, () =>
        {
            hex.Text = FormattedHex();
            error.IsVisible = false;
        });
        square.Picked += point =>
        {
            hsv = new HsvColor(1, hsv.H, point.X, 1-point.Y);
            Refresh();
        };
        hueBar.Picked += point =>
        {
            hsv = new HsvColor(1, Math.Min(359.999, (1-point.Y)*360), hsv.S, hsv.V);
            Refresh();
        };
        Refresh();
        return dialog.ShowDialog<(Color Color, int Opacity)?>(owner);

        NumericUpDown Channel(string label, int maximum, string? unit = null)
        {
            var input = new InlineNumber(saveHint) { Minimum = 0, Maximum = maximum, Increment = 1,
                ClipValueToMinMax = true, FormatString = "0", Width = 68, MinHeight = 30,
                ShowButtonSpinner = false, AllowSpin = false, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Right, Padding = new(6, 4) };
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Avalonia.Automation.AutomationProperties.SetName(input, label);
            var row = new Grid { ColumnDefinitions = new("*,68,17"), ColumnSpacing = 5 };
            Grid.SetColumn(input, 1);
            var suffix = new TextBlock { Text = unit, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(suffix, 2);
            row.Children.Add(name);
            row.Children.Add(input);
            row.Children.Add(suffix);
            fields.Children.Add(row);
            return input;
        }

        bool CommitHex()
        {
            if (hex.Text == FormattedHex()) return true;
            var text = hex.Text?.Trim().TrimStart('#');
            if (text is not { Length: 6 or 8 } || (!allowOpacity && text.Length != 6) ||
                !text.All(Uri.IsHexDigit) || !Color.TryParse("#"+text, out var color))
            {
                error.Text = allowOpacity
                    ? translate("请输入 6 位 RGB 或 8 位 ARGB。", "Enter a 6-digit RGB or 8-digit ARGB value.")
                    : translate("请输入 6 位 RGB。", "Enter a 6-digit RGB value.");
                error.IsVisible = true;
                return false;
            }
            if (text.Length == 8) draftOpacity = (int)Math.Round(color.A * 100d / 255d);
            hsv = Color.FromRgb(color.R, color.G, color.B).ToHsv();
            Refresh();
            return true;
        }

        void Refresh(NumericUpDown[]? editing = null)
        {
            syncing = true;
            var color = hsv.ToRgb();
            if (editing != rgb)
            {
                rgb[0].Value = color.R;
                rgb[1].Value = color.G;
                rgb[2].Value = color.B;
            }
            if (editing != hsvFields)
            {
                hsvFields[0].Value = (decimal)Math.Round(hsv.H);
                hsvFields[1].Value = (decimal)Math.Round(hsv.S*100);
                hsvFields[2].Value = (decimal)Math.Round(hsv.V*100);
            }
            if (opacity is not null) opacity.Value = draftOpacity;
            hex.Text = FormattedHex();
            error.IsVisible = false;
            square.Update(hsv);
            hueBar.Update(hsv);
            UpdateSwatch(preview, color, draftOpacity);
            syncing = false;
        }

        string FormattedHex()
        {
            var color = hsv.ToRgb();
            var alpha = (int)Math.Round(draftOpacity * 255d / 100);
            return allowOpacity ? $"#{alpha:X2}{color.R:X2}{color.G:X2}{color.B:X2}" : $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }
    }

    private static int Read(NumericUpDown input) => (int)Math.Round(input.Value ?? 0);
    private static Control DockLeft(Control control) { DockPanel.SetDock(control, Dock.Left); return control; }
    private static Border Rule() => new() { Height = 1, Margin = new(0,3), Background = Brush.Parse("#434C69") };
    private static Border Swatch() => new()
    {
        Height = 33, CornerRadius = new(4), Background = Brush.Parse("#536079"),
        Child = new Border { CornerRadius = new(4) }
    };
    private static void UpdateSwatch(Border swatch, Color color, int opacity) =>
        ((Border)swatch.Child!).Background = LauncherPalette.Brush(color, (byte)Math.Round(opacity*255d/100));

    private sealed class Spectrum(bool hueBar) : Control
    {
        private HsvColor color;
        private IPointer? drag;
        private static readonly LinearGradientBrush Saturation = Gradient(new(1,0,RelativeUnit.Relative),
            [new(Colors.White,0),new(Color.FromArgb(0,255,255,255),1)]);
        private static readonly LinearGradientBrush Value = Gradient(new(0,1,RelativeUnit.Relative),
            [new(Color.FromArgb(0,0,0,0),0),new(Colors.Black,1)]);
        private static readonly LinearGradientBrush Hue = Gradient(new(0,1,RelativeUnit.Relative),
        [
            new(Colors.Red,0), new(Colors.Magenta,1d/6), new(Colors.Blue,2d/6),
            new(Colors.Cyan,3d/6), new(Colors.Lime,4d/6), new(Colors.Yellow,5d/6), new(Colors.Red,1)
        ]);

        internal event Action<Point>? Picked;

        internal void Update(HsvColor value)
        {
            color = value;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            var rect = new Rect(Bounds.Size);
            if (hueBar)
            {
                context.FillRectangle(Hue,rect);
                var y = Math.Clamp((1-color.H/360)*rect.Height, 1, Math.Max(1, rect.Height-1));
                context.DrawLine(new Pen(Brushes.White,2), new Point(1,y), new Point(rect.Width-1,y));
                return;
            }
            context.FillRectangle(new SolidColorBrush(new HsvColor(1,color.H,1,1).ToRgb()),rect);
            context.FillRectangle(Saturation,rect);
            context.FillRectangle(Value,rect);
            var center = new Point(Math.Clamp(color.S*rect.Width,4,Math.Max(4,rect.Width-4)),
                Math.Clamp((1-color.V)*rect.Height,4,Math.Max(4,rect.Height-4)));
            context.DrawEllipse(null,new Pen(Brushes.Black,3),center,4,4);
            context.DrawEllipse(null,new Pen(Brushes.White,1.4),center,4,4);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            drag = e.Pointer;
            drag.Capture(this);
            Pick(e.GetPosition(this));
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            if (e.Pointer == drag) Pick(e.GetPosition(this));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (e.Pointer == drag) e.Pointer.Capture(null);
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => drag = null;

        private void Pick(Point point) => Picked?.Invoke(new Point(Math.Clamp(point.X/Bounds.Width,0,1),
            Math.Clamp(point.Y/Bounds.Height,0,1)));

        private static LinearGradientBrush Gradient(RelativePoint end, GradientStops stops) => new()
        {
            StartPoint = new RelativePoint(0,0,RelativeUnit.Relative), EndPoint = end, GradientStops = stops
        };
    }
}
