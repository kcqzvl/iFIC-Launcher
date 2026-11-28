using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed partial class LauncherWindow
{
    private enum VersionTab { Overview, Mods }
    private Guid detailsVersion;
    private VersionTab versionTab;
    private string modFilter = "";
    private readonly HashSet<string> selectedMods = new(StringComparer.Ordinal);

    private void OpenVersionDetails(InstanceConfig instance)
    {
        detailsVersion = instance.Id;
        versionTab = VersionTab.Overview;
        modFilter = "";
        selectedMods.Clear();
        Navigate(Section.VersionDetails);
    }

    private void VersionDetails()
    {
        var instance = model.Versions.FirstOrDefault(version => version.Id == detailsVersion);
        var back = ActionIcon(T("返回版本选择", "Back to versions"), "chevron-left", () =>
        {
            Navigate(Section.Instances);
            return Task.CompletedTask;
        });
        back.IsEnabled = true;
        back.VerticalAlignment = VerticalAlignment.Center;
        var heading = T("版本设置", "Version settings");
        page.Children.Add(Inline(10, back, Label(heading, 27)));
        if (instance is null)
        {
            page.Children.Add(Empty(T("此版本已找不到", "This version is no longer available"), "boxes"));
            return;
        }

        var tabs = Stack(6,
            Tab(T("概览", "Overview"), "boxes", VersionTab.Overview),
            Tab(T("Mod 管理", "Mod management"), "puzzle", VersionTab.Mods));
        var navigationPanel = Panel(tabs, 8);
        navigationPanel.VerticalAlignment = VerticalAlignment.Top;
        var summary = Panel(Stack(4, VersionNameEditor(instance), Label(Describe(instance), 12)));
        var content = Stack(12, summary, versionTab == VersionTab.Overview ? VersionOverview(instance) : ModManagement(instance));
        var body = new Grid { ColumnDefinitions = new("146,*"), ColumnSpacing = 14 };
        Place(body, navigationPanel, 0, 0);
        Place(body, content, 0, 1);
        page.Children.Add(body);

        Button Tab(string title, string icon, VersionTab tab)
        {
            var button = Button(title, () =>
            {
                if (versionTab == tab) return;
                versionTab = tab;
                scroll.StopWheel();
                scroll.Offset = default;
                Render();
            }, tab == versionTab ? "accent" : null, icon, available: true);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            AutomationProperties.SetName(button, title);
            return button;
        }
    }

    private Control VersionNameEditor(InstanceConfig instance)
    {
        var name = Label(instance.Name, 18, FontWeight.SemiBold);
        var editor = new TextBox { IsVisible = false, MaxLength = 80 };
        AutomationProperties.SetName(editor, T("版本名称", "Version name"));
        var title = new Button
        {
            Content = name, Template = AcrylicSurface.ButtonTemplate, Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left, Padding = default,
            Cursor = new Cursor(StandardCursorType.Hand), IsEnabled = !model.Busy
        };
        var rename = T("修改版本名", "Rename version");
        AutomationProperties.SetName(title, rename);
        ToolTip.SetTip(title, rename);
        title.Click += (_, _) =>
        {
            editor.Text = name.Text;
            editor.IsVisible = true;
            title.IsVisible = false;
            editor.Focus();
            editor.SelectAll();
        };
        InlineEdit.Bind(editor, InlineSaveHint, () =>
        {
            if (!SaveField(() =>
            {
                var value = InstanceService.ValidateName(editor.Text ?? "");
                if (value != name.Text) model.UpdateInstance(instance with { Name = value });
                name.Text = value;
            })) return false;
            CloseEditor();
            return true;
        }, CloseEditor);
        return new Grid { Children = { title, editor } };

        void CloseEditor()
        {
            editor.Text = name.Text;
            InlineEdit.Finish(editor);
            editor.IsVisible = false;
            title.IsVisible = true;
        }
    }

    private Control VersionOverview(InstanceConfig instance)
    {
        var folder = model.Instances.GameFolder(Settings, instance);
        var shortcuts = Row(
            Button(T("版本文件夹", "Version folder"), () => Open(folder, true), icon: "folder", available: true),
            Button(T("存档文件夹", "Saves folder"), () => Open(SafePath.Under(folder, "saves"), true), icon: "folder", available: true),
            Button(T("Mod 文件夹", "Mod folder"), () => Open(SafePath.Under(folder, "mods"), true), icon: "folder", available: true),
            Button(T("截图文件夹", "Screenshots folder"), () => Open(SafePath.Under(folder, "screenshots"), true), icon: "folder", available: true));
        var active = instance.Id == model.CurrentInstance?.Id;
        var select = Button(active ? T("当前选中", "Selected") : T("选用", "Select"), () => model.SelectInstance(instance.Id), "accent", "check");
        select.IsEnabled = !active && !model.Busy;
        var actions = Row(select,
            Button(T("编辑版本", "Edit version"), () => EditInstance(instance), icon: "edit"),
            Button(instance.Installed || instance.LocalVersion is not null ? T("修复", "Repair") : T("安装", "Install"),
                () => model.InstallAsync(instance), icon: "download"),
            Button(T("复制版本", "Duplicate version"), () => DuplicateInstance(instance), icon: "copy"));
        if (instance.LocalVersion is not { UseSourceFolder: true })
            actions.Children.Add(Button(T("删除版本", "Delete version"), () => DeleteInstance(instance), icon: "trash"));
        return Stack(12,
            Panel(Stack(10, Label(T("版本操作", "Version actions"), 15, FontWeight.SemiBold), actions)),
            Panel(Stack(10, Label(T("快捷方式", "Shortcuts"), 15, FontWeight.SemiBold), shortcuts)));
    }

    private Control ModManagement(InstanceConfig instance)
    {
        const ResourceKind kind = ResourceKind.Mod;
        var settings = Settings;
        LocalResource[] mods = [];
        string? readError = null;
        var filterName = T("搜索本地 Mod", "Search local mods");
        var filter = new TextBox { PlaceholderText = filterName, Text = modFilter };
        InlineEdit.TrackDraft(filter, T("回车确认，Esc 撤销本次筛选。", "Enter to keep the filter, Esc to revert it."));
        AutomationProperties.SetName(filter, filterName);
        var rows = new StackPanel { Spacing = 2 };
        var count = Label("", 12);
        var selectAll = new Button { Content = T("全选", "Select all") };
        AutomationProperties.SetName(selectAll, T("全选", "Select all"));
        var enable = Button(T("启用选中", "Enable selected"), () => ToggleSelected(true));
        var disable = Button(T("禁用选中", "Disable selected"), () => ToggleSelected(false));
        selectAll.Click += (_, _) =>
        {
            var visible = Filtered().ToArray();
            if (visible.All(mod => selectedMods.Contains(mod.Name)))
                selectedMods.ExceptWith(visible.Select(mod => mod.Name));
            else
                selectedMods.UnionWith(visible.Select(mod => mod.Name));
            RefreshRows();
        };
        var import = Button(T("从文件安装", "Install from file"), async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new()
            {
                Title = T("选择 Mod 文件", "Choose mod files"), AllowMultiple = true,
                FileTypeFilter = [new(T("Mod 文件", "Mod files")) { Patterns = ["*.jar", "*.jar.disabled"] }]
            });
            var paths = files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length == 0 || model.Busy) return;
            await model.RunAsync(async (_, token) =>
            {
                foreach (var path in paths)
                    await model.Resources.ImportAsync(settings, instance, kind, path, token);
                model.Post(T($"已安装 {paths.Length} 个 Mod", $"Installed {paths.Length} mods"));
            });
        }, icon: "plus");
        var download = Button(T("下载新 Mod", "Download mods"), () => FindMod(instance, settings), icon: "download");
        if (instance.Loader == LoaderKind.Vanilla)
        {
            download.IsEnabled = false;
            ToolTip.SetShowOnDisabled(download, true);
            ToolTip.SetTip(download, T("下载兼容 Mod 需要带加载器的版本。", "A mod loader is required to find compatible mods."));
        }
        var toolbar = Panel(Row(
            Button(T("打开文件夹", "Open folder"), () => Open(model.Resources.Folder(settings, instance, kind), true), icon: "folder", available: true),
            import, download, Button(T("刷新 Mod", "Refresh mods"), RefreshMods, icon: "refresh"), selectAll, enable, disable));
        filter.TextChanged += (_, _) => { modFilter = filter.Text ?? ""; RefreshRows(); };
        RefreshMods();
        return Stack(10, filter, toolbar, Panel(Stack(8, count, rows)));

        void RefreshMods()
        {
            try
            {
                mods = model.Resources.Local(settings, instance, kind);
                selectedMods.IntersectWith(mods.Select(mod => mod.Name));
                readError = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                mods = [];
                readError = T("无法读取 Mod 文件夹。", "Could not read the mod folder.") + " " + model.DescribeError(error);
            }
            RefreshRows();
        }

        IEnumerable<LocalResource> Filtered() => mods.Where(mod => mod.Name.Contains(modFilter.Trim(), StringComparison.OrdinalIgnoreCase));

        void UpdateActions()
        {
            enable.IsEnabled = !model.Busy && mods.Any(mod => !mod.Enabled && selectedMods.Contains(mod.Name));
            disable.IsEnabled = !model.Busy && mods.Any(mod => mod.Enabled && selectedMods.Contains(mod.Name));
            count.IsVisible = readError is null;
            count.Text = T($"共 {mods.Length} 个 Mod · 已选 {selectedMods.Count}", $"{mods.Length} mods · {selectedMods.Count} selected");
        }

        void RefreshRows()
        {
            rows.Children.Clear();
            foreach (var mod in Filtered())
            {
                var mark = new CheckBox { IsChecked = selectedMods.Contains(mod.Name), IsEnabled = !model.Busy };
                AutomationProperties.SetName(mark, mod.Name);
                mark.IsCheckedChanged += (_, _) =>
                {
                    if (mark.IsChecked == true) selectedMods.Add(mod.Name);
                    else selectedMods.Remove(mod.Name);
                    UpdateActions();
                };
                var info = Stack(3, Label(mod.Name, 14, FontWeight.SemiBold),
                    Label(mod.Enabled ? T("已启用", "Enabled") : T("已禁用", "Disabled"), 12));
                var item = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 8 };
                mark.VerticalAlignment = info.VerticalAlignment = VerticalAlignment.Center;
                Place(item, mark, 0, 0);
                Place(item, info, 0, 1);
                var actions = Row(Button(mod.Enabled ? T("禁用", "Disable") : T("启用", "Enable"),
                    () => ToggleMods([mod])));
                if (instance.Loader != LoaderKind.Vanilla)
                    actions.Children.Add(ActionIcon(T("从 Modrinth 更新", "Update from Modrinth"), "download",
                        () => UpdateMod(instance, settings, mod)));
                actions.Children.Add(ActionIcon(T("删除 Mod", "Delete mod"), "trash", async () =>
                {
                    if (await Dialog(T("删除 Mod", "Delete mod"), Label(mod.Name), T("删除", "Delete")))
                        await model.RunAsync((_, _) =>
                        {
                            model.Resources.Delete(settings, instance, kind, mod);
                            return Task.CompletedTask;
                        });
                }));
                Place(item, actions, 0, 2);
                rows.Children.Add(new Border { Child = item, Padding = new(0, 4) });
            }
            selectAll.IsEnabled = !model.Busy && rows.Children.Count > 0;
            if (rows.Children.Count == 0)
                rows.Children.Add(Label(readError ?? (mods.Length == 0 ? T("此版本暂无本地 Mod", "No local mods for this version")
                    : T("没有匹配的 Mod", "No matching mods"))));
            UpdateActions();
        }

        Task ToggleSelected(bool enabled) =>
            ToggleMods(mods.Where(mod => mod.Enabled != enabled && selectedMods.Contains(mod.Name)).ToArray());

        async Task ToggleMods(LocalResource[] changes)
        {
            await model.RunAsync((_, token) =>
            {
                foreach (var mod in changes)
                {
                    token.ThrowIfCancellationRequested();
                    model.Resources.Toggle(settings, instance, kind, mod);
                    if (selectedMods.Remove(mod.Name))
                        selectedMods.Add(mod.Enabled ? mod.Name + ".disabled" : mod.Name[..^".disabled".Length]);
                }
                return Task.CompletedTask;
            });
        }
    }

    private async Task FindMod(InstanceConfig instance, LauncherSettings settings)
    {
        var query = new TextBox { PlaceholderText = T("搜索 Modrinth", "Search Modrinth") };
        string? previousQuery = query.Text;
        var results = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = false };
        var note = Label(T("输入 Mod 名称后搜索。", "Enter a mod name to search."));
        ResourceProject[] projects = [];
        using var cancellation = new CancellationTokenSource();
        async Task Search()
        {
            var term = query.Text?.Trim();
            if (string.IsNullOrEmpty(term) || !query.IsEnabled) return;
            previousQuery = term;
            query.IsEnabled = results.IsEnabled = false;
            results.ItemsSource = null;
            projects = [];
            note.Text = T("正在搜索…", "Searching…");
            try
            {
                projects = await model.Resources.SearchAsync(instance, ResourceKind.Mod, term, cancellation.Token);
                results.ItemsSource = projects.Select(project => project.Title).ToArray();
                results.IsEnabled = projects.Length > 0;
                if (results.IsEnabled) results.SelectedIndex = 0;
                else note.Text = T("没有找到兼容的 Mod。", "No compatible mods found.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception error) { note.Text = model.DescribeError(error); }
            finally { query.IsEnabled = true; }
        }
        var search = Button(T("搜索", "Search"), Search, icon: "search", available: true);
        InlineEdit.Bind(query, T("回车搜索，Esc 撤销本次输入。", "Enter to search, Esc to revert the input."), () =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(async () => await Search());
            return true;
        }, () => query.Text = previousQuery);
        results.SelectionChanged += (_, _) =>
        {
            var index = results.SelectedIndex;
            if ((uint)index < projects.Length) note.Text = projects[index].Description;
        };
        var confirmed = await Dialog(T("下载新 Mod", "Download mods"), Stack(10, Bar(query, search), results, note),
            T("选择版本", "Choose version"));
        await cancellation.CancelAsync();
        if (confirmed && (uint)results.SelectedIndex < projects.Length)
            await InstallMod(instance, settings, projects[results.SelectedIndex]);
    }

    private async Task UpdateMod(InstanceConfig instance, LauncherSettings settings, LocalResource local)
    {
        ResourceProject? project = null;
        await model.RunAsync(async (_, token) => project = await model.Resources.IdentifyAsync(local, token));
        if (project is not null) await InstallMod(instance, settings, project, local);
        else if (model.Message is null) model.Post(T("Modrinth 无法识别这个 Mod。", "Modrinth could not identify this mod."));
    }

    private async Task InstallMod(InstanceConfig instance, LauncherSettings settings, ResourceProject project, LocalResource? replace = null)
    {
        const ResourceKind kind = ResourceKind.Mod;
        ResourceVersion[] options = [];
        await model.RunAsync(async (_, token) => options = await model.Resources.VersionsAsync(instance, kind, project.Id, token));
        if (options.Length == 0)
        {
            if (model.Message is null) model.Post(T("没有兼容版本", "No compatible versions"));
            return;
        }
        var choice = new ComboBox { ItemsSource = options.Select(option => $"{option.Number} · {option.Name}").ToArray(),
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (!await Dialog(project.Title, Field(T("兼容版本", "Compatible version"), choice)) || choice.SelectedIndex < 0) return;

        ResourceInstallItem[] plan = [];
        await model.RunAsync(async (_, token) =>
            plan = await model.Resources.PlanAsync(instance, kind, project, options[choice.SelectedIndex], token));
        if (plan.Length == 0) return;
        var list = Stack(8, plan.Select(item => (Control)Label($"{item.Title} / {item.Version.Number} / " +
            (item.Optional ? T("可选", "Optional") : T("必需", "Required")))).ToArray());
        var optional = new CheckBox { Content = T("同时安装可选依赖", "Include optional dependencies"), IsVisible = plan.Any(item => item.Optional) };
        list.Children.Add(optional);
        if (!await Dialog(T("安装 Mod", "Install mod"), list, T("安装", "Install"))) return;
        await model.RunAsync(async (progress, token) =>
        {
            await model.Resources.InstallAsync(settings, instance, plan.Where(item => !item.Optional || optional.IsChecked == true),
                progress, token, replace);
            model.Post(T("Mod 安装完成", "Mod installation complete"));
        });
    }
}
