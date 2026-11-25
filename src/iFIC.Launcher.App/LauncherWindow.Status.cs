using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private const double StatusMargin = 8;
    private const double StatusWindowButtonsSpace = HeaderHorizontalPadding + 3 * 32 + StatusMargin;

    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar progress = new()
    {
        Height = 4, MinHeight = 4, Margin = new(14, 0, 14, 3), CornerRadius = new(2),
        IsHitTestVisible = false, IsVisible = false
    };
    private readonly Button cancel = new();
    private AcrylicSurface statusBar = null!;
    private IDisposable? statusExpiry;
    private IDisposable? statusHide;
    private IDisposable? statusUpdate;
    private string? latestStatusMessage;
    private bool statusExpired;
    private bool statusShown;

    private Canvas CreateStatusOverlay()
    {
        var overlay = new Canvas { ZIndex = 1 };
        cancel.Click += (_, _) => model.Cancel();
        cancel.Background = palette.Action;
        cancel.Template = AcrylicSurface.ButtonTemplate;
        cancel.MinHeight = 26;
        cancel.Padding = new Thickness(12, 3);
        cancel.CornerRadius = new(6);
        cancel.Cursor = new Cursor(StandardCursorType.Hand);
        status.MaxLines = 4;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        statusBar = new AcrylicSurface(palette, Bar(status, cancel), padding: new(12, 7))
        {
            MinWidth = 148, MaxWidth = 288, MinHeight = 38, IsVisible = false, Opacity = 0,
            Cursor = new Cursor(StandardCursorType.SizeAll),
            Transitions = new Transitions { new DoubleTransition
            {
                Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut()
            } }
        };
        statusBar.SetFrame(new(8), new(1));
        var positionTransform = new TranslateTransform();
        statusBar.RenderTransform = positionTransform;
        overlay.Children.Add(statusBar);
        Point? movedTo = null;
        IPointer? dragging = null;
        Point press = default;
        Point start = default;
        bool dragStarted = false;
        overlay.SizeChanged += (_, _) => Position();
        statusBar.SizeChanged += (_, _) => Position();
        context.SizeChanged += (_, _) => Position();
        statusBar.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed ||
                args.Source is Visual source && (source == cancel || cancel.IsVisualAncestorOf(source))) return;
            dragging = args.Pointer;
            dragStarted = false;
            press = args.GetPosition(overlay);
            start = new Point(positionTransform.X, positionTransform.Y);
            dragging.Capture(statusBar);
            args.Handled = true;
        };
        statusBar.PointerMoved += (_, args) =>
        {
            if (args.Pointer != dragging) return;
            var delta = args.GetPosition(overlay) - press;
            if (!dragStarted && Math.Abs(delta.X) < 3 && Math.Abs(delta.Y) < 3) return;
            dragStarted = true;
            var current = new Point(positionTransform.X, positionTransform.Y);
            var movement = StayInWindow(start + delta) - current;
            var width = statusBar.Bounds.Width;
            var buttonsLeft = overlay.Bounds.Width - StatusWindowButtonsSpace;
            // Expand each protected region so the left edge can stand in for the whole box.
            var titleZone = new Rect(-width, 0, TitleSpace() + width, HeaderHeight);
            var buttonZone = new Rect(buttonsLeft - width, 0, StatusWindowButtonsSpace + width, HeaderHeight);
            var fraction = Math.Min(DragLimit(current, movement, titleZone), DragLimit(current, movement, buttonZone));
            var stopped = current + movement * fraction;
            movedTo = stopped;
            SetPosition(stopped);
        };
        statusBar.PointerReleased += (_, args) =>
        {
            if (args.Pointer == dragging) dragging.Capture(null);
        };
        statusBar.PointerCaptureLost += (_, _) => dragging = null;
        return overlay;

        Point StayInWindow(Point point)
        {
            var maxY = Math.Max(StatusMargin, overlay.Bounds.Height - statusBar.Bounds.Height - StatusMargin);
            var maxX = Math.Max(StatusMargin, overlay.Bounds.Width - statusBar.Bounds.Width - StatusMargin);
            return new Point(Math.Clamp(point.X, StatusMargin, maxX), Math.Clamp(point.Y, StatusMargin, maxY));
        }

        double TitleSpace() =>
            (context.TranslatePoint(new Point(context.Bounds.Width, 0), overlay)?.X
                ?? SidebarWidth + HeaderHorizontalPadding) + StatusMargin;

        void Position()
        {
            var leftLimit = TitleSpace();
            var buttonsLeft = overlay.Bounds.Width - StatusWindowButtonsSpace;
            var rightLimit = buttonsLeft - statusBar.Bounds.Width;
            var defaultLeft = (SidebarWidth + overlay.Bounds.Width - statusBar.Bounds.Width) / 2;
            var position = StayInWindow(movedTo ?? new Point(defaultLeft,
                (HeaderHeight - statusBar.Bounds.Height) / 2));
            if (position.Y < HeaderHeight)
            {
                position = leftLimit <= rightLimit
                    ? new Point(Math.Clamp(position.X, leftLimit, rightLimit), position.Y)
                    : StayInWindow(new Point(position.X, HeaderHeight));
            }
            SetPosition(position);
        }

        void SetPosition(Point position)
        {
            if (position.X == positionTransform.X && position.Y == positionTransform.Y) return;
            positionTransform.X = position.X;
            positionTransform.Y = position.Y;
            statusBar.RefreshWallpaperPosition();
        }
    }

    private void QueueStatusProgress()
    {
        statusUpdate ??= DispatcherTimer.RunOnce(() =>
        {
            statusUpdate = null;
            UpdateStatus();
        }, TimeSpan.FromMilliseconds(40));
    }

    private static double DragLimit(Point start, Vector movement, Rect zone)
    {
        var enter = 0d;
        var exit = 1d;
        return ClipAxis(start.X, movement.X, zone.Left, zone.Right) &&
               ClipAxis(start.Y, movement.Y, zone.Top, zone.Bottom) ? enter : 1;

        bool ClipAxis(double origin, double distance, double lower, double upper)
        {
            if (distance == 0) return origin > lower && origin < upper;
            var first = (lower - origin) / distance;
            var last = (upper - origin) / distance;
            enter = Math.Max(enter, Math.Min(first, last));
            exit = Math.Min(exit, Math.Max(first, last));
            return enter < exit;
        }
    }

    private void UpdateStatus(bool newMessage = false)
    {
        statusUpdate?.Dispose();
        statusUpdate = null;
        var message = model.Message;
        if (newMessage || latestStatusMessage != message)
        {
            latestStatusMessage = message;
            statusExpired = false;
            statusExpiry?.Dispose();
            statusExpiry = null;
        }
        var task = model.Progress;
        status.Foreground = message is not null && model.MessageIsError ? Brush.Parse("#F1A1A1") : Pale;
        var text = message ?? (model.GameRunning ? T("游戏运行中", "Game running") : task?.Message switch
        {
            "Launch" => T("正在启动游戏…", "Starting game…"),
            "Java" => T("Java 运行时", "Java runtime"), "Loader" => T("安装加载器", "Installing loader"),
            "Game files" => T("游戏文件", "Game files"), "Verify files" => T("验证游戏文件", "Verifying game files"),
            "Modrinth" => T("Modrinth 资源", "Modrinth resources"), _ => T("正在处理", "Working")
        });
        if (message is null && !model.GameRunning && task is { Total: > 0 })
            text += $"    {task.Completed:N0} / {task.Total:N0}";
        if (status.Text != text)
        {
            status.Text = text;
            ToolTip.SetTip(status, text);
        }
        cancel.Content = model.GameRunning ? T("停止游戏", "Stop game") : T("取消", "Cancel");
        cancel.IsVisible = model.Busy;
        statusBar.Width = model.Busy ? 248 : double.NaN;
        Avalonia.Automation.AutomationProperties.SetName(progress, T("下载进度", "Download progress"));
        progress.IsVisible = model.Busy && !model.GameRunning;
        progress.IsIndeterminate = task is not { Total: > 0 };
        progress.Maximum = Math.Max(task?.Total ?? 0, 1);
        progress.Value = Math.Clamp(task?.Completed ?? 0, 0, progress.Maximum);
        ShowStatus(model.Busy || message is not null && !statusExpired);
        if (model.Busy || message is null || statusExpired || statusExpiry is not null) return;
        statusExpiry = DispatcherTimer.RunOnce(() =>
        {
            statusExpiry = null;
            statusExpired = true;
            ShowStatus(false);
        }, TimeSpan.FromSeconds(5));
    }

    private void ShowStatus(bool show)
    {
        if (statusShown == show) return;
        statusShown = show;
        statusHide?.Dispose();
        statusBar.IsHitTestVisible = show;
        if (show) statusBar.IsVisible = true;
        statusBar.Opacity = show ? 1 : 0;
        if (!show)
            statusHide = DispatcherTimer.RunOnce(() => statusBar.IsVisible = false, TimeSpan.FromMilliseconds(190));
    }
}
