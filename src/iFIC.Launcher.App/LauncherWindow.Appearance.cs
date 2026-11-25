using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using iFIC.Launcher.Core;
using SkiaSharp;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private Bitmap wallpaper;
    private Color wallpaperColor;
    private LauncherPalette palette = null!;
    private LauncherSettings? appliedAppearance;
    private LauncherSettings? appearancePreview;
    private IDisposable? previewRefresh;
    private readonly HashSet<ThemeLayer> openThemeLayers = [];
    private bool appearanceExpanded;
    private readonly Dictionary<Bitmap, Bitmap> grayscaleSamples = [];
    private readonly Dictionary<int, Bitmap> blurSamples = [];
    private Bitmap? blurSource;
    private Size wallpaperPlacementHost;
    private Size wallpaperPlacementImage;
    private Rect wallpaperPlacement;

    internal Rect WallpaperPlacement
    {
        get
        {
            var host = WallpaperHost.Bounds.Size;
            var image = wallpaper.Size;
            if (host == wallpaperPlacementHost && image == wallpaperPlacementImage) return wallpaperPlacement;
            wallpaperPlacementHost = host;
            wallpaperPlacementImage = image;
            // Match the main wallpaper's UniformToFill stretch and bottom alignment.
            var scale = Math.Max(host.Width / image.Width, host.Height / image.Height);
            var width = image.Width * scale;
            var height = image.Height * scale;
            return wallpaperPlacement = new Rect((host.Width - width) / 2, host.Height - height, width, height);
        }
    }

    private Bitmap LoadWallpaper(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            try { return new Bitmap(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException
                or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                // A saved wallpaper can be moved, removed or replaced outside the launcher.
            }
        }
        return Bitmap("1153402720.jpg");
    }

    private static Bitmap SampleWallpaper(Bitmap image, int maxSize = 160)
    {
        var size = image.PixelSize;
        var scale = (double)maxSize / Math.Max(size.Width, size.Height);
        return image.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)),
            Math.Max(1, (int)Math.Round(size.Height * scale))), BitmapInterpolationMode.HighQuality);
    }

    private void ApplyTheme(LauncherSettings appearance)
    {
        appliedAppearance = appearance;
        var seed = appearance.Theme switch
        {
            ThemeMode.Wallpaper => wallpaperColor,
            ThemeMode.Custom when LauncherPalette.TryCustom(appearance.CustomThemeColor, out var color) =>
                color,
            _ => LauncherPalette.Starry
        };
        var builtIn = appearance.Theme == ThemeMode.Default ||
            (appearance.Theme == ThemeMode.Wallpaper && appearance.WallpaperPath is null);
        if (palette is null) palette = new LauncherPalette(seed, appearance, builtIn);
        else palette.Update(seed, appearance, builtIn);
        var chrome = wallpaperColor.ToHsl();
        Chrome.Color = new HslColor(1, chrome.H, Math.Min(.75, chrome.S), .85).ToRgb();
        var activeBlur = new HashSet<int>();
        foreach (var layer in Enum.GetValues<ThemeLayer>())
        {
            var style = palette.For(layer);
            if (style.Material == SurfaceMaterial.Blur && style.BlurStrength > 0)
                activeBlur.Add(style.BlurStrength);
            var sample = WallpaperFor(style);
            if (style.SaturationOpacity == 0) continue;
            if (grayscaleSamples.ContainsKey(sample)) continue;
            using var sized = sample == wallpaper ? SampleWallpaper(sample, 1600) : null;
            grayscaleSamples[sample] = Grayscale(sized ?? sample);
        }
        foreach (var strength in blurSamples.Keys.Where(strength => !activeBlur.Contains(strength)).ToArray())
        {
            var sample = blurSamples[strength];
            blurSamples.Remove(strength);
            if (grayscaleSamples.Remove(sample, out var gray)) gray.Dispose();
            sample.Dispose();
        }
        Resources["SystemAccentColor"] = palette.Accent;
        Resources["ComboBoxDropDownBackground"] = palette.MenuBackground;
        Resources["ComboBoxDropDownBorderBrush"] = palette.Frame;
        Resources["ComboBoxBackgroundPointerOver"] = palette.Highlight;
        Resources["ComboBoxBackgroundPressed"] = palette.Action;
        Resources["ComboBoxBorderBrushPointerOver"] = palette.Frame;
        Resources["ComboBoxBorderBrushPressed"] = palette.AccentBrush;
        Resources["ComboBoxDropDownGlyphForeground"] = palette.AccentBrush;
        Resources["ComboBoxItemBackgroundPointerOver"] = palette.Highlight;
        Resources["ComboBoxItemBackgroundPressed"] = palette.Action;
        Resources["ComboBoxItemBackgroundSelected"] = palette.Highlight;
        Resources["ComboBoxItemBackgroundSelectedPointerOver"] = palette.Action;
        Resources["ComboBoxItemBackgroundSelectedPressed"] = palette.Action;
        var inputTone = palette.MenuBackground.Color.ToHsl();
        var focused = new HslColor(1, inputTone.H, inputTone.S, .20).ToRgb();
        if (Application.Current is { } app)
        {
            var fields = app.Resources;
            fields["TextControlBackground"] = LauncherPalette.Brush(palette.MenuBackground.Color, 181);
            fields["TextControlBackgroundPointerOver"] = LauncherPalette.Brush(focused, 190);
            fields["TextControlBackgroundFocused"] = LauncherPalette.Brush(focused, 208);
            fields["TextControlBorderBrush"] = palette.Frame;
            fields["TextControlBorderBrushPointerOver"] = palette.MutedBrush;
            fields["TextControlBorderBrushFocused"] = palette.AccentBrush;
            fields["TextControlSelectionHighlightColor"] = palette.Action;
            fields["TextControlPlaceholderForeground"] = palette.MutedBrush;
        }
        var progressAlpha = (byte)Math.Round(palette.Secondary.Opacity * 255d / 100);
        progress.Foreground = LauncherPalette.Brush(palette.Accent, progressAlpha);
        progress.Background = LauncherPalette.Brush(palette.Accent, (byte)Math.Round(progressAlpha * .30));
    }

    private void RefreshAppearance()
    {
        var appearance = appearancePreview ?? Settings;
        if (appearance == appliedAppearance) return;
        if (appearance.WallpaperPath != appliedAppearance?.WallpaperPath)
        {
            DisposeGrayscaleSamples();
            DisposeBlurSamples();
            var previous = wallpaper;
            var previousSample = BlurredWallpaper;
            wallpaper = LoadWallpaper(appearance.WallpaperPath);
            BlurredWallpaper = SampleWallpaper(wallpaper);
            wallpaperColor = LauncherPalette.FromWallpaper(BlurredWallpaper);
            WallpaperHost.Background = new ImageBrush(wallpaper)
                { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Bottom };
            previous.Dispose();
            previousSample.Dispose();
        }
        ApplyTheme(appearance);
        foreach (var surface in WallpaperHost.GetVisualDescendants().OfType<AcrylicSurface>())
            surface.ApplyPalette(palette);
        divider.Background = LauncherPalette.Brush(palette.Base, 165);
    }

    private Bitmap WallpaperFor(LayerStyle style)
    {
        if (style.Material == SurfaceMaterial.Transparent ||
            style.Material == SurfaceMaterial.Blur && style.BlurStrength == 0) return wallpaper;
        if (style.Material != SurfaceMaterial.Blur) return BlurredWallpaper;
        if (blurSamples.TryGetValue(style.BlurStrength, out var sample)) return sample;
        blurSource ??= SampleWallpaper(wallpaper, 480);
        var sigma = (float)(style.BlurStrength * .22);
        using var filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };
        return blurSamples[style.BlurStrength] = FilterWallpaper(blurSource, paint);
    }

    internal Bitmap WallpaperLayer(LayerStyle style, bool grayscale)
    {
        var image = WallpaperFor(style);
        return grayscale ? grayscaleSamples.GetValueOrDefault(image, image) : image;
    }

    private void DisposeBlurSamples()
    {
        foreach (var sample in blurSamples.Values) sample.Dispose();
        blurSamples.Clear();
        blurSource?.Dispose();
        blurSource = null;
    }

    private void DisposeGrayscaleSamples()
    {
        foreach (var sample in grayscaleSamples.Values) sample.Dispose();
        grayscaleSamples.Clear();
    }

    private static Bitmap Grayscale(Bitmap image)
    {
        using var filter = SKColorFilter.CreateColorMatrix([
            .2126f, .7152f, .0722f, 0, 0,
            .2126f, .7152f, .0722f, 0, 0,
            .2126f, .7152f, .0722f, 0, 0,
            0, 0, 0, 1, 0]);
        using var paint = new SKPaint { ColorFilter = filter };
        return FilterWallpaper(image, paint);
    }

    private static Bitmap FilterWallpaper(Bitmap image, SKPaint paint)
    {
        using var encoded = new MemoryStream();
        image.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using var source = SKBitmap.Decode(encoded);
        using var result = new SKBitmap(source.Width, source.Height);
        using var canvas = new SKCanvas(result);
        canvas.DrawBitmap(source, 0, 0, paint);
        using var png = result.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);
    }

    private void StopAppearancePreview()
    {
        previewRefresh?.Dispose();
        previewRefresh = null;
        appearancePreview = null;
        RefreshAppearance();
    }

    private Control AppearanceSettings()
    {
        var editor = new ContentControl();
        Populate(appearancePreview ?? Settings);
        return Panel(Disclosure(T("个性化", "Personalization"), editor, appearanceExpanded, open => appearanceExpanded = open));

        void Populate(LauncherSettings initial) =>
            editor.Content = AppearanceEditor(initial, Populate);
    }

    private Control AppearanceEditor(LauncherSettings initial, Action<LauncherSettings> rebuild)
    {
        var path = initial.WallpaperPath;
        var wallpaperName = Label("", Muted);
        wallpaperName.TextTrimming = TextTrimming.CharacterEllipsis;
        wallpaperName.TextWrapping = TextWrapping.NoWrap;
        ThemeMode[] modes = [ThemeMode.Wallpaper, ThemeMode.Default, ThemeMode.Custom];
        var mode = new ComboBox
        {
            ItemsSource = new[] { T("根据壁纸适配", "Match wallpaper"), T("默认星空配色", "Default starry palette"), T("自定义颜色", "Custom color") },
            SelectedIndex = Math.Max(0, Array.IndexOf(modes, initial.Theme)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Action? updatePreview = null;
        var (primaryRow, primarySettings) = ThemeLayerEditor(ThemeLayer.Page, initial.PageTheme, mode, () => updatePreview?.Invoke());
        var (secondaryRow, secondarySettings) = ThemeLayerEditor(ThemeLayer.Secondary, initial.SecondaryTheme, mode, () => updatePreview?.Invoke());
        var (backgroundRow, backgroundSettings) = ThemeLayerEditor(ThemeLayer.Background, initial.BackgroundTheme, mode, () => updatePreview?.Invoke());
        var (contentRow, contentSettings) = ThemeLayerEditor(ThemeLayer.Content, initial.ContentTheme, mode, () => updatePreview?.Invoke());
        var cancelPreview = Button(T("取消预览", "Cancel preview"), () =>
        {
            StopAppearancePreview();
            rebuild(Settings);
        }, available: true);
        cancelPreview.IsVisible = appearancePreview is not null;
        updatePreview = PreviewChanged;

        LauncherSettings Read() => Settings with
        {
            WallpaperPath = path, Theme = modes[Math.Max(0, mode.SelectedIndex)],
            CustomThemeColor = initial.CustomThemeColor, ThemeOpacity = initial.ThemeOpacity, Material = initial.Material,
            PageTheme = primarySettings(), SecondaryTheme = secondarySettings(), BackgroundTheme = backgroundSettings(),
            ContentTheme = contentSettings()
        };

        void PreviewChanged()
        {
            appearancePreview = Read();
            cancelPreview.IsVisible = true;
            previewRefresh?.Dispose();
            previewRefresh = DispatcherTimer.RunOnce(RefreshAppearance, TimeSpan.FromMilliseconds(30));
        }

        void UpdateDraft()
        {
            wallpaperName.Text = path is null
                ? T("内置星空壁纸", "Built-in starry wallpaper")
                : Path.GetFileName(path);
            ToolTip.SetTip(wallpaperName, path);
        }

        var choose = Button(T("选择壁纸", "Choose wallpaper"), async () =>
        {
            if (!StorageProvider.CanOpen) return;
            var file = (await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = T("选择壁纸", "Choose wallpaper"),
                FileTypeFilter = [FilePickerFileTypes.ImageAll]
            })).FirstOrDefault();
            if (file?.TryGetLocalPath() is not { } selected) return;
            using var check = new Bitmap(selected);
            path = selected;
            UpdateDraft();
            PreviewChanged();
        }, available: true);
        var reset = Button(T("还原壁纸", "Restore wallpaper"), () =>
        {
            path = null;
            UpdateDraft();
            PreviewChanged();
        }, available: true);
        var apply = Button(T("应用外观", "Apply appearance"), () =>
        {
            if (path is not null)
            {
                using var check = new Bitmap(path);
            }
            model.SaveSettings(Read());
            StopAppearancePreview();
            cancelPreview.IsVisible = false;
        }, "accent", "check", available: true);
        var defaults = Button(T("恢复默认", "Restore defaults"), () =>
        {
            appearancePreview = Settings with
            {
                WallpaperPath = null, Theme = ThemeMode.Wallpaper, CustomThemeColor = null, ThemeOpacity = 100,
                Material = SurfaceMaterial.Acrylic, PageTheme = null, SecondaryTheme = null,
                ContentTheme = null, BackgroundTheme = null
            };
            previewRefresh?.Dispose();
            previewRefresh = null;
            RefreshAppearance();
            rebuild(appearancePreview);
        }, available: true);
        mode.SelectionChanged += (_, _) => PreviewChanged();
        UpdateDraft();
        return Stack(10,
            Field(T("壁纸", "Wallpaper"), Bar(wallpaperName, Row(choose, reset))),
            Field(T("主题配色", "Theme colors"), mode), primaryRow, secondaryRow,
            Label(T("背景颜色", "Background colors"), Pale, 15, FontWeight.SemiBold),
            contentRow, backgroundRow, Row(apply, defaults, cancelPreview));
    }

    private (Control Row, Func<ThemeLayerSettings> Read) ThemeLayerEditor(ThemeLayer layer,
        ThemeLayerSettings? saved, ComboBox mode, Action changed)
    {
        var style = palette.For(layer);
        var color = LauncherPalette.TryCustom(saved?.Color, out var previous) ? previous : style.Color;
        var opacity = style.Opacity;
        string? custom = saved?.Color;
        var title = layer switch
        {
            ThemeLayer.Page => T("页面主题色", "Page theme"),
            ThemeLayer.Secondary => T("二级页面主题色", "Secondary theme"),
            ThemeLayer.Content => T("内容卡片", "Content cards"),
            _ => T("页面壁纸叠层", "Page wallpaper overlay")
        };
        var description = layer switch
        {
            ThemeLayer.Page => T("侧栏、玩家卡片与当前版本", "Sidebar, player card and current version"),
            ThemeLayer.Secondary => T("侧栏高亮、悬停提示与展开面板", "Sidebar highlight, hover labels and expanded panels"),
            ThemeLayer.Content => T("外观设置和其他页面的内容卡片", "Appearance settings and other content cards"),
            _ => T("切换页面后的壁纸叠层", "Wallpaper overlay on navigation pages")
        };
        SurfaceMaterial[] materials = layer is ThemeLayer.Background or ThemeLayer.Content
            ? [SurfaceMaterial.Blur, SurfaceMaterial.Acrylic]
            : [SurfaceMaterial.Transparent, SurfaceMaterial.Blur, SurfaceMaterial.Acrylic];
        var material = new ComboBox
        {
            ItemsSource = materials.Select(value => value switch
            {
                SurfaceMaterial.Transparent => T("透明", "Transparent"),
                SurfaceMaterial.Blur => T("模糊", "Blur"),
                _ => T("亚克力", "Acrylic")
            }).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(materials, style.Material)), MinWidth = 100
        };
        Avalonia.Automation.AutomationProperties.SetName(material, title + " " + T("材质", "Material"));
        var (opacityRow, opacitySlider) = PercentageSlider(T("叠加色不透明度", "Tint opacity"), opacity);
        var (saturationRow, saturationSlider) = PercentageSlider(T("饱和度不透明度", "Saturation blend"), style.SaturationOpacity);
        var (blurRow, blurSlider) = PercentageSlider(T("模糊强度", "Blur strength"), style.BlurStrength);
        var blurBody = new DisclosureBody(blurRow, materials[material.SelectedIndex] == SurfaceMaterial.Blur);
        material.SelectionChanged += (_, _) =>
        {
            blurBody.SetExpanded(material.SelectedIndex >= 0 && materials[material.SelectedIndex] == SurfaceMaterial.Blur);
            changed();
        };
        ToolTip.SetTip(saturationRow, T("0% 保留壁纸颜色，100% 将壁纸取样去色。叠加色独立保留。",
            "0% keeps the wallpaper colors. 100% desaturates the wallpaper sample. The tint keeps its color."));
        var chip = new Border { Width = 28, Height = 18, CornerRadius = new(4), Background = LauncherPalette.Brush(color) };
        var pick = Button(T("叠加色", "Tint color"), async () =>
        {
            var editor = new ThemeColorEditor(color, (int)Math.Round(opacitySlider.Value), T);
            var result = await editor.Open(this);
            if (result is not { } selection) return;
            color = selection.Color;
            custom = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            opacitySlider.Value = selection.Opacity;
            chip.Background = LauncherPalette.Brush(color);
            changed();
        }, available: true);
        pick.Content = Inline(8, chip, Label(T("叠加色", "Tint color"), Pale, 13));
        Avalonia.Automation.AutomationProperties.SetName(pick, title + " " + T("叠加色", "Tint color"));
        pick.IsVisible = mode.SelectedIndex == 2;
        mode.SelectionChanged += (_, _) => pick.IsVisible = mode.SelectedIndex == 2;
        var inputs = Stack(6, Row(material, pick, opacityRow, saturationRow), blurBody);
        return (Disclosure(title, inputs, openThemeLayers.Contains(layer), open =>
            {
                if (open) openThemeLayers.Add(layer);
                else openThemeLayers.Remove(layer);
            }, Label(description, Muted, 12)),
            () => new ThemeLayerSettings(mode.SelectedIndex == 2
                ? custom ?? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : custom,
                (int)opacitySlider.Value, materials[Math.Max(0, material.SelectedIndex)],
                (int)saturationSlider.Value, (int)blurSlider.Value));

        (Control Row, Slider Slider) PercentageSlider(string name, int value)
        {
            var slider = new Slider
            {
                Minimum = 0, Maximum = 100, Value = value, Width = 90,
                SmallChange = 1, TickFrequency = 1, IsSnapToTickEnabled = true
            };
            Avalonia.Automation.AutomationProperties.SetName(slider, title + " " + name);
            var number = new NumericUpDown
            {
                Minimum = 0, Maximum = 100, Value = value, Width = 54, MinHeight = 30,
                ClipValueToMinMax = true, FormatString = "0", ShowButtonSpinner = false, AllowSpin = false,
                TextAlignment = TextAlignment.Right, Padding = new(5, 3)
            };
            Avalonia.Automation.AutomationProperties.SetName(number, title + " " + name + " " + T("数值", "value"));
            slider.ValueChanged += (_, _) =>
            {
                number.Value = (decimal)slider.Value;
                changed();
            };
            number.ValueChanged += (_, _) =>
            {
                if (number.Value is { } percent) slider.Value = (double)Math.Round(percent);
            };
            var unit = Label("%", Muted, 12);
            unit.VerticalAlignment = VerticalAlignment.Center;
            return (Stack(3, Label(name, Muted, 12), Inline(6, slider, number, unit)), slider);
        }
    }
}
