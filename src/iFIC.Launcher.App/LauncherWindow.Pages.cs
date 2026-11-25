using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private string gameQuery = "";
    private enum VersionGroup { Release, Snapshot, Legacy, AprilFools }
    private readonly HashSet<VersionGroup> expandedVersions = [];
    private CancellationTokenSource? versionRefresh;
    private bool versionRefreshFailed;
    private Action<bool>? updateDownloadPage;
    private Button? settingsSave;
    private string modrinthQuery = "";
    private ResourceProject[] searchResults = [];

    private void DownloadsPage()
    {
        var refreshTitle = Label(T("刷新版本", "Refresh versions"));
        var refresh = Button(T("刷新版本", "Refresh versions"), RefreshDownloadVersionsAsync, "accent", available: true);
        refresh.Content = Inline(8, Icon("download", 16), refreshTitle);
        Heading(T("下载", "Downloads"), refresh);
        var search = new TextBox { PlaceholderText = T("搜索版本", "Filter versions"), Text = gameQuery, IsEnabled = versions.Length > 0 };
        var error = Label(T("无法刷新版本，请重试。", "Could not refresh versions. Try again."), Muted, 13);
        var list = new StackPanel { Spacing = 8 };
        search.TextChanged += (_, _) => { gameQuery = search.Text ?? ""; Load(); };
        page.Children.Add(search);
        page.Children.Add(error);
        page.Children.Add(list);
        updateDownloadPage = Update;
        Update(true);

        void Update(bool rebuildList)
        {
            refresh.IsEnabled = versionRefresh is null;
            var title = versionRefresh is null ? T("刷新版本", "Refresh versions") : T("正在刷新…", "Refreshing…");
            refreshTitle.Text = title;
            Avalonia.Automation.AutomationProperties.SetName(refresh, title);
            search.IsEnabled = versions.Length > 0;
            error.IsVisible = versionRefreshFailed;
            if (rebuildList) Load();
        }

        void Load()
        {
            list.Children.Clear();
            var query = gameQuery.Trim();
            var matching = versions.Where(version => version.Id.Contains(query, StringComparison.OrdinalIgnoreCase))
                .ToLookup(ClassifyVersion);
            foreach (var group in Enum.GetValues<VersionGroup>())
            {
                var entries = matching[group].ToArray();
                if (query.Length > 0 && entries.Length == 0) continue;
                var title = group switch
                {
                    VersionGroup.Release => T("正式版", "Releases"),
                    VersionGroup.Snapshot => T("快照", "Snapshots"),
                    VersionGroup.Legacy => T("旧版", "Legacy versions"),
                    _ => T("愚人节版本", "April Fools' versions")
                };
                var items = new StackPanel { Spacing = 6, Margin = new(0, 6, 0, 0) };
                var displayed = 0;
                var more = new Button { Content = T("显示更多版本", "Show more versions"), IsEnabled = !model.Busy };
                more.Click += (_, _) => Append();
                var open = query.Length > 0 || expandedVersions.Contains(group);
                if (open) Append();
                list.Children.Add(Panel(Disclosure(title, items, open, expanded =>
                {
                    if (query.Length == 0)
                    {
                        if (expanded) expandedVersions.Add(group);
                        else expandedVersions.Remove(group);
                    }
                    if (expanded && items.Children.Count == 0) Append();
                }, Label(entries.Length.ToString("N0"), Muted, 12)), 8));

                void Append()
                {
                    items.Children.Remove(more);
                    if (entries.Length == 0)
                    {
                    items.Children.Add(Label(versions.Length == 0 && versionRefresh is not null
                        ? T("正在加载版本…", "Loading versions…") : T("暂无版本", "No versions available"), Muted));
                        return;
                    }
                    foreach (var version in entries.Skip(displayed).Take(40))
                    {
                        var row = Button("", () => ConfigureInstance(version), available: true);
                        StyleDownloadRow(row);
                        row.Content = Bar(Label(version.Id, Pale, 14), Icon("download", 15, Blue));
                        ToolTip.SetTip(row, T("点击此行选择并下载", "Click this row to select and download"));
                        Avalonia.Automation.AutomationProperties.SetName(row,
                            T($"选择并下载 {version.Id}", $"Select and download {version.Id}"));
                        items.Children.Add(row);
                        displayed++;
                    }
                    if (displayed < entries.Length) items.Children.Add(more);
                }
            }
            if (list.Children.Count == 0)
                list.Children.Add(Empty(T("没有匹配的游戏版本", "No matching versions"), "search"));
        }
    }

    private async Task RefreshDownloadVersionsAsync()
    {
        if (versionRefresh is not null) return;
        using var request = new CancellationTokenSource();
        versionRefresh = request;
        versionRefreshFailed = false;
        updateDownloadPage?.Invoke(false);
        var listChanged = false;
        try
        {
            var latest = await model.Catalog.RefreshVersionsAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            listChanged = !versions.SequenceEqual(latest);
            versions = latest;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception)
        {
            versionRefreshFailed = true;
        }
        finally
        {
            versionRefresh = null;
            if (!request.IsCancellationRequested) updateDownloadPage?.Invoke(listChanged || versions.Length == 0);
        }
    }

    private static VersionGroup ClassifyVersion(GameVersion version)
    {
        // Mojang reports its April Fools builds as snapshots or releases.
        if (version.Id is "2.0" or "2.0_blue" or "2.0_purple" or "2.0_red" or "15w14a" or "1.RV-Pre1"
            or "3D Shareware v1.34" or "20w14infinite" or "20w14∞" or "22w13oneblockatatime" or "23w13a_or_b"
            or "24w14potato" or "25w14craftmine" or "26w14a" or "26w14a_the_cutest")
            return VersionGroup.AprilFools;
        return version.Type switch
        {
            "release" => VersionGroup.Release,
            "old_alpha" or "old_beta" => VersionGroup.Legacy,
            _ => VersionGroup.Snapshot
        };
    }

    private async Task ConfigureInstance(GameVersion game)
    {
        var name = new TextBox { Text = game.Id };
        var loaders = new ComboBox { ItemsSource = Enum.GetValues<LoaderKind>().Select(LoaderName).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var builds = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        var note = Label("", Muted, 12);
        LoaderVersion[] available = [];
        CancellationTokenSource? listing = null;
        loaders.SelectionChanged += async (_, _) =>
        {
            listing?.Cancel();
            var loader = (LoaderKind)Math.Max(0, loaders.SelectedIndex);
            var request = new CancellationTokenSource();
            listing = request;
            name.Text = loader == LoaderKind.Vanilla ? game.Id : $"{game.Id} {LoaderName(loader)}";
            builds.IsEnabled = false;
            builds.ItemsSource = null;
            available = [];
            note.Text = loader == LoaderKind.Vanilla ? "" : T("正在加载版本…", "Loading loader versions…");
            try
            {
                if (loader == LoaderKind.Vanilla) return;
                var result = await model.Catalog.LoadersAsync(game.Id, loader, request.Token);
                if (!ReferenceEquals(listing, request)) return;
                available = result.OrderByDescending(x => x.Stable).ToArray();
                builds.ItemsSource = available.Select(x => x.Id).ToArray();
                builds.IsEnabled = available.Length != 0;
                builds.SelectedIndex = available.Length > 0 ? 0 : -1;
                note.Text = available.Length == 0 ? T("此版本没有可用加载器", "No loader versions available for this release") : "";
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception e) { if (ReferenceEquals(listing, request)) note.Text = e.Message; }
            finally
            {
                if (ReferenceEquals(listing, request)) listing = null;
                request.Dispose();
            }
        };
        var content = Stack(12, Field(T("游戏版本", "Game version"), Label(game.Id, Blue)),
            Field(T("版本名称", "Version name"), name), Field(T("加载器", "Loader"), loaders),
            Field(T("加载器版本", "Loader version"), builds), note);
        var accepted = await Dialog(T("新建版本", "New version"), content, T("创建并安装", "Create and install"));
        listing?.Cancel();
        if (!accepted) return;
        var kind = (LoaderKind)loaders.SelectedIndex;
        var loaderVersion = builds.SelectedIndex >= 0 ? available[builds.SelectedIndex] : null;
        var instance = model.Instances.Create(name.Text ?? "", game, kind, loaderVersion);
        model.AddInstance(instance);
        Navigate(Section.Home);
        await model.InstallAsync(instance);
    }

    private void ResourcesPage()
    {
        Heading(T("资源", "Resources"));
        if (model.CurrentInstance is not { } instance)
        {
            page.Children.Add(Empty(T("请先创建版本", "Create a version first"), "boxes"));
            return;
        }
        var category = Row();
        foreach (var kind in Enum.GetValues<ResourceKind>())
            category.Children.Add(Button(ResourceName(kind), () =>
            {
                resourceKind = kind;
                searchResults = [];
                Render();
            }, resourceKind == kind ? "accent" : null));
        page.Children.Add(category);
        var toolbar = Row(
            Button(T("导入文件", "Import files"), async () =>
            {
                var files = await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true,
                    Title = T("选择资源文件", "Choose resource files") });
                await ImportResources(instance, files.Select(x => x.TryGetLocalPath()).OfType<string>().ToArray());
            }, icon: "plus"),
            Button(T("打开目录", "Open folder"), () => Open(model.Resources.Folder(Settings, instance, resourceKind), true), icon: "folder"));
        var resourceTitle = Bar(Label(T("本地资源", "Local resources"), Pale, 17, FontWeight.SemiBold), toolbar);
        page.Children.Add(resourceTitle);
        var local = model.Resources.LocalWithDisabled(Settings, instance, resourceKind);
        if (local.Length == 0) page.Children.Add(Empty(T("此类别暂无资源", "No local resources in this category"), "folder"));
        else
        {
            foreach (var item in local)
            {
                page.Children.Add(Item((item.Enabled ? T("已启用", "Enabled") : T("已禁用", "Disabled"))
                    + (item.Size == 0 ? "" : $"  /  {item.Size / 1024:N0} KiB"), item.Name, Row(
                    Button(item.Enabled ? T("禁用", "Disable") : T("启用", "Enable"), () =>
                    {
                        model.Resources.Toggle(Settings, instance, resourceKind, item);
                        Render();
                    }),
                    ActionIcon(T("从 Modrinth 更新", "Update from Modrinth"), "download", async () =>
                    {
                        ResourceProject? project = null;
                        await model.RunAsync(async (_, token) => project = await model.Resources.IdentifyAsync(item, token));
                        if (project is not null) await InstallResource(instance, resourceKind, project, item);
                        else if (model.Message is null)
                            model.Post(T("Modrinth 无法识别此文件。", "Modrinth could not identify this file."));
                    }),
                    ActionIcon(T("删除资源", "Delete resource"), "trash", async () =>
                    {
                        if (!await Dialog(T("删除资源", "Delete resource"), Label(item.Name), T("删除", "Delete"))) return;
                        model.Resources.Delete(Settings, instance, resourceKind, item);
                        Render();
                    }))));
            }
        }

        var kindAtRender = resourceKind;
        DragDrop.SetAllowDrop(page, true);
        if (pageDrop is not null) page.RemoveHandler(DragDrop.DropEvent, pageDrop);
        if (pageDrag is not null) page.RemoveHandler(DragDrop.DragOverEvent, pageDrag);
        pageDrag = (_, eventArgs) =>
        {
            eventArgs.DragEffects = !model.Busy && eventArgs.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            eventArgs.Handled = true;
        };
        pageDrop = async (_, eventArgs) =>
        {
            eventArgs.Handled = true;
            if (section != Section.Resources || model.Busy || resourceKind != kindAtRender) return;
            await ImportResources(instance, (eventArgs.DataTransfer.TryGetFiles() ?? [])
                .Select(x => x.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToArray());
        };
        page.AddHandler(DragDrop.DragOverEvent, pageDrag);
        page.AddHandler(DragDrop.DropEvent, pageDrop);

        page.Children.Add(Label("Modrinth", Pale, 17, FontWeight.SemiBold, new(0, 10, 0, 0)));
        if (resourceKind == ResourceKind.Mod && instance.Loader == LoaderKind.Vanilla)
        {
            page.Children.Add(Label(T("搜索模组需要选择带加载器的版本。", "Select a version with a loader to search for mods."), Muted));
            return;
        }
        var query = new TextBox { Text = modrinthQuery, PlaceholderText = T("搜索兼容资源", "Search compatible projects") };
        var search = Button(T("搜索", "Search"), async () =>
        {
            modrinthQuery = query.Text ?? "";
            await model.RunAsync(async (_, token) =>
                searchResults = await model.Resources.SearchAsync(instance, kindAtRender, modrinthQuery, token));
            if (searchResults.Length == 0 && model.Message is null) model.Post(T("没有找到兼容资源", "No compatible projects found"));
        }, "accent", "search");
        query.KeyDown += (_, e) => { if (e.Key == Key.Enter && search.IsEnabled) search.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent)); };
        page.Children.Add(Bar(query, search));
        foreach (var item in searchResults)
            page.Children.Add(Item(item.Description, item.Title,
                Button(T("选择版本", "Versions"), () => InstallResource(instance, kindAtRender, item), icon: "download")));
    }

    private EventHandler<DragEventArgs>? pageDrop;
    private EventHandler<DragEventArgs>? pageDrag;

    private async Task ImportResources(InstanceConfig instance, string[] paths)
    {
        var kind = resourceKind;
        if (paths.Length == 0) return;
        await model.RunAsync(async (_, token) =>
        {
            foreach (var path in paths)
                await model.Resources.ImportAsync(Settings, instance, kind, path, token);
            model.Post(T($"已导入 {paths.Length} 个资源", $"Imported {paths.Length} resource(s)"));
        });
    }

    private async Task InstallResource(InstanceConfig instance, ResourceKind kind, ResourceProject project, LocalResource? replace = null)
    {
        ResourceVersion[] options = [];
        await model.RunAsync(async (_, token) => options = await model.Resources.VersionsAsync(instance, kind, project.Id, token));
        if (options.Length == 0)
        {
            if (model.Message is null) model.Post(T("没有兼容版本", "No compatible versions"));
            return;
        }
        var versionsBox = new ComboBox { ItemsSource = options.Select(x => $"{x.Number}  ·  {x.Name}").ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (!await Dialog(project.Title, Field(T("兼容版本", "Compatible version"), versionsBox))) return;

        ResourceInstallItem[] plan = [];
        await model.RunAsync(async (_, token) => plan = await model.Resources.PlanAsync(instance, kind, project, options[versionsBox.SelectedIndex], token));
        if (plan.Length == 0) return;
        var stack = new StackPanel { Spacing = 8 };
        foreach (var item in plan)
            stack.Children.Add(Label($"{item.Title}  /  {item.Version.Number}  /  " +
                (item.Optional ? T("可选", "Optional") : T("必需", "Required"))));
        var optional = new CheckBox { Content = T("同时安装可选依赖", "Include optional dependencies"), IsVisible = plan.Any(x => x.Optional) };
        stack.Children.Add(optional);
        if (!await Dialog(T("安装资源", "Install resources"), stack, T("安装", "Install"))) return;
        var selected = plan.Where(x => !x.Optional || optional.IsChecked == true).ToArray();
        await model.RunAsync(async (progress, token) =>
        {
            await model.Resources.InstallAsync(Settings, instance, selected, progress, token, replace);
            model.Post(T("资源安装完成", "Resources installed"));
        });
    }

    private string ResourceName(ResourceKind kind) => kind switch
    {
        ResourceKind.Mod => T("模组", "Mods"),
        ResourceKind.ResourcePack => T("资源包", "Resource packs"),
        _ => T("光影", "Shaders")
    };

    private void AccountsPage()
    {
        Heading(T("账户", "Accounts"), Row(
            Button(T("添加离线账户", "Add offline account"), AddOffline, icon: "plus"),
            Button(T("Microsoft 登录", "Microsoft sign-in"), Microsoft, "accent", "user")));
        if (model.State.Accounts.Length == 0) page.Children.Add(Empty(T("暂无账户", "No accounts"), "user"));
        foreach (var account in model.State.Accounts)
        {
            var active = account.Id == model.CurrentAccount?.Id;
            var commands = Row();
            if (!active) commands.Children.Add(Button(T("选用", "Select"), () => model.SelectAccount(account.Id), "accent", "check"));
            if (account.Kind == AccountKind.Microsoft)
                commands.Children.Add(Button(T("重新登录", "Sign in again"), Microsoft));
            commands.Children.Add(ActionIcon(T("移除账户", "Remove account"), "trash", async () =>
            {
                if (!await Dialog(T("移除账户", "Remove account"), Label(account.Name), T("移除", "Remove"))) return;
                await model.RunAsync(async (_, token) =>
                {
                    await model.Accounts.RemoveAsync(account, Settings.MicrosoftClientId, token);
                    model.RemoveAccount(account);
                });
            }));
            page.Children.Add(Item((account.Kind == AccountKind.Offline ? T("离线档案", "Offline profile") : "Microsoft")
                + (active ? T("  /  当前账户", "  /  Selected") : ""), account.Name, commands));
        }
    }

    private async Task AddOffline()
    {
        var name = new TextBox { MaxLength = 16 };
        if (await Dialog(T("添加离线账户", "Add offline account"), Field(T("玩家名称", "Player name"), name)))
            model.AddAccount(model.Accounts.Offline(name.Text ?? ""));
    }

    private async Task Microsoft()
    {
        if (string.IsNullOrWhiteSpace(Settings.MicrosoftClientId))
        {
            Navigate(Section.Settings);
            model.Post(T("请先填写 Microsoft Client ID。", "Set a Microsoft Client ID first."), error: true);
            return;
        }
        Window? codeWindow = null;
        var complete = false;
        await model.RunAsync(async (_, token) =>
        {
            try
            {
                var account = await model.Accounts.SignInAsync(Settings.MicrosoftClientId, new Progress<DevicePrompt>(prompt =>
                {
                    codeWindow = new Window { Title = "Microsoft", Width = 430, Height = 205, CanResize = false,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner };
                    codeWindow.Closed += (_, _) => { if (!complete) model.Cancel(); };
                    var body = Stack(12, Label(T("在浏览器中输入代码", "Enter this code in the browser"), Pale, 17, FontWeight.SemiBold),
                        Label(prompt.Code, Blue, 24, FontWeight.SemiBold),
                        Row(Button(T("打开浏览器", "Open browser"), () => Open(prompt.Url), "accent", available: true),
                            Button(T("复制代码", "Copy code"), async () => { if (Clipboard is { } clipboard) await clipboard.SetTextAsync(prompt.Code); }, available: true),
                            Button(T("取消", "Cancel"), () => codeWindow.Close(), available: true)));
                    body.Margin = new(19);
                    codeWindow.Content = body;
                    codeWindow.Show(this);
                    try { Open(prompt.Url); }
                    catch (Exception) { }
                }), token);
                model.AddAccount(account);
                model.Post(T("Microsoft 登录成功", "Microsoft sign-in complete"));
            }
            finally
            {
                complete = true;
                codeWindow?.Close();
            }
        });
    }

    private void SettingsPage()
    {
        Heading(T("设置", "Settings"));
        page.Children.Add(AppearanceSettings());
        var titleLabel = T("启动器标题", "Launcher title");
        var title = new TextBox { Text = LauncherTitle, PlaceholderText = DefaultLauncherTitle };
        Avalonia.Automation.AutomationProperties.SetName(title, titleLabel);
        title.TextChanged += (_, _) =>
        {
            var current = title.Text ?? "";
            var limited = LimitTitle(current);
            if (current == limited) return;
            var caret = Math.Min(title.CaretIndex, limited.Length);
            title.Text = limited;
            title.CaretIndex = caret;
        };
        page.Children.Add(Field(titleLabel, title));
        var (memoryPanel, readMemory) = MemorySettings();
        page.Children.Add(memoryPanel);
        var directory = new TextBox { Text = Settings.GameDirectory };
        var pick = ActionIcon(T("选择游戏目录", "Choose game directory"), "folder", async () =>
        {
            var folder = (await StorageProvider.OpenFolderPickerAsync(new()
                { Title = T("选择游戏目录", "Choose game directory"), AllowMultiple = false })).FirstOrDefault();
            if (folder?.TryGetLocalPath() is { } value) directory.Text = value;
        });
        var language = new ComboBox { ItemsSource = new[] { "简体中文", "English" }, SelectedIndex = model.Chinese ? 0 : 1, HorizontalAlignment = HorizontalAlignment.Stretch };
        var mirror = new CheckBox { Content = T("启用 BMCLAPI 镜像", "Enable the BMCLAPI mirror"), IsChecked = Settings.UseMirror };
        var threads = new NumericUpDown { Minimum = 1, Maximum = 32, Value = Settings.ParallelDownloads, Increment = 1 };
        var client = new TextBox { Text = Settings.MicrosoftClientId, PlaceholderText = "00000000-0000-0000-0000-000000000000" };
        settingsSave = Button(T("保存设置", "Save settings"), async () =>
        {
            if (model.Busy) return;
            var path = directory.Text?.Trim() ?? "";
            if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException(T("请输入完整游戏目录。", "Enter the absolute game directory."));
            path = System.IO.Path.GetFullPath(path);
            var id = client.Text?.Trim();
            if (!string.IsNullOrEmpty(id) && !Guid.TryParse(id, out _)) throw new ArgumentException(T("Client ID 必须为有效的 GUID。", "Client ID must be a valid GUID."));
            if (!string.Equals(path, Settings.GameDirectory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                model.State.Instances.Length > 0)
            {
                if (!await Dialog(T("切换游戏目录", "Change game directory"),
                    Label(T("切换后，原目录中的版本和存档仍保留。新目录中的版本需要重新安装。",
                        "The old directory retains its versions and saves. Install the versions again in the new directory.")))) return;
                model.SwitchGameDirectory(path);
            }
            var selectedLanguage = language.SelectedIndex == 1 ? "en" : "zh-CN";
            var languageChanged = selectedLanguage != Settings.Language;
            model.SaveSettings(Settings with { GameDirectory = path, Language = selectedLanguage,
                UseMirror = mirror.IsChecked == true, ParallelDownloads = (int)(threads.Value ?? 8),
                MicrosoftClientId = string.IsNullOrEmpty(id) ? null : id,
                LauncherTitle = LimitTitle(title.Text?.Trim() ?? ""), MemoryAllocation = readMemory() });
            UpdateLauncherTitle();
            title.Text = LauncherTitle;
            model.Post(T("设置已保存", "Settings saved"));
            if (languageChanged) Render();
        }, "accent", "check");
        page.Children.Add(Field(T("游戏目录", "Game directory"), Bar(directory, pick)));
        page.Children.Add(Field(T("显示语言", "Display language"), language));
        page.Children.Add(Field(T("并发下载数", "Concurrent downloads"), threads));
        page.Children.Add(mirror);
        page.Children.Add(Field("Microsoft Client ID", client));
        page.Children.Add(Row(settingsSave,
            Button(T("打开日志目录", "Open log directory"), () => Open(model.Paths.Logs, true), icon: "folder", available: true),
            Button(T("运行日志", "Game log"), ShowGameLog, icon: "file", available: true)));
    }
}
