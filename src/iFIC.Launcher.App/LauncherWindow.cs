using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow : Window
{
    private const int SidebarWidth = 66;
    private const int HeaderHeight = 62;
    private const int HeaderHorizontalPadding = 16;
    private const int NavigationTop = HeaderHeight + 8;
    private const int MaxLauncherTitleLength = 25;
    private const int PageTransitionMilliseconds = 200;
    private const string DefaultLauncherTitle = "Minecraft Launcher";
    private readonly LauncherViewModel model;
    private readonly StackPanel navigation = new() { Spacing = 6 };
    private readonly StackPanel navigationHints = new() { Spacing = 6, Margin = new(0, NavigationTop, 0, 0), IsHitTestVisible = false };
    private StackPanel page = null!;
    private SmoothScrollViewer scroll = null!;
    private Grid home = null!;
    private readonly TransitioningContentControl pageHost = new()
    {
        ClipToBounds = true,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly Bitmap portrait;
    private readonly Bitmap pastelBrandIcon;
    private readonly Bitmap rainbowBrandIcon;
    private readonly Bitmap whiteBrandIcon;
    private readonly BrandIconImage brand = BrandImage(32);
    private readonly TextBlock context = new();
    private readonly Action updateWindowButtonLabels;
    private readonly AcrylicSurface sidebar;
    private readonly AcrylicSurface pageBackground;
    private TextBox? logView;
    private Section section;
    private GameVersion[] versions = [];
    private bool refreshQueued;
    private Action<Visual?>? dismissHomePanels;
    private Action? updateHomeActivity;

    internal Grid WallpaperHost { get; }
    internal Bitmap BlurredWallpaper { get; private set; }
    internal LauncherPalette CurrentPalette => palette;

    private enum Section { Home, Instances, VersionDetails, Downloads, Extensions, Accounts, Settings }

    private IBrush Blue => palette.AccentBrush;
    private static readonly IBrush Pale = Brush.Parse("#F0F2FF");

    internal LauncherWindow(LauncherViewModel model)
    {
        this.model = model;
        DataContext = model;
        WindowDecorations = WindowDecorations.None;
        Width = 1120;
        Height = 630;
        MinWidth = 960;
        MinHeight = 630;

        wallpaper = LoadWallpaper(Settings.WallpaperPath);
        BlurredWallpaper = CreateWallpaperSample();
        ApplyTheme(Settings);
        portrait = Bitmap("hanaei-avatar.png");
        var layout = new Grid { ColumnDefinitions = new($"{SidebarWidth},*"), RowDefinitions = new($"{HeaderHeight},*,Auto"),
            Background = new ImageBrush(wallpaper) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Bottom } };
        WallpaperHost = layout;
        BackdropChanged += RefreshProgressColors;
        layout.SizeChanged += (_, _) =>
        {
            RefreshControlColors();
            BackdropChanged?.Invoke();
        };
        progress.SizeChanged += (_, _) => RefreshProgressColors();
        progress.EffectiveViewportChanged += (_, _) => RefreshProgressColors();
        pageBackground = new AcrylicSurface(palette, null, ThemeLayer.Background, usesFrameTint: false)
            { IsHitTestVisible = false, Opacity = 0 };
        Grid.SetRowSpan(pageBackground, 3);
        Place(layout, pageBackground, 0, 1);
        var divider = new Border
        {
            Height = 2, Margin = new(13, 0, 13, 6),
            RenderTransform = new TranslateTransform(0, -4), Background = palette.SidebarDivider
        };
        pastelBrandIcon = Bitmap("ific-launcher.png");
        rainbowBrandIcon = Bitmap("ific-launcher-rainbow.png");
        whiteBrandIcon = Bitmap("ific-launcher-white.png");
        var startupBrand = BrandBitmap(Settings.BrandIcon);
        base.Icon = new WindowIcon(startupBrand);
        if (Application.Current is { } app) app.Resources["LauncherWindowIcon"] = base.Icon;
        brand.Source = startupBrand;
        sidebar = new AcrylicSurface(palette, Stack(0,
            new Border { Height = HeaderHeight, Child = brand }, divider, navigation), ThemeLayer.Page, usesFrameTint: false);
        sidebar.SetFrame(new(0), new(0, 0, 1, 0));
        Grid.SetRowSpan(sidebar, 3);
        Place(layout, sidebar, 0, 0);
        var headerContent = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        Place(headerContent, context, 0, 0);
        var windowButtons = WindowButtons(out updateWindowButtonLabels);
        Place(headerContent, windowButtons, 0, 1);
        var header = new Border
        {
            Padding = new(HeaderHorizontalPadding, 0),
            Background = Brushes.Transparent,
            Child = headerContent
        };
        header.PointerPressed += (_, args) =>
        {
            if (args.Handled || !args.GetCurrentPoint(header).Properties.IsLeftButtonPressed ||
                args.GetPosition(windowButtons).X >= 0) return;
            if (args.ClickCount == 2) ToggleMaximize();
            else BeginMoveDrag(args);
            args.Handled = true;
        };
        context.VerticalAlignment = VerticalAlignment.Center;
        context.HorizontalAlignment = HorizontalAlignment.Left;
        context.Foreground = palette.ButtonInk;
        context.FontSize = 16;
        context.FontWeight = FontWeight.SemiBold;
        context.MaxLines = 1;
        context.TextTrimming = TextTrimming.CharacterEllipsis;
        var titleOffset = new TranslateTransform();
        context.RenderTransform = titleOffset;
        context.LayoutUpdated += (_, _) =>
        {
            var line = context.TextLayout.TextLines[0];
            // Center the visible glyphs in the same header row as the two sets of icons.
            var inkCenter = line.Height + line.OverhangAfter - line.Extent / 2;
            titleOffset.Y = line.Extent > 0 && double.IsFinite(inkCenter)
                ? context.Bounds.Height / 2 - inkCenter : 0;
        };
        Place(layout, header, 0, 1);
        // Extend the draggable strip over the brand area while keeping the title and
        // the three window buttons as unobstructed hit targets.
        layout.PointerPressed += (_, args) =>
        {
            if (args.Handled || !args.GetCurrentPoint(layout).Properties.IsLeftButtonPressed)
                return;
            var point = args.GetPosition(layout);
            if (point.Y < 6 || point.Y >= HeaderHeight || point.X >= SidebarWidth)
                return;
            if (args.ClickCount == 2) ToggleMaximize();
            else BeginMoveDrag(args);
            args.Handled = true;
        };
        Place(layout, pageHost, 1, 1);
        Place(layout, progress, 2, 1);
        var statusOverlay = CreateStatusOverlay();
        Grid.SetRowSpan(statusOverlay, 2);
        Grid.SetColumnSpan(statusOverlay, 2);
        Place(layout, statusOverlay, 0, 0);
        Grid.SetRowSpan(navigationHints, 2);
        navigationHints.ZIndex = 2;
        Place(layout, navigationHints, 0, 1);
        AddResizeEdges(layout);
        Content = layout;
        AddHandler(PointerPressedEvent, (_, args) => dismissHomePanels?.Invoke(args.Source as Visual), RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Escape) dismissHomePanels?.Invoke(null);
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) =>
        {
            updateDownloadPage = null;
            versionRefresh?.Cancel();
            previewRefresh?.Dispose();
            statusExpiry?.Dispose();
            statusHide?.Dispose();
            statusUpdate?.Dispose();
            model.PropertyChanged -= ModelChanged;
            DisposeGrayscaleSamples();
            DisposeBlurSamples();
            wallpaper.Dispose();
            BlurredWallpaper.Dispose();
            portrait.Dispose();
            pastelBrandIcon.Dispose();
            rainbowBrandIcon.Dispose();
            whiteBrandIcon.Dispose();
        };
        model.PropertyChanged += ModelChanged;
        Closing += (_, e) =>
        {
            if (!model.Busy) return;
            e.Cancel = true;
            model.Post(T("请先等待当前操作结束，或点击取消。", "Wait for the current operation or cancel it before closing."));
        };
        if (model.StartupError is { } startupError) model.Report(startupError);
        CreateSectionView();
        pageHost.PageTransition = new CrossFade(TimeSpan.FromMilliseconds(PageTransitionMilliseconds))
        {
            FadeInEasing = new QuadraticEaseOut(),
            FadeOutEasing = new QuadraticEaseOut()
        };
        pageBackground.Transitions = new Transitions { new DoubleTransition
        {
            Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(PageTransitionMilliseconds), Easing = new QuadraticEaseOut()
        } };
    }

    private string T(string zh, string en) => model.T(zh, en);
    private LauncherSettings Settings => model.State.Settings;

    private string LauncherTitle => LimitTitle(Settings.LauncherTitle?.Trim() is { Length: > 0 } title
        ? title : DefaultLauncherTitle);

    private static string LimitTitle(string title)
    {
        var elements = StringInfo.ParseCombiningCharacters(title);
        return elements.Length > MaxLauncherTitleLength ? title[..elements[MaxLauncherTitleLength]] : title;
    }

    private void UpdateLauncherTitle() => context.Text = Title = LauncherTitle;

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ModelChanged(sender, args));
            return;
        }
        if (args.PropertyName == nameof(LauncherViewModel.Progress))
        {
            QueueStatusProgress();
            return;
        }
        UpdateStatus(args.PropertyName == nameof(LauncherViewModel.Message));
        if (section == Section.Home && args.PropertyName == nameof(LauncherViewModel.Busy))
        {
            updateHomeActivity?.Invoke();
            return;
        }
        if (args.PropertyName is nameof(LauncherViewModel.State) or nameof(LauncherViewModel.Busy))
        {
            if (section == Section.Settings)
            {
                if (settingsSave is { } save) save.IsEnabled = !model.Busy;
                return;
            }
            if (section == Section.Extensions) return;
            if (refreshQueued) return;
            refreshQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                refreshQueued = false;
                if (section != Section.Settings) Render();
            });
        }
    }

    private void Navigate(Section value)
    {
        if (section == value) return;
        if (section == Section.Settings) StopAppearancePreview();
        if (pageHost.Content is Control leaving)
        {
            leaving.IsHitTestVisible = false;
            if (leaving.IsKeyboardFocusWithin)
                FocusManager?.Focus(null, NavigationMethod.Unspecified, KeyModifiers.None);
        }
        scroll.StopWheel();
        section = value;
        if (section is Section.Home or Section.Instances) model.RefreshVersions();
        pageBackground.Opacity = section == Section.Home ? 0 : 1;
        BackdropChanged?.Invoke();
        CreateSectionView(animate: true);
        if (section == Section.Downloads) _ = RefreshDownloadVersionsAsync();
    }

    private void CreateSectionView(bool animate = false)
    {
        home = new Grid();
        page = new StackPanel { Spacing = 16, MaxWidth = 1150 };
        scroll = new SmoothScrollViewer { Content = page, Padding = new(24, 12, 24, 24), Background = Brushes.Transparent };
        Render();
        Control view = section == Section.Home ? home : scroll;
        if (animate) view.RenderTransform = new TranslateTransform(0, -5);
        pageHost.Content = view;
        if (!animate) return;
        var settle = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(PageTransitionMilliseconds),
            FillMode = FillMode.Forward,
            Easing = new CubicEaseOut(),
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(TranslateTransform.YProperty, -5d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(TranslateTransform.YProperty, 0d) } }
            }
        };
        _ = settle.RunAsync(view);
    }

    private void Render(LauncherSettings? settingsDraft = null)
    {
        RefreshAppearance();
        navigation.Children.Clear();
        navigationHints.Children.Clear();
        SlidingPanel? activeHint = null;
        IDisposable? pendingHint = null;
        var nav = new[]
        {
            (Section.Home, T("启动", "Launch"), "play"), (Section.Instances, T("版本设置", "Version settings"), "sliders"),
            (Section.Downloads, T("下载", "Downloads"), "download"), (Section.Extensions, T("拓展", "Extensions"), "puzzle"),
            (Section.Settings, T("设置", "Settings"), "settings")
        };
        foreach (var (target, title, icon) in nav)
        {
            var selected = target == section || target == Section.Instances && section == Section.VersionDetails;
            var button = ChromeButton(title, Icon(icon, 16), () => Navigate(target));
            button.Width = button.Height = 38;
            button.Template = AcrylicSurface.ButtonTemplate;
            ToolTip.SetTip(button, null);
            var highlight = new AcrylicSurface(palette, null)
            {
                Width = 38, Height = 38,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            highlight.SetFrame(new(8), new(1));
            FollowButtonHighlight(button, highlight, selected);
            var hint = new SlidingPanel(revealToLeft: false)
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = MotionSurface(Label(title, 13, FontWeight.SemiBold), new(0, 8, 8, 0), new(12, 7))
            };
            navigationHints.Children.Add(new Grid { Height = 38, Children = { hint } });
            button.PointerEntered += (_, _) =>
            {
                pendingHint?.Dispose();
                if (activeHint != hint) activeHint?.Show(false, animate: false);
                pendingHint = DispatcherTimer.RunOnce(() =>
                {
                    if (!button.IsAttachedToVisualTree() || !button.IsPointerOver) return;
                    activeHint = hint;
                    hint.Show(true);
                }, TimeSpan.FromMilliseconds(90));
            };
            button.PointerExited += (_, _) =>
            {
                hint.Show(false);
            };
            var cell = new Grid { Children = { highlight, button } };
            if (selected) cell.Children.Add(new Border { Width = 2, Height = 20, Background = Blue,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            navigation.Children.Add(cell);
        }
        UpdateLauncherTitle();
        updateWindowButtonLabels();
        updateDownloadPage = null;
        page.Children.Clear();
        dismissHomePanels = null;
        updateHomeActivity = null;
        home.Children.Clear();
        switch (section)
        {
            case Section.Home: Home(); break;
            case Section.Instances: Instances(); break;
            case Section.VersionDetails: VersionDetails(); break;
            case Section.Downloads: DownloadsPage(); break;
            case Section.Extensions: ExtensionsPage(); break;
            case Section.Accounts: AccountsPage(); break;
            case Section.Settings: SettingsPage(settingsDraft); break;
        }
        UpdateStatus();
    }

    private void Instances()
    {
        Heading(T("版本选择", "Version selection"), Row(
            Button(T("刷新版本", "Refresh versions"), () =>
            {
                model.RefreshVersions();
                RefreshRows();
            }, icon: "refresh", available: true),
            Button(T("导入版本", "Import"), ImportInstance, icon: "folder"),
            Button(T("新建版本", "New version"), () => Navigate(Section.Downloads), "accent", "plus")),
            Settings.VersionIsolation
                ? T("已开启版本隔离  如有需求请去设置更改", "Version isolation is on. Change it in Settings if needed.")
                : T("已关闭版本隔离  当前共用游戏目录", "Version isolation is off. Versions share the game directory."));
        RefreshRows();

        void RefreshRows()
        {
            var available = model.Versions.ToArray();
            page.Children.RemoveRange(1, page.Children.Count - 1);
            if (available.Length == 0)
            {
                page.Children.Add(Empty(T("暂无本地版本", "No local versions"), "boxes"));
                return;
            }
            var selected = model.CurrentInstance?.Id;
            foreach (var instance in available)
            {
                var active = instance.Id == selected;
                var settings = Button(T("设置", "Settings"), () => OpenVersionDetails(instance), icon: "settings", available: true);
                page.Children.Add(Item(Describe(instance) + (active ? T("    当前选中", "    Selected") : ""), instance.Name, settings));
            }
        }
    }

    private async Task ImportInstance()
    {
        var folder = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = T("选择包含版本 JSON 的文件夹", "Choose a folder containing its version JSON"), AllowMultiple = false })).FirstOrDefault();
        var path = folder?.TryGetLocalPath();
        if (path is null) return;
        model.RefreshVersions();
        var existing = model.Versions.FirstOrDefault(version => version.LocalVersion is { UseSourceFolder: true } source &&
            LocalVersions.SameDirectory(path, LocalVersions.Folder(Settings.GameDirectory, source)));
        if (existing is not null)
        {
            model.SelectInstance(existing.Id);
            return;
        }
        await model.RunAsync(async (_, token) =>
        {
            model.AddInstance(await model.Instances.ImportAsync(Settings.GameDirectory, path, token));
            model.Post(T("已导入，请安装所需游戏文件。", "Imported. Install the required game files."));
        });
    }

    private async Task DuplicateInstance(InstanceConfig instance)
    {
        var name = new TextBox { Text = instance.Name + T(" 副本", " copy") };
        InlineEdit.TrackDraft(name, InlineSaveHint);
        if (!await Dialog(T("复制版本", "Duplicate version"), Field(T("版本名称", "Version name"), name))) return;
        await model.RunAsync(async (_, token) => model.AddInstance(
            await model.Instances.DuplicateAsync(Settings.GameDirectory, instance, name.Text ?? "", token)));
    }

    private async Task EditInstance(InstanceConfig instance)
    {
        var name = new TextBox { Text = instance.Name };
        InlineEdit.TrackDraft(name, InlineSaveHint);
        var memoryOverride = new CheckBox
        {
            Content = T("使用此版本的内存设置", "Use memory settings for this version"),
            IsChecked = GameMemory.UsesVersionOverride(instance)
        };
        var memory = new InlineNumber(InlineSaveHint)
        {
            Value = instance.MemoryMiB, Minimum = GameMemory.MinimumMiB, Maximum = GameMemory.MaximumMiB,
            Increment = 256, IsEnabled = memoryOverride.IsChecked == true, ShowButtonSpinner = false, AllowSpin = false,
            NumberFormat = model.Language.Culture.NumberFormat
        };
        memoryOverride.IsCheckedChanged += (_, _) => memory.IsEnabled = memoryOverride.IsChecked == true;
        var java = new TextBox { Text = instance.JavaPath, PlaceholderText = T("自动", "Automatic") };
        var setPickedJava = InlineEdit.TrackDraft(java, InlineSaveHint);
        var pickJava = ActionIcon(T("选择 Java", "Choose Java"), "folder", async () =>
        {
            if (await PickFile(T("选择 Java 可执行文件", "Choose Java executable")) is { } file) setPickedJava(file);
        });
        var arguments = new TextBox { Text = string.Join('\n', instance.JvmArguments ?? []), AcceptsReturn = true, MinHeight = 85 };
        InlineEdit.TrackDraft(arguments, T("回车保存，Esc 取消，Shift+Enter 换行。", "Enter to save, Esc to cancel, Shift+Enter for a new line."));
        var fields = Stack(12, Field(T("版本名称", "Version name"), name),
            Stack(4, memoryOverride, Field(T("最大内存 (MiB)", "Maximum RAM (MiB)"), memory)),
            Field(T("Java 路径", "Java path"), Bar(java, pickJava)), Field(T("JVM 参数（每行一项）", "JVM arguments (one per line)"), arguments));
        if (!await Dialog(T("编辑版本", "Edit version"), fields)) return;
        var javaPath = java.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(javaPath) && !System.IO.Path.IsPathFullyQualified(javaPath))
            throw new ArgumentException(T("请输入 Java 的完整路径。", "Enter the absolute Java path."));
        model.UpdateInstance(instance with { Name = InstanceService.ValidateName(name.Text ?? ""),
            MemoryMiB = (int)(memory.Value ?? GameMemory.DefaultMiB), OverrideMemory = memoryOverride.IsChecked == true,
            JavaPath = string.IsNullOrWhiteSpace(javaPath) ? null : javaPath,
            JvmArguments = (arguments.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) });
    }

    private async Task DeleteInstance(InstanceConfig instance)
    {
        if (await Dialog(T("删除版本", "Delete version"),
            Label(T($"删除「{instance.Name}」及其存档和资源？", $"Delete {instance.Name}, including its saves and resources?")),
            T("删除", "Delete")))
        {
            model.RemoveInstance(instance);
            Navigate(Section.Instances);
        }
    }

    private string Describe(InstanceConfig instance) =>
        $"{instance.GameVersion}  /  {LoaderName(instance.Loader)}" +
        (instance.LoaderVersion is null ? "" : $" {instance.LoaderVersion}") +
        (instance.Installed ? T("  /  已安装", "  /  Installed") : instance.LocalVersion is not null
            ? T("  /  本地版本 · 需补齐文件", "  /  Local version · Files required")
            : T("  /  待安装", "  /  Not installed"));

    private string LoaderName(LoaderKind loader) => loader == LoaderKind.Vanilla ? T("原版", "Vanilla") : loader.ToString();

    private void Heading(string title, Control? action = null, string? hint = null)
    {
        var titleLabel = Label(title, 27);
        Control heading = titleLabel;
        if (hint is not null)
        {
            var text = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 16 };
            var hintLabel = Label(hint, 12);
            hintLabel.VerticalAlignment = VerticalAlignment.Center;
            titleLabel.VerticalAlignment = VerticalAlignment.Center;
            Place(text, titleLabel, 0, 0);
            Place(text, hintLabel, 0, 1);
            heading = text;
        }
        page.Children.Add(Bar(heading, action ?? new Border()));
    }

    private AcrylicSurface Panel(Control content, double padding = 14)
    {
        var surface = new AcrylicSurface(palette, content, ThemeLayer.Content, new(padding));
        surface.SetFrame(new(8), new(1));
        return surface;
    }
    private Control Empty(string title, string icon) => Panel(Stack(12, Icon(icon, 22), Label(title)), 20);
    private Control Item(string description, string title, Control actions) => Panel(
        Bar(Stack(5, Label(title, 15, FontWeight.SemiBold), Label(description, 12)), actions));
    private static StackPanel Stack(double spacing, params Control[] controls)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }
    private static WrapPanel Row(params Control[] controls)
    {
        var panel = new WrapPanel { ItemSpacing = 7, LineSpacing = 5 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }
    private static Grid Bar(Control first, Control next)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
        first.VerticalAlignment = VerticalAlignment.Center;
        next.VerticalAlignment = VerticalAlignment.Center;
        Place(grid, first, 0, 0);
        Place(grid, next, 0, 1);
        return grid;
    }
    private static void Place(Grid grid, Control child, int row, int column)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
    private StackPanel Field(string title, Control content) => Stack(5, Label(title, 13), content);
    private static TextBlock Label(string text, double size = 14, FontWeight weight = FontWeight.Normal,
        Thickness? margin = null) => new()
    {
        Text = text, FontWeight = weight, FontSize = size,
        TextWrapping = TextWrapping.Wrap, Margin = margin ?? default
    };

    private Button Button(string title, Action action, string? style = null, string? icon = null, bool available = false) =>
        Button(title, () => { action(); return Task.CompletedTask; }, style, icon, available);

    private Button Button(string title, Func<Task> action, string? style = null, string? icon = null, bool available = false)
    {
        var button = new Button { IsEnabled = available || !model.Busy, Foreground = palette.ButtonInk };
        button.Content = icon is null ? title : Inline(8, Icon(icon, 16), Label(title));
        if (title.Length > 0) Avalonia.Automation.AutomationProperties.SetName(button, title);
        if (style is not null)
        {
            button.Classes.Add(style);
            if (style.StartsWith("window-button", StringComparison.Ordinal))
            {
                button.Background = Brushes.Transparent;
                button.BorderThickness = new(0);
            }
        }
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) { model.Report(error); }
        };
        return button;
    }
    private Button ActionIcon(string title, string icon, Func<Task> action)
    {
        var button = Button(title, action);
        button.Content = Icon(icon, 16);
        button.Width = 36;
        button.Padding = new(8);
        ToolTip.SetTip(button, title);
        Avalonia.Automation.AutomationProperties.SetName(button, title);
        return button;
    }

    private async Task<bool> Dialog(string title, Control content, string? accept = null, Action<Button>? setupAccept = null)
    {
        var dialog = new Window { Title = title, Width = 515, SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Max(380, Bounds.Height - 50), CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var done = Button(accept ?? T("确定", "Confirm"), () => dialog.Close(true), "accent", available: true);
        done.IsDefault = true;
        setupAccept?.Invoke(done);
        var back = Button(T("取消", "Cancel"), () => dialog.Close(false), available: true);
        back.IsCancel = true;
        var buttons = Row(back, done);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var dialogBody = Stack(16, Label(title, 20, FontWeight.SemiBold), content, buttons);
        dialogBody.Margin = new(20);
        dialog.Content = new ScrollViewer { Content = dialogBody };
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task<string?> PickFile(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = title });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    private static void Open(string path, bool directory = false)
    {
        if (directory) Directory.CreateDirectory(path);
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private static StackPanel Inline(double space, params Control[] children)
    {
        var line = Stack(space, children);
        line.Orientation = Orientation.Horizontal;
        foreach (var child in children) child.VerticalAlignment = VerticalAlignment.Center;
        return line;
    }

    private Control WindowButtons(out Action updateLabels)
    {
        var minimize = ChromeButton("",
            new Border { Width = 8, Height = 1, Background = palette.IconInk }, () => WindowState = WindowState.Minimized);
        var maximize = ChromeButton("", Icon("maximize", 14), ToggleMaximize);
        var close = ChromeButton("", Icon("close", 14), Close);
        updateLabels = () =>
        {
            NameButton(minimize, T("最小化", "Minimize"));
            NameButton(maximize, T("最大化或还原", "Maximize or restore"));
            NameButton(close, T("关闭", "Close"));
        };
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty)
            {
                maximize.Content = Icon(WindowState == WindowState.Maximized ? "restore" : "maximize", 14);
            }
        };
        return Inline(0, minimize, maximize, close);

        static void NameButton(Button button, string name)
        {
            ToolTip.SetTip(button, name);
            Avalonia.Automation.AutomationProperties.SetName(button, name);
        }
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void AddResizeEdges(Grid layout)
    {
        var overlay = new Grid { ZIndex = 3, ColumnDefinitions = new("6,*,6"), RowDefinitions = new("6,*,6") };
        Grid.SetColumnSpan(overlay, 2);
        Grid.SetRowSpan(overlay, 3);
        Place(layout, overlay, 0, 0);
        AddEdge(WindowEdge.NorthWest, StandardCursorType.TopLeftCorner, 0, 0);
        AddEdge(WindowEdge.North, StandardCursorType.TopSide, 0, 1);
        AddEdge(WindowEdge.NorthEast, StandardCursorType.TopRightCorner, 0, 2);
        AddEdge(WindowEdge.West, StandardCursorType.LeftSide, 1, 0);
        AddEdge(WindowEdge.East, StandardCursorType.RightSide, 1, 2);
        AddEdge(WindowEdge.SouthWest, StandardCursorType.BottomLeftCorner, 2, 0);
        AddEdge(WindowEdge.South, StandardCursorType.BottomSide, 2, 1);
        AddEdge(WindowEdge.SouthEast, StandardCursorType.BottomRightCorner, 2, 2);
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty) overlay.IsVisible = WindowState == WindowState.Normal;
        };

        void AddEdge(WindowEdge edge, StandardCursorType cursorType, int row, int column)
        {
            var handle = new Border { Background = Brushes.Transparent, Cursor = new Cursor(cursorType) };
            handle.PointerPressed += (_, args) =>
            {
                if (!args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
                BeginResizeDrag(edge, args);
                args.Handled = true;
            };
            Place(overlay, handle, row, column);
        }
    }

    private Button ChromeButton(string name, Control icon, Action action)
    {
        var button = Button(name, action, available: true);
        button.Content = icon;
        button.Width = button.Height = 32;
        button.Margin = new(0);
        button.Padding = new(0);
        button.CornerRadius = new(6);
        button.Background = Brushes.Transparent;
        button.BorderThickness = new(0);
        button.HorizontalAlignment = HorizontalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        ToolTip.SetTip(button, name);
        Avalonia.Automation.AutomationProperties.SetName(button, name);
        return button;
    }

    private Bitmap BrandBitmap(LauncherBrandIcon icon) => icon switch
    {
        LauncherBrandIcon.Pastel => pastelBrandIcon,
        LauncherBrandIcon.White => whiteBrandIcon,
        _ => rainbowBrandIcon
    };

    private static BrandIconImage BrandImage(double size, Bitmap? source = null)
    {
        var image = new BrandIconImage
        {
            Source = source, Width = size, Height = size, UseLayoutRounding = true,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.None);
        return image;
    }

    private sealed class BrandIconImage : Control
    {
        private static readonly StyledProperty<Bitmap?> SourceProperty =
            AvaloniaProperty.Register<BrandIconImage, Bitmap?>(nameof(Source));

        static BrandIconImage() => AffectsRender<BrandIconImage>(SourceProperty);

        internal Bitmap? Source
        {
            get => GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        public override void Render(DrawingContext context)
        {
            if (Source is not { } source) return;
            var root = TopLevel.GetTopLevel(this);
            var scale = root?.RenderScaling ?? 1;
            var origin = root is null ? default : this.TranslatePoint(default, root) ?? default;

            // The glass assets have a 16-pixel margin in a 256-pixel canvas.
            const double inset = 1d / 16;
            const double fill = 1 - 2 * inset;
            var size = Math.Round(Math.Min(Bounds.Width, Bounds.Height) * fill * scale);
            if (size <= 0) return;
            var left = Math.Round((origin.X + Bounds.Width / 2) * scale - size / 2) / scale - origin.X;
            var top = Math.Round((origin.Y + Bounds.Height / 2) * scale - size / 2) / scale - origin.Y;
            var destination = new Rect(left, top, size / scale, size / scale);
            var pixels = source.Size;
            var pane = new Rect(pixels.Width * inset, pixels.Height * inset, pixels.Width * fill, pixels.Height * fill);
            using (context.PushClip(destination))
                context.DrawImage(source, pane, destination);
        }
    }

    private static Bitmap Bitmap(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        return File.Exists(path)
            ? new Bitmap(path)
            : new Bitmap(AssetLoader.Open(new Uri($"avares://iFIC-Launcher/Assets/{name}")));
    }

    private new Control Icon(string name, double size)
    {
        // Control paths follow Lucide's 24-unit line grid.
        var path = name switch
        {
            "home" => "M3 10l9-7 9 7v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z M9 21v-7h6v7",
            "boxes" => "M12 2l5 3v6l-5 3-5-3V5z M7 11l-5 3v6l5 3 5-3v-6 M17 11l5 3v6l-5 3-5-3 M7 5l5 3 5-3 M12 8v6 M2 14l5 3 5-3 5 3 5-3 M7 17v6 M17 17v6",
            "download" => "M12 3v12m-5-5 5 5 5-5 M5 15v4a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-4",
            "refresh" => "M20 7v5h-5 M4 17v-5h5 M6 8a7 7 0 0 1 12-2l2 3 M4 15l2 3a7 7 0 0 0 12-2",
            "folder" => "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z",
            "user" => "M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2 M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
            "sliders" => "M2 6h4m4 0h12M2 12h10m4 0h6M2 18h4m4 0h12 M8 4a2 2 0 1 0 0 4 2 2 0 0 0 0-4 M14 10a2 2 0 1 0 0 4 2 2 0 0 0 0-4 M8 16a2 2 0 1 0 0 4 2 2 0 0 0 0-4",
            "settings" => "M10 2h4l1 3 3-1 2 3-2 3 3 1v4l-3 1 1 3-3 2-3-2-1 3H8l-1-3-3 1-2-3 2-3-2-1v-4l3-1-1-3 3-2z M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6",
            "puzzle" => "M3 4h6V2a2 2 0 0 1 4 0v2h6v6h2a2 2 0 0 1 0 4h-2v6H3v-6h2a2 2 0 0 0 0-4H3z",
            "maximize" => "M5 5h14v14H5z",
            "restore" => "M5 9h10v10H5z M9 9V5h10v10h-4", "close" => "M6 6l12 12 M18 6 6 18",
            "chevron-left" => "M15 5l-7 7 7 7",
            "plus" => "M12 5v14 M5 12h14", "play" => "M7 4l14 8-14 8z",
            "file" => "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M8 13h8 M8 17h8",
            "check" => "M5 12l4 4L19 6", "copy" => "M8 8h12v12H8z M16 4H4v12",
            "edit" => "M14 5l5 5 M5 19l4-1L20 7l-4-4L5 14z",
            "trash" => "M4 6h16 M9 6V3h6v3 M6 6l1 14h10l1-14 M10 10v6 M14 10v6",
            "search" => "M10 17a7 7 0 1 0 0-14 7 7 0 0 0 0 14z M15 15l6 6",
            _ => "M5 12h14"
        };
        var shape = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path), Stroke = palette.IconInk, StrokeThickness = 1.65, StrokeLineCap = PenLineCap.Round
        };
        return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 24, Height = 24, Children = { shape } } };
    }
}
