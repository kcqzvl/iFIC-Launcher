using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
    private bool microsoftSignInExpanded;
    private bool showCustomMicrosoftSignIn;

    private void DownloadsPage()
    {
        var refreshTitle = Label(T("刷新版本", "Refresh versions"));
        var refresh = Button(T("刷新版本", "Refresh versions"), RefreshDownloadVersionsAsync, "accent", available: true);
        refresh.Content = Inline(8, Icon("download", 16), refreshTitle);
        Heading(T("下载", "Downloads"), refresh);
        var search = new TextBox { PlaceholderText = T("搜索版本", "Filter versions"), Text = gameQuery, IsEnabled = versions.Length > 0 };
        InlineEdit.TrackDraft(search, T("回车确认，Esc 撤销本次筛选。", "Enter to keep the filter, Esc to revert it."));
        var error = Label(T("无法刷新版本，请重试。", "Could not refresh versions. Try again."), 13);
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
                }, Label(entries.Length.ToString("N0", model.Language.Culture), 12)), 8));

                void Append()
                {
                    items.Children.Remove(more);
                    if (entries.Length == 0)
                    {
                    items.Children.Add(Label(versions.Length == 0 && versionRefresh is not null
                        ? T("正在加载版本…", "Loading versions…") : T("暂无版本", "No versions available")));
                        return;
                    }
                    foreach (var version in entries.Skip(displayed).Take(40))
                    {
                        var row = Button("", () => ConfigureInstance(version), available: true);
                        StyleDownloadRow(row);
                        row.Content = Bar(Label(version.Id, 14), Icon("download", 15));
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
        var setSuggestedName = InlineEdit.TrackDraft(name, InlineSaveHint);
        var loaders = new ComboBox { ItemsSource = Enum.GetValues<LoaderKind>().Select(LoaderName).ToArray(), SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var builds = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        var note = Label("", 12);
        var apiChoices = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        var apiTitle = Label("", 13);
        var apiNote = Label("", 12);
        var apiField = Stack(5, apiTitle, apiChoices, apiNote);
        apiField.IsVisible = false;
        Button? create = null;
        LoaderVersion[] available = [];
        ResourceVersion[] apiVersions = [];
        CancellationTokenSource? listing = null;
        loaders.SelectionChanged += async (_, _) =>
        {
            listing?.Cancel();
            var loader = (LoaderKind)Math.Max(0, loaders.SelectedIndex);
            var request = new CancellationTokenSource();
            listing = request;
            setSuggestedName(loader == LoaderKind.Vanilla ? game.Id : $"{game.Id} {LoaderName(loader)}");
            builds.IsEnabled = false;
            builds.ItemsSource = null;
            var api = LauncherViewModel.LoaderApi(loader);
            apiField.IsVisible = api.HasValue;
            apiTitle.Text = api?.Title;
            Avalonia.Automation.AutomationProperties.SetName(apiChoices, api?.Title ?? "");
            apiChoices.IsEnabled = false;
            apiChoices.ItemsSource = null;
            apiNote.Text = "";
            available = [];
            apiVersions = [];
            UpdateCreate();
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
                if (api is { } companion && available.Length != 0)
                    await LoadApiAsync(loader, companion.Slug, request);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (ReferenceEquals(listing, request))
                    note.Text = T("无法加载可用的加载器版本。", "Could not load available loader versions.") + " " + model.DescribeError(error);
            }
            finally
            {
                if (ReferenceEquals(listing, request))
                {
                    listing = null;
                    UpdateCreate();
                }
                request.Dispose();
            }
        };
        builds.SelectionChanged += (_, _) => UpdateCreate();
        var content = Stack(12, Field(T("游戏版本", "Game version"), Label(game.Id)),
            Field(T("版本名称", "Version name"), name), Field(T("加载器", "Loader"), loaders),
            Field(T("加载器版本", "Loader version"), builds), apiField, note);
        var accepted = await Dialog(T("新建版本", "New version"), content, T("创建并安装", "Create and install"),
            button => { create = button; UpdateCreate(); });
        if (listing is { } pending)
        {
            listing = null;
            pending.Cancel();
        }
        if (!accepted) return;
        var kind = (LoaderKind)loaders.SelectedIndex;
        var loaderVersion = builds.SelectedIndex >= 0 ? available[builds.SelectedIndex] : null;
        var apiIndex = apiChoices.SelectedIndex - 1;
        var instance = model.Instances.Create(name.Text ?? "", game, kind, loaderVersion) with
        {
            LoaderApiVersion = (uint)apiIndex < apiVersions.Length ? apiVersions[apiIndex].Id : null
        };
        model.AddInstance(instance);
        Navigate(Section.Home);
        await model.InstallAsync(instance);

        void UpdateCreate()
        {
            if (create is not null)
                create.IsEnabled = listing is null && (loaders.SelectedIndex == (int)LoaderKind.Vanilla || builds.SelectedIndex >= 0);
        }

        async Task LoadApiAsync(LoaderKind loader, string slug, CancellationTokenSource request)
        {
            apiNote.Text = T("正在检查兼容版本…", "Checking compatibility…");
            try
            {
                var target = new InstanceConfig(Guid.Empty, game.Id, game.Id, loader, available[0].Id);
                var versions = await model.Resources.VersionsAsync(target, ResourceKind.Mod, slug, request.Token);
                if (!ReferenceEquals(listing, request)) return;
                apiVersions = versions;
                apiChoices.ItemsSource = new[] { T("不安装", "Do not install") }.Concat(versions.Select(version => version.Number)).ToArray();
                apiChoices.SelectedIndex = versions.Length == 0 ? 0 : 1;
                apiChoices.IsEnabled = versions.Length != 0;
                apiNote.Text = versions.Length == 0 ? T("暂无兼容版本", "No compatible versions") : "";
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (!ReferenceEquals(listing, request)) return;
                apiNote.Text = T("配套组件版本加载失败。", "Could not load companion versions.") + " " + model.DescribeError(error);
            }
        }
    }

    private void ExtensionsPage()
    {
        Heading(T("拓展", "Extensions"));
        var title = T("允许拖动悬浮窗", "Allow dragging status pop-ups");
        var toggle = new ToggleSwitch
        {
            IsChecked = Settings.StatusPopupDraggable,
            OnContent = T("开启", "On"),
            OffContent = T("关闭", "Off")
        };
        Avalonia.Automation.AutomationProperties.SetName(toggle, title);
        toggle.IsCheckedChanged += (_, _) =>
        {
            var value = toggle.IsChecked == true;
            if (value == Settings.StatusPopupDraggable) return;
            try { model.SetStatusPopupDraggable(value); }
            catch (Exception error)
            {
                toggle.IsChecked = Settings.StatusPopupDraggable;
                model.Report(error);
            }
        };
        page.Children.Add(Panel(Bar(Label(title, 15, FontWeight.SemiBold), toggle)));
        page.Children.Add(Label(T("持续更新中......", "More updates coming......")));
    }

    private void AccountsPage()
    {
        Heading(T("账户", "Accounts"), Row(
            Button(T("添加离线账户", "Add offline account"), AddOffline, icon: "plus"),
            Button(T("添加正版账号", "Add Microsoft account"), Microsoft, "accent", "user")));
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
        InlineEdit.TrackDraft(name, InlineSaveHint);
        if (await Dialog(T("添加离线账户", "Add offline account"), Field(T("玩家名称", "Player name"), name)))
            model.AddAccount(model.Accounts.Offline(name.Text ?? ""));
    }

    private async Task Microsoft()
    {
        var method = Settings.MicrosoftSignIn;
        var client = AccountService.ClientIdForSignIn(Settings);
        if (client is null)
        {
            if (method == MicrosoftSignInMethod.ClientId)
            {
                var message = T("请填写具备 Minecraft 登录权限的自定义 Client ID。",
                    "Enter a custom Client ID with permission to sign in to Minecraft.");
                if (await Dialog(T("添加正版账号", "Add Microsoft account"), Label(message),
                    T("配置 Client ID", "Configure Client ID")))
                {
                    microsoftSignInExpanded = showCustomMicrosoftSignIn = true;
                    Navigate(Section.Settings);
                }
            }
            else
                model.Post(T("此构建尚未启用微软正版登录。", "Microsoft sign-in is unavailable in this build."));
            return;
        }
        if (method != MicrosoftSignInMethod.DeviceCode)
        {
            var useDeviceCode = false;
            await model.RunAsync(async (_, token) =>
            {
                using var browser = CancellationTokenSource.CreateLinkedTokenSource(token);
                var prompt = new Window { Title = T("微软登录", "Microsoft sign-in"), Width = 445, SizeToContent = SizeToContent.Height,
                    CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var body = Stack(12,
                    Label(T("在浏览器中完成微软登录", "Complete Microsoft sign-in in your browser"), 17, FontWeight.SemiBold),
                    Row(Button(T("改用设备码", "Use a device code"), () =>
                    {
                        useDeviceCode = true;
                        browser.Cancel();
                    }, "accent", available: true),
                    Button(T("取消", "Cancel"), () => browser.Cancel(), available: true)));
                body.Margin = new(19);
                prompt.Content = body;
                void CancelOnClose(object? sender, EventArgs args) => browser.Cancel();
                prompt.Closed += CancelOnClose;
                try
                {
                    prompt.Show(this);
                    var account = await model.Accounts.SignInWithBrowserAsync(client, uri => OpenMicrosoftSignIn(uri, browser.Token), browser.Token);
                    model.AddAccount(account);
                    model.Post(T("Microsoft 登录成功", "Microsoft sign-in complete"));
                    Activate();
                }
                catch (OperationCanceledException) when (browser.IsCancellationRequested && !token.IsCancellationRequested)
                {
                    if (!useDeviceCode) model.Post(T("操作已取消", "Operation cancelled"));
                }
                finally
                {
                    prompt.Closed -= CancelOnClose;
                    prompt.Close();
                }
            }, "Microsoft browser");
            if (useDeviceCode) await MicrosoftDeviceCodeAsync(client);
            return;
        }
        await MicrosoftDeviceCodeAsync(client);
    }

    private async Task MicrosoftDeviceCodeAsync(string client)
    {
        Window? codeWindow = null;
        var complete = false;
        await model.RunAsync(async (_, token) =>
        {
            try
            {
                var account = await model.Accounts.SignInAsync(client, new Progress<DevicePrompt>(async prompt =>
                {
                    if (complete || token.IsCancellationRequested) return;
                    var window = new Window { Title = T("微软设备码登录", "Microsoft device sign-in"), Width = 430, SizeToContent = SizeToContent.Height, CanResize = false,
                        WindowStartupLocation = WindowStartupLocation.CenterOwner };
                    codeWindow = window;
                    window.Closed += (_, _) => { if (!complete) model.Cancel(); };
                    var hint = Label(T("在微软网页中输入设备码。", "Enter this device code on the Microsoft page."), 13);
                    var body = Stack(12, Label(T("设备码登录", "Device code sign-in"), 17, FontWeight.SemiBold),
                        Label(prompt.Code, 24, FontWeight.SemiBold),
                        hint,
                        Row(Button(T("打开浏览器", "Open browser"), () => Open(prompt.Url), "accent", available: true),
                            Button(T("复制代码", "Copy code"), CopyCodeAsync, available: true),
                            Button(T("取消", "Cancel"), () => window.Close(), available: true)));
                    body.Margin = new(19);
                    window.Content = body;
                    window.Show(this);
                    await CopyCodeAsync();
                    if (complete || token.IsCancellationRequested) return;
                    try { Open(prompt.Url); }
                    catch (Exception) { }

                    async Task CopyCodeAsync()
                    {
                        try
                        {
                            if (Clipboard is not { } clipboard) return;
                            await clipboard.SetTextAsync(prompt.Code);
                            hint.Text = T("设备码已复制，请在微软网页粘贴。",
                                "Device code copied. Paste it on the Microsoft page.");
                        }
                        catch (Exception)
                        {
                            hint.Text = T("剪贴板暂不可用，请在微软网页输入设备码。",
                                "Clipboard unavailable. Enter the code on the Microsoft page.");
                        }
                    }
                }), token);
                model.AddAccount(account);
                model.Post(T("Microsoft 登录成功", "Microsoft sign-in complete"));
            }
            finally
            {
                complete = true;
                codeWindow?.Close();
            }
        }, "Microsoft device");
    }

    private void SettingsPage(LauncherSettings? settingsDraft)
    {
        var draft = settingsDraft ?? Settings;
        Heading(T("设置", "Settings"));
        page.Children.Add(AppearanceSettings());
        var versionIsolation = new ToggleSwitch
        {
            IsChecked = draft.VersionIsolation,
            OnContent = T("开启", "On"),
            OffContent = T("关闭", "Off")
        };
        var isolationLabel = T("版本隔离", "Version isolation");
        Avalonia.Automation.AutomationProperties.SetName(versionIsolation, isolationLabel);
        page.Children.Add(Panel(Bar(Stack(4, Label(isolationLabel, 15, FontWeight.SemiBold),
            Label(T("开启后，各版本使用独立的存档和模组目录。关闭后共用游戏目录。",
                "Use separate saves and mods for each version, or share the game directory."), 12)), versionIsolation)));
        var titleLabel = T("启动器标题", "Launcher title");
        var title = new TextBox { Text = settingsDraft?.LauncherTitle ?? LauncherTitle, PlaceholderText = DefaultLauncherTitle };
        Avalonia.Automation.AutomationProperties.SetName(title, titleLabel);
        InlineEdit.Bind(title, InlineSaveHint, () => SaveField(() =>
        {
            var value = LimitTitle(title.Text?.Trim() ?? "");
            if (value != (Settings.LauncherTitle ?? "")) model.SaveSettings(Settings with { LauncherTitle = value });
            UpdateLauncherTitle();
            title.Text = LauncherTitle;
        }), () => title.Text = LauncherTitle);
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
        var (memoryPanel, readMemory) = MemorySettings(draft.MemoryAllocation);
        page.Children.Add(memoryPanel);
        var directory = new TextBox { Text = draft.GameDirectory };
        InlineEdit.Bind(directory, InlineSaveHint, () => SaveField(() =>
        {
            var path = NormalizeGameDirectory(directory.Text);
            if (!LocalVersions.SameDirectory(path, Settings.GameDirectory))
                model.SaveSettings(Settings with { GameDirectory = path });
            directory.Text = Settings.GameDirectory;
        }), () => directory.Text = Settings.GameDirectory);
        var pick = ActionIcon(T("选择游戏目录", "Choose game directory"), "folder", async () =>
        {
            var folder = (await StorageProvider.OpenFolderPickerAsync(new()
                { Title = T("选择游戏目录", "Choose game directory"), AllowMultiple = false })).FirstOrDefault();
            if (folder?.TryGetLocalPath() is { } value)
            {
                directory.Text = value;
                directory.Focus();
                directory.CaretIndex = value.Length;
            }
        });
        var languageLabel = T("显示语言", "Display language");
        var language = new ComboBox
        {
            ItemsSource = InterfaceLanguage.Options, SelectedItem = model.Language,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        Avalonia.Automation.AutomationProperties.SetName(language, languageLabel);
        var mirror = new CheckBox { Content = T("启用 BMCLAPI 镜像", "Enable the BMCLAPI mirror"), IsChecked = draft.UseMirror };
        var threadsLabel = T("并发下载数", "Concurrent downloads");
        var threads = new InlineNumber(InlineSaveHint)
        {
            Minimum = 1, Maximum = 32, Value = draft.ParallelDownloads,
            ShowButtonSpinner = false, AllowSpin = false, NumberFormat = model.Language.Culture.NumberFormat,
            SavedValue = () => Settings.ParallelDownloads
        };
        Avalonia.Automation.AutomationProperties.SetName(threads, threadsLabel);
        threads.Save = () => SaveField(() =>
        {
            var value = (int)(threads.Value ?? Settings.ParallelDownloads);
            if (value != Settings.ParallelDownloads) model.SaveSettings(Settings with { ParallelDownloads = value });
            threads.Value = value;
        });
        var (signInPanel, readSignIn) = MicrosoftSignInSettings(draft);
        settingsSave = Button(T("保存设置", "Save settings"), () =>
        {
            if (model.Busy) return;
            var edited = ReadDraft();
            var path = NormalizeGameDirectory(edited.GameDirectory);
            var method = edited.MicrosoftSignIn;
            var id = method == MicrosoftSignInMethod.ClientId ? edited.MicrosoftClientId?.Trim() : Settings.MicrosoftClientId;
            if (string.IsNullOrWhiteSpace(id)) id = null;
            if (method == MicrosoftSignInMethod.ClientId) id = ValidateClientId(id);
            model.SaveSettings(edited with
            {
                GameDirectory = path, MicrosoftClientId = id,
                LauncherTitle = LimitTitle(edited.LauncherTitle?.Trim() ?? "")
            });
            UpdateLauncherTitle();
            title.Text = LauncherTitle;
            model.Post(T("设置已保存", "Settings saved"));
        }, "accent", "check");
        var directoryLabel = T("游戏目录", "Game directory");
        Avalonia.Automation.AutomationProperties.SetName(directory, directoryLabel);
        page.Children.Add(Field(directoryLabel, Bar(directory, pick)));
        page.Children.Add(Field(languageLabel, language));
        page.Children.Add(Field(threadsLabel, threads));
        page.Children.Add(mirror);
        page.Children.Add(signInPanel);
        page.Children.Add(Row(settingsSave,
            Button(T("打开日志目录", "Open log directory"), () => Open(model.Paths.Logs, true), icon: "folder", available: true),
            Button(T("运行日志", "Game log"), ShowGameLog, icon: "file", available: true)));
        language.SelectionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (section != Section.Settings || !language.IsAttachedToVisualTree() ||
                language.SelectedItem is not InterfaceLanguage selected || selected == model.Language) return;
            var edited = ReadDraft();
            try { model.SetLanguage(selected); }
            catch (Exception error)
            {
                language.SelectedItem = model.Language;
                model.Report(error);
                return;
            }
            Render(edited);
        }, DispatcherPriority.Input);

        LauncherSettings ReadDraft()
        {
            var (method, clientId) = readSignIn();
            return Settings with
            {
                GameDirectory = directory.Text ?? "", LauncherTitle = title.Text ?? "",
                UseMirror = mirror.IsChecked == true, ParallelDownloads = (int)(threads.Value ?? 8),
                MicrosoftSignIn = method, MicrosoftClientId = clientId,
                MemoryAllocation = readMemory(), VersionIsolation = versionIsolation.IsChecked == true
            };
        }
    }

    private string InlineSaveHint => T("回车保存，Esc 取消。", "Enter to save, Esc to cancel.");

    private bool SaveField(Action save)
    {
        if (model.Busy) return false;
        try { save(); return true; }
        catch (Exception error) { model.Report(error); return false; }
    }

    private string ValidateClientId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException(T("请输入 Microsoft Client ID。", "Enter a Microsoft Client ID."));
        return AccountService.NormalizeClientId(id)
            ?? throw new ArgumentException(T("Client ID 必须为有效的 GUID。", "Client ID must be a valid GUID."));
    }

    private string NormalizeGameDirectory(string? text)
    {
        var path = text?.Trim() ?? "";
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException(T("请输入完整游戏目录。", "Enter the absolute game directory."));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private (Control View, Func<(MicrosoftSignInMethod Method, string? ClientId)> Read) MicrosoftSignInSettings(LauncherSettings draft)
    {
        var browserName = T("微软浏览器登录", "Microsoft browser sign-in");
        var deviceName = T("设备码登录", "Device code sign-in");
        var customName = T("Client ID 登录", "Client ID sign-in");
        var configure = showCustomMicrosoftSignIn;
        showCustomMicrosoftSignIn = false;
        var method = configure ? MicrosoftSignInMethod.ClientId : draft.MicrosoftSignIn;
        var device = new RadioButton { GroupName = "MicrosoftSignIn", Content = deviceName, IsChecked = method == MicrosoftSignInMethod.DeviceCode };
        var custom = new RadioButton { GroupName = "MicrosoftSignIn", Content = customName, IsChecked = method == MicrosoftSignInMethod.ClientId };
        var browser = new RadioButton { GroupName = "MicrosoftSignIn", Content = browserName, IsChecked = device.IsChecked != true && custom.IsChecked != true };
        var summary = Label("", 12);
        var client = new TextBox
        {
            Text = draft.MicrosoftClientId, PlaceholderText = T("自定义应用的 Client ID", "Custom app client ID")
        };
        Avalonia.Automation.AutomationProperties.SetName(client, "Microsoft Client ID");
        InlineEdit.Bind(client, InlineSaveHint, () => SaveField(() =>
        {
            var id = ValidateClientId(client.Text);
            if (id != Settings.MicrosoftClientId) model.SaveSettings(Settings with { MicrosoftClientId = id });
            client.Text = Settings.MicrosoftClientId;
        }), () => client.Text = Settings.MicrosoftClientId);
        var clientField = new DisclosureBody(Field("Microsoft Client ID", client), custom.IsChecked == true);
        browser.IsCheckedChanged += (_, _) => UpdateSummary();
        device.IsCheckedChanged += (_, _) => UpdateSummary();
        custom.IsCheckedChanged += (_, _) =>
        {
            clientField.SetExpanded(custom.IsChecked == true);
            UpdateSummary();
        };
        UpdateSummary();
        var choices = Stack(6, browser, device, custom, clientField);
        choices.Margin = new(10, 4, 0, 0);
        var panel = Panel(Disclosure(T("正版登录方式", "Microsoft sign-in"), choices,
            microsoftSignInExpanded, open => microsoftSignInExpanded = open, summary), 8);
        if (configure) Dispatcher.UIThread.Post(() => client.Focus(), DispatcherPriority.Loaded);
        return (panel, () => (Selected(), client.Text));

        MicrosoftSignInMethod Selected() => custom.IsChecked == true ? MicrosoftSignInMethod.ClientId
            : device.IsChecked == true ? MicrosoftSignInMethod.DeviceCode : MicrosoftSignInMethod.Browser;

        void UpdateSummary() => summary.Text = Selected() switch
        {
            MicrosoftSignInMethod.ClientId => customName,
            MicrosoftSignInMethod.DeviceCode => deviceName,
            _ => browserName
        };
    }
}
