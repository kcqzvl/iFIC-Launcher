using Avalonia.Media;
using Avalonia.Media.Imaging;
using iFIC.Launcher.Core;
using SkiaSharp;

namespace iFIC.Launcher.App;

internal enum ThemeLayer { Page, Secondary, Content, Background }
internal readonly record struct LayerStyle(Color Color, int Opacity, SurfaceMaterial Material, int SaturationOpacity,
    int BlurStrength);

internal sealed class LauncherPalette
{
    internal static Color Starry { get; } = Color.Parse("#788BEB");

    internal Color Base => Primary.Color;
    internal Color Accent => AccentBrush.Color;
    internal SolidColorBrush AccentBrush { get; } = new();
    internal SolidColorBrush MutedBrush { get; } = new();
    internal SolidColorBrush Frame { get; } = new();
    internal SolidColorBrush Action { get; } = new();
    internal SolidColorBrush Divider { get; } = new();
    internal SolidColorBrush Highlight { get; } = new();
    internal SolidColorBrush MenuBackground { get; } = new();
    internal LayerStyle Primary { get; private set; }
    internal LayerStyle Secondary { get; private set; }
    internal LayerStyle Background { get; private set; }
    internal LayerStyle Content { get; private set; }

    internal LauncherPalette(Color seed, LauncherSettings settings, bool builtInPalette) =>
        Update(seed, settings, builtInPalette);

    internal void Update(Color seed, LauncherSettings settings, bool builtInPalette)
    {
        var tone = seed.ToHsl();
        var saturation = Math.Min(tone.S, .76);
        var defaultPage = builtInPalette ? Color.Parse("#12163B") : At(.15,.72);
        var defaultSecondary = builtInPalette ? Color.Parse("#535F9B") : At(.42,.58);
        var defaultBackground = builtInPalette ? Color.Parse("#101633") : At(.11,.66);
        Primary = Resolve(settings.PageTheme, defaultPage, 22, false);
        Secondary = Resolve(settings.SecondaryTheme, defaultSecondary, 57, false);
        Background = Resolve(settings.BackgroundTheme, defaultBackground, 49, true);
        Content = Resolve(settings.ContentTheme, Darken(defaultPage, .72), 77, true);
        var accents = Secondary.Color.ToHsl();
        AccentBrush.Color = new HslColor(1, accents.H, Math.Min(accents.S * 1.35, .80), .83).ToRgb();
        MutedBrush.Color = new HslColor(1, accents.H, Math.Min(accents.S, .40), .81).ToRgb();
        Frame.Color = WithAlpha(Accent, 85);
        Action.Color = WithAlpha(Darken(Secondary.Color, .75), 230);
        Divider.Color = WithAlpha(Accent, 82);
        Highlight.Color = WithAlpha(Accent, 59);
        MenuBackground.Color = new HslColor(1, accents.H, Math.Min(accents.S, .68), .15).ToRgb();

        Color At(double lightness, double chroma) =>
            new HslColor(1, tone.H, saturation * chroma, lightness).ToRgb();

        LayerStyle Resolve(ThemeLayerSettings? layer, Color fallback, int opacity, bool background)
        {
            var color = settings.Theme == ThemeMode.Custom && TryCustom(layer?.Color, out var custom) ? custom : fallback;
            var material = layer?.Material ?? settings.Material;
            if (material == SurfaceMaterial.Mica || (background && material == SurfaceMaterial.Transparent))
                material = SurfaceMaterial.Acrylic;
            var percent = Math.Clamp(layer?.Opacity ?? (int)Math.Round(opacity * (Math.Clamp(settings.ThemeOpacity, 0, 100) / 100d)), 0, 100);
            return new LayerStyle(color, percent, material, Math.Clamp(layer?.SaturationOpacity ?? 0, 0, 100),
                Math.Clamp(layer?.BlurStrength ?? 60, 0, 100));
        }
    }

    internal LayerStyle For(ThemeLayer layer) => layer switch
    {
        ThemeLayer.Page => Primary,
        ThemeLayer.Background => Background,
        ThemeLayer.Content => Content,
        _ => Secondary
    };

    private static Color Darken(Color color, double factor)
    {
        var hsl = color.ToHsl();
        return new HslColor(1, hsl.H, hsl.S, Math.Min(.40, hsl.L * factor)).ToRgb();
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    internal static SolidColorBrush Brush(Color color, byte alpha = 255) => new(WithAlpha(color, alpha));

    internal static bool TryCustom(string? value, out Color color)
    {
        color = default;
        var hex = value?.Trim().TrimStart('#');
        return hex is { Length: 6 } && hex.All(Uri.IsHexDigit) && Color.TryParse("#" + hex, out color);
    }

    internal static Color FromWallpaper(Bitmap wallpaperSample)
    {
        using var encoded = new MemoryStream();
        wallpaperSample.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using var pixels = SKBitmap.Decode(encoded);
        if (pixels is null) return Starry;
        const int bins = 24;
        var weights = new double[bins];
        var saturations = new double[bins];
        foreach (var pixel in pixels.Pixels)
        {
            if (pixel.Alpha < 128) continue;
            var hsl = Color.FromRgb(pixel.Red, pixel.Green, pixel.Blue).ToHsl();
            var weight = hsl.S * Math.Min(hsl.L, 1 - hsl.L);
            if (weight < .035) continue;
            var bin = (int)Math.Round(hsl.H * bins / 360) % bins;
            weights[bin] += weight;
            saturations[bin] += weight * hsl.S;
        }
        if (weights.All(weight => weight == 0)) return Colors.Gray;
        var dominant = Enumerable.Range(0, bins).Where(bin => weights[bin] > 0).MaxBy(bin => weights[bin] +
            .5 * (weights[(bin + bins - 1) % bins] + weights[(bin + 1) % bins]));
        var saturation = Math.Clamp(saturations[dominant] / weights[dominant], .38, .74);
        return new HslColor(1, dominant * 360d / bins, saturation, .55).ToRgb();
    }
}
