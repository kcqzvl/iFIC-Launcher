using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow : Window
{
    private readonly LauncherViewModel model;
    private readonly StackPanel navigation = new() { Spacing = 5 };
    private readonly StackPanel page = new() { Spacing = 16, MaxWidth = 1150 };
    private readonly ScrollViewer scroll;
    private readonly TextBlock context = new();
    private readonly TextBlock status = new();
    private readonly ProgressBar progress = new() { IsVisible = false };
    private readonly Button cancel = new();
    private readonly Border statusBar;
    private TextBox? logView;
    private Section section;
    private ResourceKind resourceKind;
    private GameVersion[] versions = [];
    private bool refreshQueued;

    private enum Section { Home, Instances, Downloads, Resources, Accounts, Settings }

    private static readonly IBrush Muted = Brush.Parse("#9EACBE");
    private static readonly IBrush Blue = Brush.Parse("#83B7FA");
    private static readonly IBrush Amber = Brush.Parse("#EAB36A");
    private static readonly IBrush Pale = Brush.Parse("#DBE5F2");
    private static readonly IBrush Frame = Brush.Parse("#333B48");
    private static readonly IBrush Surface = Brush.Parse("#1C212A");

    internal LauncherWindow(LauncherViewModel model)
    {
        this.model = model;
        DataContext = model;
        Title = "iFIC Launcher";
        Width = 1180;
        Height = 760;
        MinWidth = 960;
        MinHeight = 640;

        scroll = new ScrollViewer { Content = page, Padding = new(32, 26, 32, 24) };
        var layout = new Grid { ColumnDefinitions = new("206,*"), RowDefinitions = new("58,*,Auto") };
        var brandBlock = new Border { Background = Brush.Parse("#101319"), Padding = new(16), Child = Brand() };
        Place(layout, brandBlock, 0, 0);
        var header = new Border { BorderThickness = new(0, 0, 0, 1), BorderBrush = Frame, Padding = new(26, 0),
            Background = Surface, Child = context };
        context.VerticalAlignment = VerticalAlignment.Center;
        context.Foreground = Pale;
        context.TextTrimming = TextTrimming.CharacterEllipsis;
        Place(layout, header, 0, 1);
        Place(layout, new Border { Background = Brush.Parse("#101319"), Padding = new(12, 12, 12, 20),
            Child = navigation }, 1, 0);
        Place(layout, scroll, 1, 1);
        var statusGrid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 16 };
        status.VerticalAlignment = VerticalAlignment.Center;
        status.TextWrapping = TextWrapping.Wrap;
        Place(statusGrid, status, 0, 0);
        cancel.Margin = new(0, 0, 0, 3);
        cancel.Click += (_, _) => model.Cancel();
        Place(statusGrid, cancel, 0, 1);
        statusBar = new Border { Padding = new(14, 5), Background = Surface,
            BorderBrush = Frame, BorderThickness = new(0, 1, 0, 0), Child = Stack(3, statusGrid, progress) };
        Grid.SetColumnSpan(statusBar, 2);
        Place(layout, statusBar, 2, 0);
        Content = layout;
        model.PropertyChanged += ModelChanged;
        model.LogReceived += _ => RefreshLog();
        Closing += (_, e) =>
        {
            if (!model.Busy) return;
            e.Cancel = true;
            model.Post(T("请先等待当前操作结束，或点击取消。", "Wait for the current operation or cancel it before closing."));
        };
        if (model.StartupError is { } startupError) model.Report(startupError);
        Render();
    }

    private string T(string zh, string en) => model.T(zh, en);
    private LauncherSettings Settings => model.State.Settings;

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ModelChanged(sender, args));
            return;
        }
        UpdateStatus();
        if (args.PropertyName is nameof(LauncherViewModel.State) or nameof(LauncherViewModel.Busy))
        {
            if (refreshQueued) return;
            refreshQueued = true;
            Dispatcher.UIThread.Post(() => { refreshQueued = false; Render(); });
        }
    }

    private void Navigate(Section value)
    {
        section = value;
        scroll.Offset = default;
        Render();
    }

    private void Render()
    {
        navigation.Children.Clear();
        var nav = new[]
        {
            (Section.Home, T("首页", "Home"), "home"), (Section.Instances, T("版本选择", "Version selection"), "boxes"),
            (Section.Downloads, T("下载", "Downloads"), "download"), (Section.Resources, T("资源", "Resources"), "folder"),
            (Section.Accounts, T("账户", "Accounts"), "user"), (Section.Settings, T("设置", "Settings"), "settings")
        };
        navigation.Children.Add(Label(T("工作区", "WORKSPACE"), Muted, 11, FontWeight.SemiBold, new(12, 4, 0, 6)));
        foreach (var (target, title, icon) in nav)
        {
            var button = Button(title, () => Navigate(target), "nav", icon, available: true);
            if (target == section) button.Classes.Add("selected");
            navigation.Children.Add(button);
        }
        context.Text = (model.CurrentInstance?.Name ?? T("未选择实例", "No instance"))
            + "    /    " + (model.CurrentAccount?.Name ?? T("未选择账户", "No account"));
        page.Children.Clear();
        logView = null;
        switch (section)
        {
            case Section.Home: Home(); break;
            case Section.Instances: Instances(); break;
            case Section.Downloads: DownloadsPage(); break;
            case Section.Resources: ResourcesPage(); break;
            case Section.Accounts: AccountsPage(); break;
            case Section.Settings: SettingsPage(); break;
        }
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var task = model.Progress;
        statusBar.IsVisible = model.Message is not null || model.Busy;
        status.Foreground = model.MessageIsError ? Brush.Parse("#F1A1A1") : Pale;
        status.Text = model.Message ?? (model.GameRunning ? T("游戏运行中", "Game running") : task?.Message switch
        {
            "Java" => T("Java 运行时", "Java runtime"), "Loader" => T("安装加载器", "Installing loader"),
            "Game files" => T("游戏文件", "Game files"), "Verify files" => T("验证游戏文件", "Verifying game files"),
            "Modrinth" => T("Modrinth 资源", "Modrinth resources"), _ => T("正在处理", "Working")
        });
        if (task is { Total: > 0 } && model.Message is null) status.Text += $"    {task.Completed:N0} / {task.Total:N0}";
        cancel.Content = model.GameRunning ? T("停止游戏", "Stop game") : T("取消", "Cancel");
        cancel.IsVisible = model.Busy;
        progress.IsVisible = model.Busy && !model.GameRunning;
        progress.IsIndeterminate = task is not { Total: > 0 };
        progress.Maximum = Math.Max(task?.Total ?? 0, 1);
        progress.Value = Math.Clamp(task?.Completed ?? 0, 0, progress.Maximum);
    }

    private void Home()
    {
        Heading(T("首页", "Home"), Button(T("新建实例", "New instance"), () => Navigate(Section.Downloads), "accent", "plus"));
        var instance = model.CurrentInstance;
        if (instance is null)
        {
            var newInstance = Button(T("浏览游戏版本", "Browse versions"), () => Navigate(Section.Downloads), "primary", "download");
            page.Children.Add(Panel(Stack(13, Icon("boxes", 28, Blue),
                Label(T("创建第一个实例", "Create your first instance"), Pale, 22, FontWeight.SemiBold),
                Label(T("Minecraft Java 版", "Minecraft Java Edition"), Muted),
                newInstance), 24));
        }
        else
        {
            var primary = instance.Installed ? Button(T("启动游戏", "Play"), async () =>
            {
                if (model.CurrentAccount is not { } account) { Navigate(Section.Accounts); return; }
                await model.LaunchAsync(instance, account);
            }, "primary", "play") : Button(T("安装实例", "Install"), () => model.InstallAsync(instance), "primary", "download");
            var info = Stack(8, Label(T("当前实例", "CURRENT INSTANCE"), Blue, 11, FontWeight.SemiBold),
                Label(instance.Name, Pale, 24, FontWeight.SemiBold), Label(Describe(instance), Muted),
                Row(primary, Button(T("管理实例", "Manage instances"), () => Navigate(Section.Instances), icon: "boxes")));
            page.Children.Add(Panel(info, 22));
        }

        var recent = new StackPanel { Spacing = 8 };
        if (model.State.Instances.Length > 1)
        {
            recent.Children.Add(Label(T("切换实例", "Switch instance"), Pale, 17, FontWeight.SemiBold));
            foreach (var item in model.State.Instances.Where(x => x.Id != instance?.Id).Take(4))
                recent.Children.Add(Item(Describe(item), item.Name,
                    Button(T("选用", "Select"), () => model.SelectInstance(item.Id), icon: "check")));
            page.Children.Add(recent);
        }

        var logButtons = Row();
        if (model.LastLaunch is { } last)
        {
            logButtons.Children.Add(Button(T("完整日志", "Full log"), () => Open(last.LogPath), icon: "file"));
            if (last.CrashReport is { } crash)
                logButtons.Children.Add(Button(T("崩溃报告", "Crash report"), () => Open(crash), icon: "file"));
        }
        page.Children.Add(Bar(Label(T("运行日志", "Game log"), Pale, 17, FontWeight.SemiBold), logButtons));
        logView = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 164, FontSize = 12,
            FontFamily = new("Cascadia Mono,Consolas,monospace"), TextWrapping = TextWrapping.Wrap,
            PlaceholderText = T("暂无运行日志", "No game log yet") };
        page.Children.Add(logView);
        RefreshLog();
    }

    private void RefreshLog()
    {
        if (logView is null) return;
        logView.Text = string.Join(Environment.NewLine, model.RecentLogs.TakeLast(180));
        logView.CaretIndex = logView.Text?.Length ?? 0;
    }

    private void Instances()
    {
        Heading(T("版本选择", "Version selection"), Row(
            Button(T("导入实例", "Import"), ImportInstance, icon: "folder"),
            Button(T("新建实例", "New instance"), () => Navigate(Section.Downloads), "accent", "plus")),
            T("默认开始版本隔离  如有需求请去设置更改", "Version isolation is on by default. Change it in Settings if needed."));
        if (model.State.Instances.Length == 0)
        {
            page.Children.Add(Empty(T("暂无实例", "No instances"), "boxes"));
            return;
        }
        foreach (var instance in model.State.Instances)
        {
            var active = instance.Id == model.CurrentInstance?.Id;
            var actions = Row(
                ActionIcon(T("打开目录", "Open folder"), "folder", () => { Open(model.Instances.Folder(Settings.GameDirectory, instance), true); return Task.CompletedTask; }),
                ActionIcon(T("复制实例", "Duplicate instance"), "copy", () => DuplicateInstance(instance)),
                ActionIcon(T("编辑实例", "Edit instance"), "edit", () => EditInstance(instance)),
                ActionIcon(T("删除实例", "Delete instance"), "trash", () => DeleteInstance(instance)),
                Button(instance.Installed ? T("修复", "Repair") : T("安装", "Install"), () => model.InstallAsync(instance), icon: "download"));
            if (!active) actions.Children.Add(Button(T("选用", "Select"), () => model.SelectInstance(instance.Id), "accent", "check"));
            page.Children.Add(Item(Describe(instance) + (active ? T("    当前选中", "    Selected") : ""), instance.Name, actions));
        }
    }

    private async Task ImportInstance()
    {
        var folder = (await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = T("选择包含版本 JSON 的文件夹", "Choose a folder containing its version JSON"), AllowMultiple = false })).FirstOrDefault();
        var path = folder?.TryGetLocalPath();
        if (path is null) return;
        await model.RunAsync(async (_, token) =>
        {
            model.AddInstance(await model.Instances.ImportAsync(Settings.GameDirectory, path, token));
            model.Post(T("已导入，请安装所需游戏文件。", "Imported. Install the required game files."));
        });
    }

    private async Task DuplicateInstance(InstanceConfig instance)
    {
        var name = new TextBox { Text = instance.Name + T(" 副本", " copy") };
        if (!await Dialog(T("复制实例", "Duplicate instance"), Field(T("实例名称", "Instance name"), name))) return;
        await model.RunAsync(async (_, token) => model.AddInstance(
            await model.Instances.DuplicateAsync(Settings.GameDirectory, instance, name.Text ?? "", token)));
    }

    private async Task EditInstance(InstanceConfig instance)
    {
        var name = new TextBox { Text = instance.Name };
        var memory = new NumericUpDown { Value = instance.MemoryMiB, Minimum = 512, Maximum = 65536, Increment = 256 };
        var java = new TextBox { Text = instance.JavaPath, PlaceholderText = T("自动", "Automatic") };
        var pickJava = ActionIcon(T("选择 Java", "Choose Java"), "folder", async () =>
        {
            if (await PickFile(T("选择 Java 可执行文件", "Choose Java executable")) is { } file) java.Text = file;
        });
        var arguments = new TextBox { Text = string.Join('\n', instance.JvmArguments ?? []), AcceptsReturn = true, MinHeight = 85 };
        var fields = Stack(12, Field(T("实例名称", "Instance name"), name), Field(T("最大内存 (MiB)", "Maximum RAM (MiB)"), memory),
            Field(T("Java 路径", "Java path"), Bar(java, pickJava)), Field(T("JVM 参数（每行一项）", "JVM arguments (one per line)"), arguments));
        if (!await Dialog(T("编辑实例", "Edit instance"), fields)) return;
        var javaPath = java.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(javaPath) && !System.IO.Path.IsPathFullyQualified(javaPath))
            throw new ArgumentException(T("请输入 Java 的完整路径。", "Enter the absolute Java path."));
        model.UpdateInstance(instance with { Name = InstanceService.ValidateName(name.Text ?? ""), MemoryMiB = (int)(memory.Value ?? 4096),
            JavaPath = string.IsNullOrWhiteSpace(javaPath) ? null : javaPath,
            JvmArguments = (arguments.Text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) });
    }

    private async Task DeleteInstance(InstanceConfig instance)
    {
        if (await Dialog(T("删除实例", "Delete instance"),
            Label(T($"删除「{instance.Name}」及其存档和资源？", $"Delete {instance.Name}, including its saves and resources?"), Pale),
            T("删除", "Delete"))) model.RemoveInstance(instance);
    }

    private string Describe(InstanceConfig instance) =>
        $"{instance.GameVersion}  /  {LoaderName(instance.Loader)}" +
        (instance.LoaderVersion is null ? "" : $" {instance.LoaderVersion}") +
        (instance.Installed ? T("  /  已安装", "  /  Installed") : T("  /  待安装", "  /  Not installed"));

    private string LoaderName(LoaderKind loader) => loader == LoaderKind.Vanilla ? T("原版", "Vanilla") : loader.ToString();

    private void Heading(string title, Control? action = null, string? hint = null)
    {
        var titleLabel = Label(title, Pale, 27, FontWeight.SemiBold);
        Control heading = titleLabel;
        if (hint is not null)
        {
            var text = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 16 };
            var hintLabel = Label(hint, Muted, 12);
            hintLabel.VerticalAlignment = VerticalAlignment.Center;
            titleLabel.VerticalAlignment = VerticalAlignment.Center;
            Place(text, titleLabel, 0, 0);
            Place(text, hintLabel, 0, 1);
            heading = text;
        }
        page.Children.Add(Bar(heading, action ?? new Border()));
    }

    private static Border Panel(Control content, double padding = 14) => new()
    {
        Child = content, Background = Surface, Padding = new(padding), BorderBrush = Frame,
        BorderThickness = new(1), CornerRadius = new(7)
    };
    private static Border Empty(string title, string icon) => Panel(Stack(12, Icon(icon, 22, Blue), Label(title, Muted)), 20);
    private static Border Item(string description, string title, Control actions) => Panel(
        Bar(Stack(5, Label(title, Pale, 15, FontWeight.SemiBold), Label(description, Muted, 12)), actions));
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
    private static StackPanel Field(string title, Control content) => Stack(5, Label(title, Muted, 13), content);
    private static TextBlock Label(string text, IBrush? color = null, double size = 14, FontWeight weight = FontWeight.Normal,
        Thickness? margin = null) => new()
    {
        Text = text, Foreground = color ?? Pale, FontWeight = weight, FontSize = size,
        TextWrapping = TextWrapping.Wrap, Margin = margin ?? default
    };

    private Button Button(string title, Action action, string? style = null, string? icon = null, bool available = false) =>
        Button(title, () => { action(); return Task.CompletedTask; }, style, icon, available);

    private Button Button(string title, Func<Task> action, string? style = null, string? icon = null, bool available = false)
    {
        var button = new Button { IsEnabled = available || !model.Busy };
        button.Content = icon is null ? title : Inline(8, Icon(icon, 16), Label(title));
        if (style is not null) button.Classes.Add(style);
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

    private async Task<bool> Dialog(string title, Control content, string? accept = null)
    {
        var dialog = new Window { Title = title, Width = 515, SizeToContent = SizeToContent.Height,
            MaxHeight = Math.Max(380, Bounds.Height - 50), CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var done = Button(accept ?? T("确定", "Confirm"), () => dialog.Close(true), "accent", available: true);
        done.IsDefault = true;
        var back = Button(T("取消", "Cancel"), () => dialog.Close(false), available: true);
        back.IsCancel = true;
        var buttons = Row(back, done);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var dialogBody = Stack(16, Label(title, Pale, 20, FontWeight.SemiBold), content, buttons);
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

    private static Control Brand() => Inline(10, new Border
    {
        Width = 31, Height = 31, CornerRadius = new(7), Background = Brush.Parse("#D8A365"),
        Child = Icon("brand", 20, Brush.Parse("#181B22"))
    }, Label("iFIC Launcher", Pale, 15, FontWeight.SemiBold));

    private new static Control Icon(string name, double size, IBrush? stroke = null)
    {
        // Control paths follow Lucide's 24-unit line grid. The launcher mark is original.
        var path = name switch
        {
            "home" => "M3 10l9-7 9 7v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z M9 21v-7h6v7",
            "boxes" => "M12 2l5 3v6l-5 3-5-3V5z M7 11l-5 3v6l5 3 5-3v-6 M17 11l5 3v6l-5 3-5-3 M7 5l5 3 5-3 M12 8v6 M2 14l5 3 5-3 5 3 5-3 M7 17v6 M17 17v6",
            "download" => "M12 3v12m-5-5 5 5 5-5 M5 15v4a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2v-4",
            "folder" => "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z",
            "user" => "M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2 M12 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8z",
            "settings" => "M4 6h16 M4 12h16 M4 18h16 M8 4v4 M16 10v4 M10 16v4",
            "plus" => "M12 5v14 M5 12h14", "play" => "M7 4l14 8-14 8z",
            "file" => "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M8 13h8 M8 17h8",
            "check" => "M5 12l4 4L19 6", "copy" => "M8 8h12v12H8z M16 4H4v12",
            "edit" => "M14 5l5 5 M5 19l4-1L20 7l-4-4L5 14z",
            "trash" => "M4 6h16 M9 6V3h6v3 M6 6l1 14h10l1-14 M10 10v6 M14 10v6",
            "search" => "M10 17a7 7 0 1 0 0-14 7 7 0 0 0 0 14z M15 15l6 6",
            "brand" => "M3 7l9-5 9 5v10l-9 5-9-5z M3 7l9 5 9-5 M12 12v10 M8 5l9 5v5",
            _ => "M5 12h14"
        };
        return new Viewbox { Width = size, Height = size, Child = new Canvas
        {
            Width = 24, Height = 24, Children =
            {
                new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(path), Stroke = stroke ?? Blue, StrokeThickness = 1.65, StrokeLineCap = PenLineCap.Round
                }
            }
        } };
    }
}
