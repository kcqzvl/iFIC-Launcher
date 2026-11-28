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
    private const int StatusFadeMilliseconds = 160;
    private const double StatusHeaderProtectionHeight = HeaderHeight - 12;
    private const double StatusHeaderClearance = 5;
    private const double StatusWindowButtonsSpace = HeaderHorizontalPadding + 3 * 32 + StatusHeaderClearance;

    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock cancelStatusText = new();
    private readonly ProgressBar progress = new()
    {
        Height = 4, MinHeight = 4, Margin = new(14, 0, 14, 3), CornerRadius = new(2),
        IsHitTestVisible = false, IsVisible = false
    };
    private readonly Button cancel = new();
    private readonly Cursor statusDragCursor = new(StandardCursorType.SizeAll);
    private AcrylicSurface statusBar = null!;
    private IPointer? statusDragPointer;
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
        cancel.Background = palette.FrameFill;
        cancel.Foreground = palette.ButtonInk;
        cancelStatusText.Foreground = palette.ButtonInk;
        cancel.Content = cancelStatusText;
        status.Foreground = palette.ButtonInk;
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
            Transitions = new Transitions { new DoubleTransition
            {
                Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(StatusFadeMilliseconds), Easing = new QuadraticEaseOut()
            } }
        };
        statusBar.SetFrame(new(8), new(1));
        var positionTransform = new TranslateTransform();
        statusBar.RenderTransform = positionTransform;
        overlay.Children.Add(statusBar);
        Point? movedTo = null;
        Point previousPointer = default;
        bool dragStarted = false;
        overlay.SizeChanged += (_, _) => Position();
        statusBar.SizeChanged += (_, _) => Position();
        context.SizeChanged += (_, _) => Position();
        statusBar.PointerPressed += (_, args) =>
        {
            if (!Settings.StatusPopupDraggable || statusDragPointer is not null ||
                !args.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed ||
                args.Source is Visual source && (source == cancel || cancel.IsVisualAncestorOf(source))) return;
            statusDragPointer = args.Pointer;
            dragStarted = false;
            previousPointer = args.GetPosition(overlay);
            statusDragPointer.Capture(statusBar);
            args.Handled = true;
        };
        statusBar.PointerMoved += (_, args) =>
        {
            if (args.Pointer != statusDragPointer || !Settings.StatusPopupDraggable) return;
            var pointer = args.GetPosition(overlay);
            var delta = pointer - previousPointer;
            if (!dragStarted && Math.Abs(delta.X) < 3 && Math.Abs(delta.Y) < 3) return;
            dragStarted = true;
            previousPointer = pointer;
            var current = new Point(positionTransform.X, positionTransform.Y);
            var position = SlideStatusPopup(current, StayInWindow(current + delta), TitleSpace(), WindowButtonsLimit());
            movedTo = position;
            SetPosition(position);
        };
        statusBar.PointerReleased += (_, args) =>
        {
            if (args.Pointer == statusDragPointer) statusDragPointer.Capture(null);
        };
        statusBar.PointerCaptureLost += (_, _) => statusDragPointer = null;
        return overlay;

        Point StayInWindow(Point point)
        {
            var maxY = Math.Max(StatusMargin, overlay.Bounds.Height - statusBar.Bounds.Height - StatusMargin);
            var minX = SidebarWidth + StatusMargin;
            var maxX = Math.Max(minX, overlay.Bounds.Width - statusBar.Bounds.Width - StatusMargin);
            return new Point(Math.Clamp(point.X, minX, maxX), Math.Clamp(point.Y, StatusMargin, maxY));
        }

        double TitleSpace() =>
            (context.TranslatePoint(new Point(context.Bounds.Width, 0), overlay)?.X
                ?? SidebarWidth + HeaderHorizontalPadding) + StatusHeaderClearance;

        double WindowButtonsLimit() => overlay.Bounds.Width - StatusWindowButtonsSpace - statusBar.Bounds.Width;

        void Position()
        {
            var leftLimit = TitleSpace();
            var rightLimit = WindowButtonsLimit();
            var defaultLeft = (SidebarWidth + overlay.Bounds.Width - statusBar.Bounds.Width) / 2;
            var position = StayInWindow(movedTo ?? new Point(defaultLeft,
                (HeaderHeight - statusBar.Bounds.Height) / 2));
            if (position.Y < StatusHeaderProtectionHeight)
            {
                position = leftLimit <= rightLimit
                    ? new Point(Math.Clamp(position.X, leftLimit, rightLimit), position.Y)
                    : StayInWindow(position.WithY(StatusHeaderProtectionHeight));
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

    private static Point SlideStatusPopup(Point from, Point to, double left, double right)
    {
        var movement = to - from;
        // Above the bottom of the header, the popup only fits in the gap between these two limits.
        if (from.Y >= StatusHeaderProtectionHeight && to.Y < StatusHeaderProtectionHeight)
        {
            var crossing = from.X + movement.X * ((StatusHeaderProtectionHeight - from.Y) / movement.Y);
            if (crossing < left || crossing > right ||
                crossing == left && movement.X < 0 || crossing == right && movement.X > 0)
                return to.WithY(StatusHeaderProtectionHeight);
        }

        if (to.X < left && movement.X < 0 && from.X >= left && YAt(left) < StatusHeaderProtectionHeight)
            return to.WithX(left);
        if (to.X > right && movement.X > 0 && from.X <= right && YAt(right) < StatusHeaderProtectionHeight)
            return to.WithX(right);
        return to;

        double YAt(double x) => from.Y + movement.Y * ((x - from.X) / movement.X);
    }

    private void UpdateStatus(bool newMessage = false)
    {
        statusBar.Cursor = Settings.StatusPopupDraggable ? statusDragCursor : null;
        if (!Settings.StatusPopupDraggable) statusDragPointer?.Capture(null);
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
        var text = message ?? (task?.Message switch
        {
            "Launch" => T("正在启动游戏…", "Starting game…"),
            "Microsoft browser" => T("等待浏览器授权…", "Waiting for browser authorization…"),
            "Microsoft device" => T("等待设备码授权…", "Waiting for device code authorization…"),
            "Java" => T("Java 运行时", "Java runtime"), "Loader" => T("安装加载器", "Installing loader"),
            "Game files" => T("游戏文件", "Game files"), "Verify files" => T("验证游戏文件", "Verifying game files"),
            "Modrinth" => T("Modrinth 资源", "Modrinth resources"), _ => T("正在处理", "Working")
        });
        if (message is null && task is { Total: > 0 })
            text += string.Create(model.Language.Culture, $"    {task.Completed:N0} / {task.Total:N0}");
        if (status.Text != text)
        {
            status.Text = text;
            ToolTip.SetTip(status, text);
        }
        cancelStatusText.Text = T("取消", "Cancel");
        Avalonia.Automation.AutomationProperties.SetName(cancel, cancelStatusText.Text);
        cancel.IsVisible = model.Busy;
        statusBar.Width = model.Busy ? 248 : double.NaN;
        Avalonia.Automation.AutomationProperties.SetName(progress, T("下载进度", "Download progress"));
        progress.IsVisible = model.Busy;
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
        if (!show) statusDragPointer?.Capture(null);
        statusBar.IsHitTestVisible = show;
        if (show) statusBar.IsVisible = true;
        statusBar.Opacity = show ? 1 : 0;
        if (!show)
            statusHide = DispatcherTimer.RunOnce(() => statusBar.IsVisible = false, TimeSpan.FromMilliseconds(StatusFadeMilliseconds + 16));
    }
}
