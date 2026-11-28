using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private const int AvatarTileSize = 98;
    private const int DockSideMargin = 24;
    private const int DockBottomMargin = 22;
    private const int DockRowGap = 9;
    private const int VersionTileHeight = 38;

    private void Home()
    {
        var instance = model.CurrentInstance;
        var launchLabel = instance is null ? T("浏览游戏版本", "Browse versions")
            : !instance.Installed && instance.LocalVersion is not null ? T("修复本地版本", "Repair local version")
            : !instance.Installed ? T("安装版本", "Install version")
            : model.CurrentAccount is null ? T("选择账户", "Choose account")
            : T("开始游戏", "Play");
        var dragged = false;
        Action? confirmAvatarClick = null;
        var avatar = Button(launchLabel, () =>
        {
            if (dragged || model.Busy) return Task.CompletedTask;
            confirmAvatarClick?.Invoke();
            return LaunchFromHome(instance);
        });
        var face = new Image { Source = portrait, Width = 64, Height = 64 };
        RenderOptions.SetBitmapInterpolationMode(face, BitmapInterpolationMode.None);
        var faceEffect = new DropShadowEffect { OffsetX = 0, OffsetY = 0, BlurRadius = 8, Opacity = .9 };
        avatar.Content = face;
        avatar.HorizontalContentAlignment = HorizontalAlignment.Center;
        avatar.VerticalContentAlignment = VerticalAlignment.Center;
        var avatarHighlight = new Border { Background = palette.PageHighlight, CornerRadius = new(8) };
        var avatarBase = HomeTile(avatar, separateButton: true, usesFrameTint: false);
        var avatarTile = new Grid { Background = Brushes.Transparent, Children = { avatarBase, avatarHighlight, avatar } };
        avatarTile.PointerEntered += (_, args) =>
        {
            if (args.Pointer.Type == PointerType.Mouse) UpdateFaceEffect();
        };
        avatarTile.PointerExited += (_, args) =>
        {
            if (args.Pointer.Type == PointerType.Mouse) face.Effect = null;
        };
        face.LayoutUpdated += (_, _) =>
        {
            if (face.Effect is not null) UpdateFaceEffect();
        };
        FollowButtonHighlight(avatar, avatarHighlight);
        Avalonia.Automation.AutomationProperties.SetName(avatar, launchLabel);
        var (avatarFeedback, confirmClick) = AddLaunchFeedback(avatar, emphasizeClick: true);
        confirmAvatarClick = confirmClick;

        var launch = MotionButton(launchLabel, () => LaunchFromHome(instance));
        launch.MinHeight = 30;
        launch.Padding = new(0);
        var launchText = Label(launchLabel, 14, FontWeight.SemiBold);
        launch.Content = Inline(8, new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L0,10 8,5 Z"), Width = 8, Height = 10, Fill = palette.IconInk
        }, launchText);
        launch.CornerRadius = new(5);
        AddLaunchFeedback(launch);
        var instruction = Label(T("长按左滑切换账号", "Hold and drag left to switch accounts"), 11);
        var hint = new SlidingPanel(revealToLeft: true, interactive: true, duration: 210)
        {
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 174, Child = MotionSurface(Stack(3, launch, AcrylicRule(palette.PageFrame), instruction),
                new(8, 0, 0, 8), new(11, 3, 12, 5), ThemeLayer.Page, usesFrameTint: false)
        };
        var accounts = new SlidingPanel(revealToLeft: true, interactive: true, duration: 220, closeDuration: 165)
        {
            Width = 245, Height = AvatarTileSize, HorizontalAlignment = HorizontalAlignment.Right
        };
        JoinHomeTile(avatarBase, accounts, avatarHighlight);

        var dock = new Grid
        {
            ColumnDefinitions = new($"*,{AvatarTileSize}"), RowDefinitions = new($"{AvatarTileSize},{VersionTileHeight}"),
            RowSpacing = DockRowGap, Margin = new(DockSideMargin, 0, DockSideMargin, DockBottomMargin),
            VerticalAlignment = VerticalAlignment.Bottom
        };
        Place(dock, hint, 0, 0);
        Place(dock, accounts, 0, 0);
        Place(dock, avatarTile, 0, 1);
        var versionPanel = new SlidingPanel(revealToLeft: true, interactive: true, duration: 225, closeDuration: 165)
        {
            Height = VersionTileHeight
        };
        var versionPicker = HomeVersionPicker(instance, versionPanel);
        var versionTile = HomeTile(versionPicker, new(10, 0));
        JoinHomeTile(versionTile, versionPanel);
        Place(dock, versionPanel, 1, 0);
        Place(dock, versionTile, 1, 1);
        home.Children.Add(dock);

        IDisposable? pendingHint = null;
        updateHomeActivity = () =>
        {
            var busy = model.Busy;
            avatar.IsEnabled = launch.IsEnabled = versionPicker.IsEnabled = !busy;
            launchText.Text = !busy ? launchLabel
                : instance?.Installed == true ? T("正在启动…", "Starting…") : T("正在处理…", "Working…");
            if (!busy) return;
            accounts.Show(false);
            versionPanel.Show(false);
        };
        updateHomeActivity();
        avatar.PointerEntered += (_, _) =>
        {
            pendingHint?.Dispose();
            pendingHint = DispatcherTimer.RunOnce(() =>
            {
                if (avatar.IsAttachedToVisualTree() && avatar.IsPointerOver) ShowHint();
            }, TimeSpan.FromMilliseconds(95));
        };
        avatar.GotFocus += (_, _) => ShowHint();
        avatar.LostFocus += (_, _) => RetractHintWhenUnhovered();
        avatar.PointerExited += (_, _) => RetractHintWhenUnhovered();
        hint.PointerExited += (_, _) => RetractHintWhenUnhovered();
        avatar.ContextRequested += (_, args) =>
        {
            var actions = Stack(0, MotionButton(T("切换账户", "Switch account"), () =>
            {
                Navigate(Section.Accounts);
                return Task.CompletedTask;
            }));
            actions.VerticalAlignment = VerticalAlignment.Center;
            ShowAccountPanel(MotionSurface(actions, new(8, 0, 0, 8), new(8, 6, 5, 6)));
            args.Handled = true;
        };

        IPointer? pressedPointer = null;
        Point pressOrigin = default;
        avatar.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (args.Pointer.Type != PointerType.Mouse ||
                args.GetCurrentPoint(avatar).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            dragged = false;
            pressOrigin = args.GetPosition(dock);
            pressedPointer = args.Pointer;
        }, RoutingStrategies.Tunnel);
        avatar.AddHandler(PointerMovedEvent, (_, args) =>
        {
            if (args.Pointer != pressedPointer || dragged || !args.GetCurrentPoint(avatar).Properties.IsLeftButtonPressed) return;
            var delta = pressOrigin - args.GetPosition(dock);
            if (delta.X < 16 || delta.X <= Math.Abs(delta.Y)) return;
            dragged = true;
            avatarFeedback(false);
            ShowAccountPanel(AccountMethods(accounts, () => accounts.Show(false)));
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        avatar.AddHandler(PointerReleasedEvent, (_, args) =>
        {
            if (args.Pointer != pressedPointer) return;
            pressedPointer = null;
            Dispatcher.UIThread.Post(() => dragged = false);
        }, RoutingStrategies.Tunnel);
        avatar.PointerCaptureLost += (_, _) => pressedPointer = null;
        avatar.KeyDown += (_, args) =>
        {
            dragged = false;
            if (args.Key != Key.Left) return;
            ShowAccountPanel(AccountMethods(accounts, () => accounts.Show(false)));
            args.Handled = true;
        };

        versionPicker.Click += (_, _) =>
        {
            hint.Show(false);
            accounts.Show(false);
            versionPanel.Show(!versionPanel.IsOpen);
        };
        dismissHomePanels = source =>
        {
            if (source is not null && dock.IsVisualAncestorOf(source)) return;
            hint.Show(false);
            accounts.Show(false);
            versionPanel.Show(false);
        };

        void UpdateFaceEffect()
        {
            var bounds = new Rect(avatarTile.TranslatePoint(default, WallpaperHost) ?? default, avatarTile.Bounds.Size);
            faceEffect.Color = palette.AvatarShadowColor ?? AutomaticAvatarShadow(bounds);
            face.Effect = faceEffect;
        }

        void ShowHint() => hint.Show(avatar.IsEnabled && !accounts.IsOpen && !versionPanel.IsOpen);

        void RetractHintWhenUnhovered()
        {
            pendingHint?.Dispose();
            pendingHint = DispatcherTimer.RunOnce(() =>
            {
                if (avatar.IsAttachedToVisualTree() && !avatar.IsPointerOver && !hint.IsPointerOver) hint.Show(false);
            }, TimeSpan.FromMilliseconds(85));
        }

        void ShowAccountPanel(Control content)
        {
            pendingHint?.Dispose();
            hint.Show(false, animate: false);
            versionPanel.Show(false);
            accounts.Child = content;
            accounts.Show(true);
        }
    }

    private (Action<bool> SetPressed, Action ConfirmClick) AddLaunchFeedback(Button button, bool emphasizeClick = false)
    {
        var content = (Control)button.Content!;
        var scale = new ScaleTransform(1, 1);
        var scaleX = new DoubleTransition { Property = ScaleTransform.ScaleXProperty, Easing = new CubicEaseOut() };
        var scaleY = new DoubleTransition { Property = ScaleTransform.ScaleYProperty, Easing = new CubicEaseOut() };
        scale.Transitions = new Transitions { scaleX, scaleY };
        content.RenderTransform = scale;
        var opacity = new DoubleTransition { Property = OpacityProperty, Easing = new CubicEaseOut() };
        if (emphasizeClick) content.Transitions = new Transitions { opacity };
        IDisposable? clickHold = null;
        button.DetachedFromVisualTree += (_, _) =>
        {
            clickHold?.Dispose();
            clickHold = null;
            Update(false);
        };
        button.PropertyChanged += (_, args) =>
        {
            if (args.Property == Avalonia.Controls.Button.IsPressedProperty || args.Property == IsEffectivelyEnabledProperty ||
                args.Property == IsPointerOverProperty || args.Property == IsFocusedProperty)
                Update(button.IsPressed && button.IsPointerOver);
        };
        button.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Space && button.IsEffectivelyEnabled) Update(true);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        button.AddHandler(KeyUpEvent, (_, args) =>
        {
            if (args.Key == Key.Space) Update(false);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        return (Update, ConfirmClick);

        void ConfirmClick()
        {
            clickHold?.Dispose();
            clickHold = DispatcherTimer.RunOnce(() =>
            {
                clickHold = null;
                Update(false);
            }, TimeSpan.FromMilliseconds(65));
            Update(true);
        }

        void Update(bool pressed)
        {
            var enabled = button.IsEffectivelyEnabled;
            var down = clickHold is not null || enabled && pressed;
            var duration = TimeSpan.FromMilliseconds(down ? emphasizeClick ? 45 : 65 : emphasizeClick ? 145 : 95);
            scaleX.Duration = scaleY.Duration = duration;
            scale.ScaleX = scale.ScaleY = down ? emphasizeClick ? .86 : .955 : 1;
            if (emphasizeClick)
            {
                opacity.Duration = duration;
                content.Opacity = down ? .80 : 1;
            }
            else
                button.Background = !enabled ? Brushes.Transparent : down ? palette.PageFrame
                    : button.IsPointerOver || button.IsFocused ? palette.PageHighlight : Brushes.Transparent;
        }
    }

    private Button HomeVersionPicker(InstanceConfig? instance, SlidingPanel panel)
    {
        var label = Label((instance?.LocalVersion is not null ? instance.Name : instance?.GameVersion) ??
            T("选择版本", "Versions"), 13, FontWeight.SemiBold);
        label.TextWrapping = TextWrapping.NoWrap;
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        var arrow = new RotateTransform();
        arrow.Transitions = new Transitions { new DoubleTransition { Property = RotateTransform.AngleProperty,
            Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() } };
        var chevron = Icon("chevron-left", 13);
        chevron.RenderTransform = arrow;
        var picker = new Button { Content = Bar(label, chevron), IsEnabled = !model.Busy };
        picker.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Avalonia.Automation.AutomationProperties.SetName(picker, T("选择版本", "Select version"));
        if (instance is not null) ToolTip.SetTip(picker, instance.Name);
        panel.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsHitTestVisibleProperty) arrow.Angle = panel.IsOpen ? 180 : 0;
        };

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var available = model.Versions.ToArray();
        var sharedVersions = available.GroupBy(version => version.GameVersion)
            .Where(group => group.Skip(1).Any()).Select(group => group.Key).ToHashSet();
        foreach (var version in available)
        {
            if (version.Id == instance?.Id) continue;
            var title = Label(version.LocalVersion is not null || sharedVersions.Contains(version.GameVersion) ? version.Name : version.GameVersion, 13, FontWeight.SemiBold);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var option = MotionButton(version.Name, async () =>
            {
                panel.Show(false);
                picker.IsEnabled = false;
                try
                {
                    await Task.Delay(panel.ClosingDuration);
                    if (home.IsVisualAncestorOf(panel) && !model.Busy) model.SelectInstance(version.Id);
                }
                finally { picker.IsEnabled = !model.Busy; }
            });
            option.Content = title;
            option.MinWidth = 74;
            option.MaxWidth = 160;
            option.HorizontalContentAlignment = HorizontalAlignment.Center;
            ToolTip.SetTip(option, $"{version.Name}\n{Describe(version)}");
            HighlightOnHover(option);
            options.Children.Add(option);
        }
        if (options.Children.Count == 0)
        {
            var browse = instance is null;
            options.Children.Add(MotionButton(browse ? T("下载版本", "Download versions") : T("管理版本", "Manage versions"),
                () => { Navigate(browse ? Section.Downloads : Section.Instances); return Task.CompletedTask; }));
        }
        var versions = new SmoothScrollViewer(horizontal: true, step: 72) { Content = options, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        panel.Child = MotionSurface(versions, new(8, 0, 0, 8), new(5, 2));
        return picker;
    }

    private Control AccountMethods(SlidingPanel panel, Action close)
    {
        var first = T("正版", "Microsoft");
        var second = T("离线", "Offline");
        var unavailable = T("第三方登录", "Third-party sign-in");
        var thirdParty = MethodRow(unavailable, () => Task.CompletedTask, enabled: false);
        var methods = Stack(0, Method(first, AccountKind.Microsoft, Microsoft), AcrylicRule(),
            Method(second, AccountKind.Offline, AddOffline), AcrylicRule(), thirdParty);
        return MotionSurface(AcrylicScroll(methods), new(8, 0, 0, 8), new(8, 6, 5, 6), usesFrameTint: false);

        Button MethodRow(string name, Func<Task> action, bool enabled = true)
        {
            var button = MotionButton(name, action);
            button.IsEnabled &= enabled;
            var arrow = Icon("chevron-left", 11);
            arrow.RenderTransform = new RotateTransform(180);
            button.Content = Bar(Label(name, 13), arrow);
            button.Height = 41;
            HighlightOnHover(button);
            return button;
        }

        Button Method(string name, AccountKind kind, Func<Task> add) => MethodRow(name, () =>
        {
            var choices = AccountChoices(name, kind, add, panel, close);
            panel.Child = choices;
            SlidingPanel.FadeIn(choices, 130);
            return Task.CompletedTask;
        });
    }

    private Control AccountChoices(string method, AccountKind kind, Func<Task> add, SlidingPanel panel, Action close)
    {
        const int rowHeight = 35;
        var profiles = model.State.Accounts.Where(account => account.Kind == kind).ToArray();
        var rows = new StackPanel();
        foreach (var profile in profiles)
        {
            var title = Label(profile.Name, 13, FontWeight.SemiBold);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var option = MotionButton(profile.Name, async () =>
            {
                close();
                await Task.Delay(panel.ClosingDuration);
                if (home.IsVisualAncestorOf(panel) && !model.Busy) model.SelectAccount(profile.Id);
            });
            option.Content = profile.Id == model.CurrentAccount?.Id ? Bar(title, Icon("check", 12)) : title;
            option.Height = rowHeight;
            option.CornerRadius = new(5);
            HighlightOnHover(option, palette.Highlight);
            rows.Children.Add(option);
        }
        if (profiles.Length == 0)
            rows.Children.Add(new Border { Height = rowHeight, Padding = new(7),
                Child = Label(T("暂无账号", "No accounts"), 13) });
        var accountScroll = AcrylicScroll(rows, rowHeight);
        accountScroll.Height = rowHeight;
        var initialIndex = Math.Max(0, Array.FindIndex(profiles, profile => profile.Id == model.CurrentAccount?.Id));
        accountScroll.Loaded += (_, _) => accountScroll.Offset = new Vector(0, initialIndex * rowHeight);
        var back = MotionButton(T("返回登录方式", "Back to sign-in methods"), () =>
        {
            var methods = AccountMethods(panel, close);
            panel.Child = methods;
            SlidingPanel.FadeIn(methods, 130);
            return Task.CompletedTask;
        });
        back.Content = Inline(3, Icon("chevron-left", 10), Label(method, 11));
        back.MinHeight = 21;
        back.Padding = new(0);
        var addButton = MotionButton(T("添加新帐号", "Add account"), async () => { close(); await add(); });
        addButton.Content = Inline(4, Icon("plus", 10), Label(T("添加新帐号", "Add account"), 11));
        addButton.MinHeight = 22;
        addButton.Padding = new(2, 0);
        return MotionSurface(Stack(1, back, AcrylicRule(), accountScroll, AcrylicRule(), addButton),
            new(8, 0, 0, 8), new(8, 5, 5, 4), usesFrameTint: false);
    }

    private Button MotionButton(string title, Func<Task> action)
    {
        var button = Button(title, action);
        button.Template = AcrylicSurface.ButtonTemplate;
        button.Background = Brushes.Transparent;
        button.Foreground = palette.ButtonInk;
        button.Padding = new(7, 0);
        button.MinHeight = 32;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.Cursor = new Cursor(StandardCursorType.Hand);
        Avalonia.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    private Control MotionSurface(Control child, CornerRadius corners, Thickness padding,
        ThemeLayer layer = ThemeLayer.Secondary, bool usesFrameTint = true)
    {
        var surface = new AcrylicSurface(palette, child, layer, padding, usesFrameTint);
        surface.SetFrame(corners, corners.TopLeft == 0 ? new(0, 1, 1, 1) : new(1, 1, 0, 1));
        return surface;
    }

    private static void FollowButtonHighlight(Button button, Control highlight, bool selected = false)
    {
        highlight.IsHitTestVisible = false;
        highlight.Opacity = selected ? 1 : 0;
        highlight.Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(100), Easing = new CubicEaseOut()
            }
        };
        button.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsPointerOverProperty || args.Property == IsFocusedProperty ||
                args.Property == IsEffectivelyEnabledProperty)
            {
                var active = selected || button.IsEffectivelyEnabled && (button.IsPointerOver || button.IsFocused);
                highlight.Opacity = active ? 1 : 0;
            }
        };
    }

    private AcrylicSurface HomeTile(Button button, Thickness padding = default, bool separateButton = false,
        bool usesFrameTint = true)
    {
        button.Template = AcrylicSurface.ButtonTemplate;
        button.Background = Brushes.Transparent;
        button.Padding = padding;
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.VerticalAlignment = VerticalAlignment.Stretch;
        button.Cursor = new Cursor(StandardCursorType.Hand);
        var surface = new AcrylicSurface(palette, separateButton ? null : button, ThemeLayer.Page,
            usesFrameTint: usesFrameTint)
        {
            IsHitTestVisible = !separateButton
        };
        surface.SetFrame(new(8), new(1));
        return surface;
    }

    private static void JoinHomeTile(AcrylicSurface tile, SlidingPanel panel, Border? highlight = null)
    {
        panel.PropertyChanged += (_, args) =>
        {
            if (args.Property != IsVisibleProperty) return;
            CornerRadius corners = panel.IsVisible ? new(0, 8, 8, 0) : new(8);
            Thickness thickness = panel.IsVisible ? new(0, 1, 1, 1) : new(1);
            tile.SetFrame(corners, thickness);
            if (highlight is not null) highlight.CornerRadius = corners;
        };
    }

    private Border AcrylicRule(IBrush? brush = null) => new() { Height = 1, Background = brush ?? palette.Divider };

    private void HighlightOnHover(Button button, IBrush? background = null)
    {
        button.Background = background ?? Brushes.Transparent;
        button.PointerEntered += (_, _) =>
        {
            if (button.IsEnabled) button.Background = palette.Highlight;
        };
        button.PointerExited += (_, _) => button.Background = background ?? Brushes.Transparent;
    }

    private ScrollViewer AcrylicScroll(Control content, int? rowHeight = null)
    {
        var scroll = new SmoothScrollViewer(step: rowHeight ?? 42, snapToStep: rowHeight.HasValue)
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var thumb = palette.Accent;
        scroll.Resources["ScrollBarThumbBackgroundColor"] = thumb;
        scroll.Resources["ScrollBarPanningThumbBackgroundColor"] = thumb;
        scroll.Resources["ScrollBarThumbFillPointerOver"] = Blue;
        scroll.Resources["ScrollBarThumbFillPressed"] = Pale;
        scroll.Resources["ScrollBarTrackFill"] = palette.Divider;
        scroll.Resources["ScrollBarTrackFillPointerOver"] = palette.Divider;
        return scroll;
    }

    private async Task LaunchFromHome(InstanceConfig? instance)
    {
        if (instance is null) Navigate(Section.Downloads);
        else if (!instance.Installed) await model.InstallAsync(instance);
        else if (model.CurrentAccount is { } account) await model.LaunchAsync(instance, account);
        else Navigate(Section.Accounts);
    }

    private async void ShowGameLog()
    {
        if (logView is not null) return;
        var actions = Row();
        var path = model.LastGameLog;
        if (path is null && Directory.Exists(model.Paths.Logs))
            path = new DirectoryInfo(model.Paths.Logs).EnumerateFiles("game-*.log").MaxBy(file => file.CreationTimeUtc)?.FullName;
        if (path is not null)
        {
            actions.Children.Add(Button(T("完整日志", "Full log"), () => Open(path), available: true));
            if (model.LastLaunch?.CrashReport is { } crash)
                actions.Children.Add(Button(T("崩溃报告", "Crash report"), () => Open(crash), available: true));
        }
        logView = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 260, FontSize = 12,
            TextWrapping = TextWrapping.Wrap, PlaceholderText = T("暂无运行日志", "No game log yet") };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => RefreshLog();
        var dialog = new Window { Title = T("运行日志", "Game log"), Width = 620, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new Border { Padding = new(18), Child = Stack(8, logView, actions) } };
        try
        {
            RefreshLog();
            if (path is not null) timer.Start();
            await dialog.ShowDialog(this);
        }
        catch (Exception error) { model.Report(error); }
        finally { timer.Stop(); logView = null; }

        void RefreshLog()
        {
            if (path is null || logView is not { } view) return;
            try
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                input.Seek(Math.Max(0, input.Length - 128 * 1024), SeekOrigin.Begin);
                using var reader = new StreamReader(input);
                if (input.Position > 0) reader.ReadLine();
                var text = string.Join(Environment.NewLine, reader.ReadToEnd().Split('\n').TakeLast(180));
                if (view.Text == text) return;
                view.Text = text;
                view.CaretIndex = text.Length;
            }
            catch (IOException) { }
        }
    }
}
