using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using iFIC.Launcher.Core;
using SkiaSharp;

namespace iFIC.Launcher.App;

internal sealed class AcrylicSurface : Grid
{
    private readonly WallpaperSample backdrop;
    private readonly Border grain;
    private readonly Border coating;
    private readonly ThemeLayer layer;
    internal ThemeLayer Layer => layer;
    internal bool UsesFrameTint { get; }
    private static readonly Lazy<ImageBrush> GrainBrush = new(CreateGrain);

    internal AcrylicSurface(LauncherPalette palette, Control? content, ThemeLayer layer = ThemeLayer.Secondary,
        Thickness padding = default, bool usesFrameTint = true)
    {
        this.layer = layer;
        UsesFrameTint = usesFrameTint;
        backdrop = new WallpaperSample { IsHitTestVisible = false };
        RenderOptions.SetBitmapInterpolationMode(backdrop, BitmapInterpolationMode.LowQuality);
        grain = new Border { IsHitTestVisible = false, Background = GrainBrush.Value };
        coating = new Border { Padding = padding, Child = content };
        Children.Add(backdrop);
        Children.Add(grain);
        Children.Add(coating);
        ApplyPalette(palette);
    }

    internal void SetFrame(CornerRadius corners, Thickness thickness)
    {
        backdrop.SetCorners(corners);
        grain.CornerRadius = corners;
        coating.CornerRadius = corners;
        coating.BorderThickness = thickness;
    }

    internal void RefreshWallpaperPosition() => backdrop.UpdateWallpaperBounds();

    internal void ApplyPalette(LauncherPalette palette)
    {
        var style = palette.For(layer);
        var opacity = (byte)Math.Round(style.Opacity * 255d / 100);
        coating.Background = UsesFrameTint ? palette.FrameFill : style.Material == SurfaceMaterial.Acrylic
            ? Tint(style.Color, opacity)
            : LauncherPalette.Brush(style.Color, opacity);
        coating.BorderBrush = UsesFrameTint ? palette.ControlBorder :
            layer == ThemeLayer.Page ? palette.PageFrame : LauncherPalette.Brush(palette.Accent, 88);
        grain.IsVisible = style.Material == SurfaceMaterial.Acrylic;
        backdrop.SampleStyle = style;
        backdrop.Desaturation = style.SaturationOpacity / 100d;
        backdrop.SampleOpacity = style.Material switch
        {
            SurfaceMaterial.Transparent => 0,
            SurfaceMaterial.Blur => .93,
            _ => layer == ThemeLayer.Page ? .19 : .52
        };
        backdrop.IsVisible = backdrop.SampleOpacity > 0 || backdrop.Desaturation > 0;
        backdrop.UpdateWallpaperBounds();
        backdrop.InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
    {
        base.OnAttachedToVisualTree(args);
        if (this.FindAncestorOfType<LauncherWindow>() is { } window) ApplyPalette(window.CurrentPalette);
    }

    internal static readonly IControlTemplate ButtonTemplate = new FuncControlTemplate<Button>((_, _) =>
        new ContentPresenter
        {
            [!ContentPresenter.BackgroundProperty] = new TemplateBinding(TemplatedControl.BackgroundProperty),
            [!ContentPresenter.CornerRadiusProperty] = new TemplateBinding(TemplatedControl.CornerRadiusProperty),
            [!ContentPresenter.PaddingProperty] = new TemplateBinding(TemplatedControl.PaddingProperty),
            [!ContentPresenter.ContentProperty] = new TemplateBinding(ContentControl.ContentProperty),
            [!ContentPresenter.HorizontalContentAlignmentProperty] = new TemplateBinding(ContentControl.HorizontalContentAlignmentProperty),
            [!ContentPresenter.VerticalContentAlignmentProperty] = new TemplateBinding(ContentControl.VerticalContentAlignmentProperty)
        });

    private static LinearGradientBrush Tint(Color color, byte opacity) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = new GradientStops
        {
            new(Color.FromArgb(opacity, color.R, color.G, color.B), 0),
            new(Color.FromArgb(opacity, (byte)(color.R * .88), (byte)(color.G * .88), (byte)(color.B * .88)), 1)
        }
    };

    private static ImageBrush CreateGrain()
    {
        const int size = 64;
        using var tile = new SKBitmap(size, size);
        var random = new Random(114);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var gray = random.Next(2) == 0 ? (byte)0 : (byte)255;
            tile.SetPixel(x, y, new SKColor(gray, gray, gray, (byte)random.Next(2, 12)));
        }
        using var encoded = tile.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = encoded.AsStream();
        return new ImageBrush(new Bitmap(stream))
        {
            TileMode = TileMode.Tile, Stretch = Stretch.Fill, DestinationRect = new RelativeRect(0,0,size,size,RelativeUnit.Absolute)
        };
    }

    private sealed class WallpaperSample : Control
    {
        private LauncherWindow? window;
        private CornerRadius corners;
        private Rect wallpaperBounds;
        private Rect sampleBounds;
        internal LayerStyle SampleStyle { get; set; }
        internal double Desaturation { get; set; }
        internal double SampleOpacity { get; set; }

        public WallpaperSample() => LayoutUpdated += (_, _) => UpdateWallpaperBounds();

        internal void SetCorners(CornerRadius value)
        {
            corners = value;
            InvalidateVisual();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs args)
        {
            base.OnAttachedToVisualTree(args);
            window = this.FindAncestorOfType<LauncherWindow>();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
        {
            window = null;
            wallpaperBounds = default;
            sampleBounds = default;
            base.OnDetachedFromVisualTree(args);
        }

        internal void UpdateWallpaperBounds()
        {
            if (window is null || !IsEffectivelyVisible ||
                this.TranslatePoint(default, window.WallpaperHost) is not { } origin) return;
            var viewport = new Rect(-origin.X, -origin.Y, window.WallpaperHost.Bounds.Width, window.WallpaperHost.Bounds.Height);
            var visible = new Rect(Bounds.Size).Intersect(viewport);
            if (visible.Width <= 0 || visible.Height <= 0)
            {
                if (sampleBounds == default) return;
                sampleBounds = default;
                InvalidateVisual();
                return;
            }
            var bounds = window.WallpaperPlacement.Translate(new Vector(-origin.X, -origin.Y));
            if (wallpaperBounds == bounds && sampleBounds == visible) return;
            wallpaperBounds = bounds;
            sampleBounds = visible;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            if (window is null || sampleBounds.Width <= 0 || wallpaperBounds.Width <= 0) return;
            using var clip = context.PushClip(new RoundedRect(new Rect(Bounds.Size), corners));
            if (SampleOpacity > 0 && Desaturation < 1)
            {
                using var materialBlend = context.PushOpacity(SampleOpacity);
                DrawSample(context, window.WallpaperLayer(SampleStyle, grayscale: false));
            }
            if (Desaturation <= 0) return;
            using var blend = context.PushOpacity(Desaturation);
            DrawSample(context, window.WallpaperLayer(SampleStyle, grayscale: true));
        }

        private void DrawSample(DrawingContext context, Bitmap bitmap)
        {
            var size = bitmap.Size;
            var x = size.Width / wallpaperBounds.Width;
            var y = size.Height / wallpaperBounds.Height;
            var source = new Rect((sampleBounds.X - wallpaperBounds.X) * x, (sampleBounds.Y - wallpaperBounds.Y) * y,
                sampleBounds.Width * x, sampleBounds.Height * y);
            context.DrawImage(bitmap, source, sampleBounds);
        }
    }
}
