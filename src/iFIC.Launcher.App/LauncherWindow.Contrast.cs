using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private event Action? BackdropChanged;
    private Color BackdropAt(Control control, Rect bounds)
    {
        var wallpaper = SampleBackdrop(bounds);
        var behind = section != Section.Home && bounds.Center.X >= SidebarWidth
            ? SurfaceBackdrop(wallpaper, wallpaper, ThemeLayer.Background) : wallpaper;
        return Composite(control);

        Color Composite(Visual visual)
        {
            if (visual == WallpaperHost || visual.GetVisualParent() is not { } parent) return behind;
            var color = Composite(parent);
            if (visual is AcrylicSurface surface) return SurfaceBackdrop(color, wallpaper, surface.Layer, surface.UsesFrameTint);
            if (parent is AcrylicSurface) return color; // Its coating was included with the material.
            if (parent is Grid grid && grid != WallpaperHost && grid.Children.Count > 1 &&
                grid.Children[0] is AcrylicSurface highlight && highlight != visual && highlight.Opacity > 0)
                color = Blend(color, SurfaceBackdrop(color, wallpaper, highlight.Layer, highlight.UsesFrameTint), highlight.Opacity);
            var brush = visual switch
            {
                Border border => border.Background,
                ContentPresenter presenter => presenter.Background,
                Panel panel => panel.Background,
                _ => null
            };
            return brush is ISolidColorBrush solid
                ? Blend(color, solid.Color, solid.Opacity * solid.Color.A / 255d) : color;
        }
    }

    private Color SurfaceBackdrop(Color behind, Color wallpaper, ThemeLayer layer, bool usesFrameTint = false)
    {
        var style = palette.For(layer);
        var amount = style.Material switch
        {
            SurfaceMaterial.Transparent => 0,
            SurfaceMaterial.Blur => .93,
            _ => layer == ThemeLayer.Page ? .19 : .52
        };
        var color = Blend(behind, wallpaper, amount);
        var gray = (byte)(.2126 * wallpaper.R + .7152 * wallpaper.G + .0722 * wallpaper.B);
        color = Blend(color, Color.FromRgb(gray, gray, gray), style.SaturationOpacity / 100d);
        if (usesFrameTint) return Blend(color, palette.FrameFill.Color, palette.FrameFill.Color.A / 255d);
        var tint = style.Material == SurfaceMaterial.Acrylic ? Blend(style.Color, Colors.Black, .06) : style.Color;
        return Blend(color, tint, style.Opacity / 100d);
    }

    private void RefreshProgressColors()
    {
        if (!progress.IsEffectivelyVisible || progress.Bounds.Width <= 0 ||
            progress.TranslatePoint(default, WallpaperHost) is not { } origin) return;
        var backdrop = BackdropAt(progress, new Rect(origin, progress.Bounds.Size));
        var tone = palette.Secondary.Color.ToHsl();
        var dark = new HslColor(1, tone.H, tone.S, .18).ToRgb();
        var light = new HslColor(1, tone.H, tone.S, .85).ToRgb();
        var luminance = Luminance(backdrop);
        var fill = Contrast(luminance, Luminance(dark)) > Contrast(luminance, Luminance(light)) ? dark : light;
        var opacity = palette.Secondary.Opacity / 100d;
        // Preserve a visible moving indicator even with a fully transparent secondary panel.
        progress.Foreground = LauncherPalette.Brush(fill, (byte)Math.Round(200 + 55 * opacity));
        progress.Background = LauncherPalette.Brush(fill, (byte)Math.Round(38 + 36 * opacity));
    }

    private static Color Blend(Color under, Color over, double amount) => Color.FromRgb(
        (byte)Math.Round(under.R + (over.R - under.R) * amount),
        (byte)Math.Round(under.G + (over.G - under.G) * amount),
        (byte)Math.Round(under.B + (over.B - under.B) * amount));

    internal static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }

    private static double Contrast(double a, double b) => (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
}
