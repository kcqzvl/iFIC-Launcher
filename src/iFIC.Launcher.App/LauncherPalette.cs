using Avalonia.Media;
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
    internal SolidColorBrush Frame { get; } = new();
    internal SolidColorBrush Action { get; } = new();
    internal SolidColorBrush Divider { get; } = new();
    internal SolidColorBrush SidebarDivider { get; } = new() { Opacity = .40 };
    internal SolidColorBrush PageFrame { get; } = new();
    internal SolidColorBrush PageHighlight { get; } = new();
    internal SolidColorBrush Highlight { get; } = new();
    internal SolidColorBrush MenuBackground { get; } = new();
    internal SolidColorBrush FrameFill { get; } = new();
    internal SolidColorBrush ButtonHover { get; } = new();
    internal SolidColorBrush ButtonPressed { get; } = new();
    internal SolidColorBrush ButtonInk { get; } = new();
    internal SolidColorBrush IconInk { get; } = new();
    internal Color? CustomFontColor { get; private set; }
    internal Color? AvatarShadowColor { get; private set; }
    internal SolidColorBrush ControlTrack { get; } = new();
    internal SolidColorBrush FieldSelection { get; } = new();
    internal SolidColorBrush ControlBorder { get; } = new();
    internal SolidColorBrush ControlFocus { get; } = new();
    internal LayerStyle Primary { get; private set; }
    internal LayerStyle Secondary { get; private set; }
    internal LayerStyle Background { get; private set; }
    internal LayerStyle Content { get; private set; }

    internal LauncherPalette(Color seed, LauncherSettings settings) => Update(seed, settings);

    internal void Update(Color seed, LauncherSettings settings)
    {
        var tone = seed.ToHsl();
        var saturation = Math.Min(tone.S, .76);
        var defaultPage = At(.15, .72);
        var defaultSecondary = At(.42, .58);
        var defaultBackground = At(.11, .66);
        Primary = Resolve(settings.PageTheme, defaultPage, 22, false);
        Secondary = Resolve(settings.SecondaryTheme, defaultSecondary, 57, false);
        Background = Resolve(settings.BackgroundTheme, defaultBackground, 49, true);
        Content = Resolve(settings.ContentTheme, Darken(defaultPage, .72), 77, true);
        FrameFill.Color = WithAlpha(Content.Color, (byte)Math.Round(Content.Opacity * 255d / 100));
        CustomFontColor = TryCustom(settings.FontColor, out var fontColor) ? fontColor : null;
        UpdateIconColor(settings.IconColor, seed);
        AvatarShadowColor = TryCustom(settings.AvatarShadowColor, out var shadowColor) ? shadowColor : null;
        var accents = Secondary.Color.ToHsl();
        AccentBrush.Color = new HslColor(1, accents.H, Math.Min(accents.S * 1.35, .80), .83).ToRgb();
        Frame.Color = WithAlpha(Accent, 85);
        Action.Color = WithAlpha(Darken(Secondary.Color, .75), 230);
        Divider.Color = WithAlpha(Accent, 82);
        var sidebar = Primary.Color.ToHsl();
        var pageAccent = new HslColor(1, sidebar.H, sidebar.S, sidebar.L < .50 ? .77 : .27).ToRgb();
        PageFrame.Color = WithAlpha(pageAccent, 88);
        PageHighlight.Color = WithAlpha(pageAccent, 59);
        Highlight.Color = WithAlpha(Accent, 59);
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

    internal void UpdateControls(Color card)
    {
        // Give the shared card tint a say even when a bright wallpaper shows through it.
        var tintWeight = Content.Opacity / 200d;
        var luminance = LauncherWindow.Luminance(card) * (1 - tintWeight) +
            LauncherWindow.Luminance(Content.Color) * tintWeight;
        var light = luminance >= .26;
        var cardTone = card.ToHsl();
        var accent = Secondary.Color.ToHsl();
        var lightness = light ? Math.Clamp(cardTone.L, .54, .92) : Math.Clamp(cardTone.L, .10, .44);
        var direction = light ? 1 : -1;
        FieldSelection.Color = Tone(lightness - direction * .10, 1, .95);
        MenuBackground.Color = card;
        ButtonHover.Color = Tone(Math.Clamp(lightness + direction * .075, .06, .96), .68, .56);
        ButtonPressed.Color = Tone(Math.Clamp(lightness + direction * .12, .05, .98), .82, .72);
        ButtonInk.Color = CustomFontColor ?? Color.Parse(light ? "#10131B" : "#F0F2FF");
        ControlTrack.Color = Tone(light ? .36 : .67, .67, .45);
        ControlBorder.Color = Tone(light ? .28 : .77, .26, .40);
        ControlFocus.Color = Tone(light ? .35 : .74, .78, .80);

        Color Tone(double lightness, double alpha, double chroma) =>
            new HslColor(alpha, accent.H, Math.Min(accent.S, .61) * chroma, lightness).ToRgb();
    }

    internal void UpdateIconColor(string? custom, Color background)
    {
        IconInk.Color = TryCustom(custom, out var color) ? color
            : LauncherWindow.Luminance(background) > .179 ? Color.Parse("#10131B") : Color.Parse("#F0F2FF");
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

    internal static Color FromWallpaper(SKColor[] pixels)
    {
        if (pixels.Length == 0) return Starry;
        const int bins = 24;
        var weights = new double[bins];
        var saturations = new double[bins];
        foreach (var pixel in pixels)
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
