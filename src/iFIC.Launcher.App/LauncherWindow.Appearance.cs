using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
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
    private SKColor[] wallpaperPixels = [];
    private LauncherPalette palette = null!;
    private LauncherSettings? appliedAppearance;
    private LauncherSettings? appearancePreview;
    private readonly SolidColorBrush automaticAvatarShadow = new(Colors.White);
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
        return Bitmap("default.png");
    }

    private static Bitmap SampleWallpaper(Bitmap image, int maxSize = 160)
    {
        var size = image.PixelSize;
        var scale = (double)maxSize / Math.Max(size.Width, size.Height);
        return image.CreateScaledBitmap(new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)),
            Math.Max(1, (int)Math.Round(size.Height * scale))), BitmapInterpolationMode.HighQuality);
    }

    private Bitmap CreateWallpaperSample()
    {
        var bitmap = SampleWallpaper(wallpaper);
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, PngBitmapEncoderOptions.Default);
        encoded.Position = 0;
        using var sample = SKBitmap.Decode(encoded);
        wallpaperPixels = sample?.Pixels ?? [];
        wallpaperColor = LauncherPalette.FromWallpaper(wallpaperPixels);
        return bitmap;
    }

    private Color SampleBackdrop(Rect bounds)
    {
        var placement = WallpaperPlacement;
        if (wallpaperPixels.Length == 0 || placement.Width <= 0 || placement.Height <= 0) return wallpaperColor;
        var size = BlurredWallpaper.PixelSize;
        const int samples = 5;
        double red = 0, green = 0, blue = 0;
        for (var row = 0; row < samples; row++)
        for (var column = 0; column < samples; column++)
        {
            var x = (bounds.X + (column + .5) * bounds.Width / samples - placement.X) / placement.Width;
            var y = (bounds.Y + (row + .5) * bounds.Height / samples - placement.Y) / placement.Height;
            var pixelX = Math.Clamp((int)(x * size.Width), 0, size.Width - 1);
            var pixelY = Math.Clamp((int)(y * size.Height), 0, size.Height - 1);
            var pixel = wallpaperPixels[pixelY * size.Width + pixelX];
            var alpha = pixel.Alpha / 255d;
            red += pixel.Red * alpha + 18 * (1 - alpha);
            green += pixel.Green * alpha + 22 * (1 - alpha);
            blue += pixel.Blue * alpha + 59 * (1 - alpha);
        }
        const int count = samples * samples;
        return Color.FromRgb((byte)(red / count), (byte)(green / count), (byte)(blue / count));
    }

    private Color AutomaticAvatarShadow(Rect frame)
    {
        var wallpaper = SampleBackdrop(frame);
        var color = SurfaceBackdrop(wallpaper, wallpaper, ThemeLayer.Page);
        var luminance = Luminance(color);
        return Contrast(luminance, 0) >= Contrast(luminance, 1) ? Colors.Black : Colors.White;
    }

    private void ApplyTheme(LauncherSettings appearance)
    {
        appliedAppearance = appearance;
        var seed = appearance.Theme == ThemeMode.Custom && LauncherPalette.TryCustom(appearance.CustomThemeColor, out var color)
            ? color : wallpaperColor;
        if (palette is null) palette = new LauncherPalette(seed, appearance);
        else palette.Update(seed, appearance);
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
        RefreshControlColors();
        if (Application.Current is { } app) ApplyControlColors(app.Resources);
        BackdropChanged?.Invoke();
    }

    private void RefreshControlColors()
    {
        var bounds = WallpaperHost?.Bounds ?? default;
        var wallpaperTone = bounds.Width > SidebarWidth && bounds.Height > HeaderHeight
            ? SampleBackdrop(new Rect(SidebarWidth, HeaderHeight, bounds.Width - SidebarWidth, bounds.Height - HeaderHeight))
            : wallpaperColor;
        var backdrop = SurfaceBackdrop(wallpaperTone, wallpaperTone, ThemeLayer.Background);
        var card = SurfaceBackdrop(backdrop, wallpaperTone, ThemeLayer.Content, usesFrameTint: true);
        palette.UpdateControls(card);
        var sidebarBounds = bounds.Width > SidebarWidth && bounds.Height > 0
            ? new Rect(0, 0, SidebarWidth, Math.Min(bounds.Height, NavigationTop + 5 * 48)) : default;
        var sidebarTone = sidebarBounds.Width > 0 ? SampleBackdrop(sidebarBounds) : wallpaperColor;
        palette.UpdateIconColor(appliedAppearance?.IconColor, SurfaceBackdrop(sidebarTone, sidebarTone, ThemeLayer.Page));
        var dividerBounds = new Rect(13, HeaderHeight - 4, SidebarWidth - 26, 2);
        var dividerTone = bounds.Width > 0 && bounds.Height > 0 ? SampleBackdrop(dividerBounds) : wallpaperColor;
        var dividerLuminance = Luminance(SurfaceBackdrop(dividerTone, dividerTone, ThemeLayer.Page));
        var pageTone = palette.Primary.Color.ToHsl();
        var darkDivider = new HslColor(1, pageTone.H, pageTone.S, .25).ToRgb();
        var lightDivider = new HslColor(1, pageTone.H, pageTone.S, .76).ToRgb();
        palette.SidebarDivider.Color = Contrast(dividerLuminance, Luminance(darkDivider)) >=
            Contrast(dividerLuminance, Luminance(lightDivider)) ? darkDivider : lightDivider;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            var frame = new Rect(bounds.Width - DockSideMargin - AvatarTileSize,
                bounds.Height - DockBottomMargin - VersionTileHeight - DockRowGap - AvatarTileSize,
                AvatarTileSize, AvatarTileSize);
            automaticAvatarShadow.Color = AutomaticAvatarShadow(frame);
        }
    }

    private void ApplyControlColors(IResourceDictionary resources)
    {
        resources["SystemAccentColor"] = palette.Secondary.Color;
        resources["LauncherDialogBackground"] = palette.MenuBackground;
        resources["LauncherTextForeground"] = palette.ButtonInk;
        resources["SystemControlForegroundBaseHighBrush"] = palette.ButtonInk;
        resources["SystemControlForegroundBaseMediumHighBrush"] = palette.ButtonInk;
        resources["SystemControlForegroundBaseMediumBrush"] = palette.ButtonInk;
        resources["SystemControlForegroundBaseMediumLowBrush"] = palette.ButtonInk;
        resources["SystemControlForegroundBaseLowBrush"] = palette.ButtonInk;
        resources["SystemControlDisabledBaseMediumLowBrush"] = palette.ButtonInk;
        SetStates("ButtonBackground", palette.FrameFill);
        SetStates("AccentButtonBackground", palette.FrameFill);
        SetStates("ToggleButtonBackgroundChecked", palette.ButtonHover);
        SetStates("ToggleSwitchFillOn", palette.ButtonHover);
        SetStates("ToggleSwitchFillOff", palette.FrameFill);
        SetStates("RadioButtonOuterEllipseCheckedFill", palette.ButtonHover);
        SetStates("RadioButtonOuterEllipseFill", palette.FrameFill);
        foreach (var state in new[] { "Checked", "Unchecked", "Indeterminate" })
        {
            SetStates("CheckBoxBackground" + state, Brushes.Transparent, true);
            SetStates("CheckBoxBorderBrush" + state, Brushes.Transparent, true);
            SetStates("CheckBoxCheckBackgroundStroke" + state, palette.ControlTrack, true);
        }
        SetStates("CheckBoxCheckBackgroundFillChecked", palette.ButtonHover);
        SetStates("CheckBoxCheckBackgroundFillIndeterminate", palette.ButtonHover);
        SetStates("CheckBoxCheckBackgroundFillUnchecked", palette.FrameFill);
        SetStates("SliderThumbBackground", palette.ButtonHover);
        SetStates("SliderTrackValueFill", palette.ButtonHover);

        SetStates("ButtonForeground", palette.ButtonInk, true);
        SetStates("AccentButtonForeground", palette.ButtonInk, true);
        SetStates("ToggleButtonForegroundChecked", palette.ButtonInk, true);
        SetStates("RadioButtonForeground", palette.ButtonInk, true);
        SetStates("CheckBoxForeground", palette.ButtonInk, true);
        SetStates("ToggleSwitchForeground", palette.ButtonInk, true);
        SetStates("ToggleSwitchKnobFillOn", palette.IconInk, true);
        SetStates("ToggleSwitchKnobFillOff", palette.IconInk, true);
        SetStates("RadioButtonCheckGlyphFill", palette.IconInk, true);
        SetStates("CheckBoxCheckGlyphForegroundChecked", palette.IconInk, true);
        SetStates("CheckBoxCheckGlyphForegroundIndeterminate", palette.IconInk, true);
        SetStates("SliderTrackFill", palette.ControlTrack, true);
        SetStates("ToggleSwitchStrokeOff", palette.ControlTrack, true);
        SetStates("ToggleSwitchStrokeOn", palette.ControlTrack, true);
        SetStates("RadioButtonOuterEllipseStroke", palette.ControlTrack, true);
        SetStates("RadioButtonOuterEllipseCheckedStroke", palette.ControlTrack, true);
        SetStates("ButtonBorderBrush", palette.ControlBorder, true);
        SetStates("AccentButtonBorderBrush", palette.ControlFocus, true);
        resources["FocusVisualPrimaryBrush"] = palette.ControlFocus;
        resources["FocusVisualSecondaryBrush"] = Brushes.Transparent;

        SetStates("TextControlBackground", palette.FrameFill, true);
        resources["TextControlBackgroundFocused"] = palette.FrameFill;
        resources["TextControlBackgroundDisabled"] = palette.FrameFill;
        SetStates("TextControlBorderBrush", palette.ControlBorder, true);
        resources["TextControlBorderBrushFocused"] = palette.ControlFocus;
        resources["TextControlBorderBrushDisabled"] = palette.ControlBorder;
        SetStates("TextControlForeground", palette.ButtonInk, true);
        resources["TextControlForegroundFocused"] = palette.ButtonInk;
        resources["TextControlForegroundDisabled"] = palette.ButtonInk;
        SetStates("TextControlPlaceholderForeground", palette.ButtonInk, true);
        resources["TextControlPlaceholderForegroundFocused"] = palette.ButtonInk;
        resources["TextControlPlaceholderForegroundDisabled"] = palette.ButtonInk;
        resources["TextControlSelectionHighlightColor"] = palette.FieldSelection;
        SetStates("TextControlButtonBackground", Brushes.Transparent);
        SetStates("TextControlButtonBorderBrush", palette.ControlBorder, true);
        SetStates("TextControlButtonForeground", palette.ButtonInk, true);

        SetStates("ComboBoxBackground", palette.FrameFill, true);
        resources["ComboBoxBackgroundUnfocused"] = palette.FrameFill;
        resources["ComboBoxBackgroundDisabled"] = palette.FrameFill;
        SetStates("ComboBoxBorderBrush", palette.ControlBorder, true);
        resources["ComboBoxBorderBrushDisabled"] = palette.ControlBorder;
        resources["ComboBoxBackgroundBorderBrushFocused"] = palette.ControlFocus;
        resources["ComboBoxBackgroundBorderBrushUnfocused"] = palette.ControlBorder;
        resources["ComboBoxDropDownBackground"] = palette.MenuBackground;
        resources["ComboBoxDropDownBorderBrush"] = palette.ControlBorder;
        SetStates("ComboBoxDropDownGlyphForeground", palette.IconInk, true);
        resources["ComboBoxDropDownGlyphForegroundFocused"] = palette.IconInk;
        resources["ComboBoxDropDownGlyphForegroundFocusedPressed"] = palette.IconInk;
        resources["ComboBoxDropDownGlyphForegroundDisabled"] = palette.IconInk;
        resources["ComboBoxForeground"] = palette.ButtonInk;
        resources["ComboBoxForegroundFocused"] = palette.ButtonInk;
        resources["ComboBoxForegroundFocusedPressed"] = palette.ButtonInk;
        resources["ComboBoxForegroundDisabled"] = palette.ButtonInk;
        resources["ComboBoxPlaceHolderForeground"] = palette.ButtonInk;
        resources["ComboBoxPlaceHolderForegroundFocusedPressed"] = palette.ButtonInk;
        SetStates("ComboBoxItemBackground", Brushes.Transparent);
        resources["ComboBoxItemBackgroundSelected"] = palette.FieldSelection;
        resources["ComboBoxItemBackgroundSelectedPointerOver"] = palette.ButtonHover;
        resources["ComboBoxItemBackgroundSelectedPressed"] = palette.ButtonPressed;
        resources["ComboBoxItemBackgroundSelectedDisabled"] = palette.FieldSelection;
        SetStates("ComboBoxItemBorderBrush", palette.ControlBorder, true);
        SetStates("ComboBoxItemBorderBrushSelected", palette.ControlBorder, true);
        SetStates("ComboBoxItemForeground", palette.ButtonInk, true);
        SetStates("ComboBoxItemForegroundSelected", palette.ButtonInk, true);
        resources["ComboBoxItemForegroundDisabled"] = palette.ButtonInk;
        resources["ComboBoxItemForegroundSelectedDisabled"] = palette.ButtonInk;

        void SetStates(string name, IBrush brush, bool sameInAllStates = false)
        {
            resources[name] = brush;
            resources[name + "PointerOver"] = sameInAllStates ? brush : palette.ButtonHover;
            resources[name + "Pressed"] = sameInAllStates ? brush : palette.ButtonPressed;
        }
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
            BlurredWallpaper = CreateWallpaperSample();
            WallpaperHost.Background = new ImageBrush(wallpaper)
                { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Bottom };
            previous.Dispose();
            previousSample.Dispose();
        }
        brand.Source = BrandBitmap(appearance.BrandIcon);
        ApplyTheme(appearance);
        foreach (var surface in WallpaperHost.GetVisualDescendants().OfType<AcrylicSurface>())
            surface.ApplyPalette(palette);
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
        var fontColor = initial.FontColor;
        var iconColor = initial.IconColor;
        var avatarShadowColor = initial.AvatarShadowColor;
        var wallpaperName = Label("");
        wallpaperName.TextTrimming = TextTrimming.CharacterEllipsis;
        wallpaperName.TextWrapping = TextWrapping.NoWrap;
        ThemeMode[] modes = [ThemeMode.Wallpaper, ThemeMode.Custom];
        var mode = new ComboBox
        {
            ItemsSource = new[] { T("根据壁纸适配", "Match wallpaper"), T("自定义颜色", "Custom color") },
            SelectedIndex = Math.Max(0, Array.IndexOf(modes, initial.Theme)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var iconChoices = Enum.GetValues<LauncherBrandIcon>();
        var brandPicker = new ComboBox
        {
            ItemsSource = iconChoices,
            ItemTemplate = new FuncDataTemplate<LauncherBrandIcon>((icon, _) => Inline(6,
                BrandImage(20, BrandBitmap(icon)),
                Label(icon switch
                {
                    LauncherBrandIcon.Pastel => T("马卡龙渐变", "Pastel rainbow"),
                    LauncherBrandIcon.White => T("白色玻璃板", "White glass pane"),
                    _ => T("普通彩虹", "Rainbow")
                }))),
            SelectedIndex = Math.Max(0, Array.IndexOf(iconChoices, initial.BrandIcon)),
            MinWidth = 172
        };
        var brandLabel = T("主图标", "Main icon");
        var restartHint = Label(T("重新启动生效", "Applies on next launch"), 11);
        var brandField = Stack(5, Inline(8, Label(brandLabel, 13), restartHint), brandPicker);
        Avalonia.Automation.AutomationProperties.SetName(brandPicker, brandLabel);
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
            ContentTheme = contentSettings(), FontColor = fontColor, IconColor = iconColor, AvatarShadowColor = avatarShadowColor,
            BrandIcon = iconChoices[Math.Max(0, brandPicker.SelectedIndex)]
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
                ? T("内置默认壁纸", "Built-in wallpaper")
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
                ContentTheme = null, BackgroundTheme = null, FontColor = null, IconColor = null, AvatarShadowColor = null,
                BrandIcon = LauncherBrandIcon.Rainbow
            };
            previewRefresh?.Dispose();
            previewRefresh = null;
            RefreshAppearance();
            rebuild(appearancePreview);
        }, available: true);
        var font = ColorField(T("字体颜色", "Font color"), T("选择字体颜色", "Choose font color"),
            T("自动字体颜色", "Automatic font color"), fontColor, color => fontColor = color, palette.ButtonInk);
        var icons = ColorField(T("图标颜色", "Icon color"), T("选择图标颜色", "Choose icon color"),
            T("自动图标颜色", "Automatic icon color"), iconColor, color => iconColor = color, palette.IconInk);
        var avatarShadow = ColorField(T("周边阴影（发光）", "Avatar outline glow"),
            T("选择头像阴影颜色", "Choose avatar shadow color"), T("自动头像阴影颜色", "Automatic avatar shadow color"),
            avatarShadowColor, color => avatarShadowColor = color, automaticAvatarShadow);

        mode.SelectionChanged += (_, _) => PreviewChanged();
        brandPicker.SelectionChanged += (_, _) => PreviewChanged();
        UpdateDraft();
        return Stack(10,
            Field(T("壁纸", "Wallpaper"), Bar(wallpaperName, Row(choose, reset))),
            Field(T("主题配色", "Theme colors"), mode),
            Row(font, avatarShadow, icons, brandField), primaryRow, secondaryRow,
            Label(T("背景颜色", "Background colors"), 15, FontWeight.SemiBold),
            contentRow, backgroundRow, Row(apply, defaults, cancelPreview));

        Control ColorField(string title, string chooseName, string autoName, string? value,
            Action<string?> write, ISolidColorBrush autoSwatch)
        {
            Color? selected = LauncherPalette.TryCustom(value, out var saved) ? saved : null;
            var label = Label("");
            var swatch = new Border { Width = 22, Height = 16, CornerRadius = new(4), BorderThickness = new(1),
                BorderBrush = palette.ControlTrack };
            var pick = Button(chooseName, async () =>
            {
                var picker = new ThemeColorEditor(selected ?? autoSwatch.Color, 100, T, allowOpacity: false);
                if (await picker.Open(this) is { } selection) SetColor(selection.Color);
            }, available: true);
            pick.Content = Inline(8, swatch, label);
            pick.Width = 132;
            pick.HorizontalContentAlignment = HorizontalAlignment.Left;
            var automatic = Button(T("自动适配", "Automatic"), () => SetColor(null), available: true);
            automatic.Width = 100;
            Avalonia.Automation.AutomationProperties.SetName(automatic, autoName);
            UpdateSwatch();
            return Field(title, Row(pick, automatic));

            void SetColor(Color? color)
            {
                if (selected == color) return;
                selected = color;
                UpdateSwatch();
                write(color is { } choice ? Hex(choice) : null);
                PreviewChanged();
            }

            void UpdateSwatch()
            {
                label.Text = selected is { } color ? Hex(color) : T("自动适配", "Automatic");
                swatch.Background = selected is { } choice ? LauncherPalette.Brush(choice) : autoSwatch;
            }

            static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }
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
            ThemeLayer.Content => T("框体颜色", "Frame colors"),
            _ => T("页面壁纸叠层", "Page wallpaper overlay")
        };
        var description = layer switch
        {
            ThemeLayer.Page => T("侧栏颜色及首页常驻框的材质", "Sidebar tint and home tile material"),
            ThemeLayer.Secondary => T("交互强调色及浮层材质", "Interaction accent and overlay material"),
            ThemeLayer.Content => T("卡片、输入框、按钮和浮层共用的颜色", "Shared tint for cards, inputs, buttons and overlays"),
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
        pick.Content = Inline(8, chip, Label(T("叠加色", "Tint color"), 13));
        Avalonia.Automation.AutomationProperties.SetName(pick, title + " " + T("叠加色", "Tint color"));
        bool IsCustomMode() => mode.SelectedIndex == 1;
        pick.IsVisible = IsCustomMode();
        mode.SelectionChanged += (_, _) => pick.IsVisible = IsCustomMode();
        var inputs = Stack(6, Row(material, pick, opacityRow, saturationRow), blurBody);
        return (Disclosure(title, inputs, openThemeLayers.Contains(layer), open =>
            {
                if (open) openThemeLayers.Add(layer);
                else openThemeLayers.Remove(layer);
            }, Label(description, 12)),
            () => new ThemeLayerSettings(IsCustomMode()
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
            var number = new InlineNumber(InlineSaveHint)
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
            var unit = Label("%", 12);
            unit.VerticalAlignment = VerticalAlignment.Center;
            return (Stack(3, Label(name, 12), Inline(6, slider, number, unit)), slider);
        }
    }
}
