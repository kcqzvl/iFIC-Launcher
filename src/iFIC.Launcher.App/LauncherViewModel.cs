using System.ComponentModel;
using System.Net;

using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed class LauncherViewModel : INotifyPropertyChanged
{
    private readonly StateStore store;
    private readonly GameService game;
    private CancellationTokenSource? operation;
    private InstanceConfig[] localVersions = [];

    internal LauncherViewModel(LauncherPaths paths)
    {
        Paths = paths;
        store = new(paths);
        var http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("iFIC-Launcher/0.1.0beta");
        var downloads = new Downloads(http);
        Catalog = new(http, downloads);
        Instances = new();
        game = new(Catalog, downloads, new JavaRuntimeService(downloads), Instances, paths, http);
        Resources = new(downloads, Instances);
        Accounts = new(http, new(paths));
        try { State = store.Load(); }
        catch (Exception ex)
        {
            StartupError = ex;
            State = new(1, new(paths.DefaultGameDirectory), [], []);
        }
        State = AssignLegacyDirectories(State);
        RefreshVersions();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal LauncherPaths Paths { get; }
    internal InstanceService Instances { get; }
    internal ResourceService Resources { get; }
    internal AccountService Accounts { get; }
    internal GameCatalog Catalog { get; }
    internal LauncherState State { get; private set; }
    internal Exception? StartupError { get; }
    internal bool Busy => operation is not null;
    internal OperationProgress? Progress { get; private set; }
    internal string? Message { get; private set; }
    internal LaunchResult? LastLaunch { get; private set; }
    internal string? LastGameLog { get; private set; }

    internal IEnumerable<InstanceConfig> Versions
    {
        get
        {
            var root = State.Settings.GameDirectory;
            var configured = State.Instances.Where(version =>
                (version.LocalVersion?.GameDirectory ?? version.ManagedGameDirectory) is { } directory &&
                LocalVersions.SameDirectory(directory, root)).ToDictionary(version => version.Id);
            foreach (var local in localVersions)
            {
                if (configured.TryGetValue(local.Id, out var saved))
                    yield return saved with { GameVersion = local.GameVersion, Loader = local.Loader,
                        LoaderVersion = local.LoaderVersion, Installed = local.Installed, LocalVersion = local.LocalVersion };
                else if (State.Settings.SelectedInstance == local.Id || local.Loader != LoaderKind.Vanilla ||
                    !configured.Values.Any(version => version.LocalVersion is null && version.Installed &&
                        version.Loader == LoaderKind.Vanilla && version.GameVersion == local.LocalVersion?.DirectoryName) ||
                    Instances.HasPlayerData(root, local))
                    yield return local;
            }
            foreach (var version in configured.Values)
            {
                if (version.LocalVersion is null) yield return version;
                else if (!version.LocalVersion.UseSourceFolder &&
                    localVersions.FirstOrDefault(local => local.LocalVersion?.DirectoryName == version.LocalVersion.DirectoryName) is { } source)
                    yield return version with { GameVersion = source.GameVersion, Loader = source.Loader,
                        LoaderVersion = source.LoaderVersion, Installed = source.Installed };
            }
        }
    }
    internal InstanceConfig? CurrentInstance
    {
        get
        {
            var versions = Versions.ToArray();
            return versions.FirstOrDefault(x => x.Id == State.Settings.SelectedInstance)
                ?? versions.FirstOrDefault(x => x.Installed) ?? versions.FirstOrDefault();
        }
    }
    internal AccountProfile? CurrentAccount => State.Accounts.FirstOrDefault(x => x.Id == State.Settings.SelectedAccount)
        ?? State.Accounts.FirstOrDefault();
    internal InterfaceLanguage Language => InterfaceLanguage.FromCode(State.Settings.Language);
    internal string T(string zh, string en) => Language.Translate(zh, en);

    internal async Task RunAsync(Func<IProgress<OperationProgress>, CancellationToken, Task> action, string initialStage = "Working")
    {
        if (operation is not null) return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        Progress = new(initialStage);
        Message = null;
        Notify(nameof(Busy));
        try
        {
            await action(new Progress<OperationProgress>(value =>
            {
                if (!ReferenceEquals(operation, cancellation)) return;
                Progress = value;
                Notify(nameof(Progress));
            }), cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Post(T("操作已取消", "Operation cancelled"));
        }
        catch (Exception error) { Report(error); }
        finally
        {
            operation = null;
            Progress = null;
            Notify(nameof(Busy));
        }
    }

    internal void Cancel() => operation?.Cancel();
    internal void Report(Exception error) => Post(DescribeError(error));

    internal string DescribeError(Exception error) => error switch
    {
        InstanceInUseException => T("此版本或共用游戏目录正在使用中。", "This version or the shared game directory is in use."),
        HttpRequestException => T("网络请求失败。请检查网络并重试。", "The network request failed. Check your connection and retry.") + " " + error.Message,
        UnauthorizedAccessException => T("无法访问所需的文件或目录。", "Cannot access the required file or folder.") + " " + error.Message,
        IOException => T("无法完成文件操作。", "Could not complete the file operation.") + " " + error.Message,
        _ => error.Message
    };

    internal void Post(string text)
    {
        Message = text;
        Notify(nameof(Message));
    }

    internal async Task InstallAsync(InstanceConfig instance)
    {
        await RunAsync(async (progress, token) =>
        {
            var settings = State.Settings;
            try
            {
                ResourceInstallItem[] plan = [];
                if (instance.LoaderApiVersion is { } id && LoaderApi(instance.Loader) is { } api)
                {
                    progress.Report(new(T($"正在准备 {api.Title}…", $"Preparing {api.Title}…")));
                    var versions = await Resources.VersionsAsync(instance, ResourceKind.Mod, api.Slug, token);
                    var version = versions.FirstOrDefault(candidate => candidate.Id == id)
                        ?? throw new InvalidDataException(T($"找不到已选的 {api.Title} 版本。", $"The selected {api.Title} version is unavailable."));
                    var project = new ResourceProject(version.ProjectId, api.Title, "", api.Slug);
                    plan = await Resources.PlanAsync(instance, ResourceKind.Mod, project, version, token);
                }
                await Task.Run(() => game.InstallAsync(instance, settings, progress, token), token);
                if (plan.Length != 0)
                    await Resources.InstallAsync(settings, instance, plan.Where(item => !item.Optional), progress, token);
            }
            catch (InstanceInUseException) { throw; }
            catch
            {
                if (instance.LocalVersion is not null) RefreshVersions();
                if (instance.Installed) UpdateInstance(instance with { Installed = false });
                throw;
            }
            RefreshVersions();
            UpdateInstance(instance with { Installed = true });
            Post(T("安装完毕", "Installation complete"));
        });
    }

    internal static (string Title, string Slug)? LoaderApi(LoaderKind loader) => loader switch
    {
        LoaderKind.Fabric => ("Fabric API", "fabric-api"),
        LoaderKind.Quilt => ("Quilted Fabric API", "qsl"),
        _ => null
    };

    internal async Task LaunchAsync(InstanceConfig instance, AccountProfile account)
    {
        await RunAsync(async (progress, token) =>
        {
            var settings = State.Settings;
            var identity = await Accounts.IdentityAsync(account, settings.MicrosoftClientId, token);
            RunningGame session;
            try { session = await GameProcess.StartAsync(Paths, instance, settings, identity, token); }
            catch (InstanceInUseException)
            {
                Post(T("此版本正在使用中。请选择另一个版本或复制版本后启动。",
                    "This version is in use. Select another version or duplicate it before launching."));
                return;
            }
            LastGameLog = session.LogPath;
            LastLaunch = null;
            _ = ObserveGameAsync(instance, session);
            UpdateInstance(instance with { LastPlayed = DateTimeOffset.UtcNow });
            Post(T($"已启动「{instance.Name}」", $"Started {instance.Name}"));
        }, "Launch");
    }

    private async Task ObserveGameAsync(InstanceConfig instance, RunningGame session)
    {
        try
        {
            var result = await session.Completion;
            if (LastGameLog == result.LogPath) LastLaunch = result;
            if (!Busy)
                Post(T($"「{instance.Name}」已退出，退出码 {result.ExitCode}",
                    $"{instance.Name} exited with code {result.ExitCode}"));
        }
        catch (Exception error)
        {
            if (!Busy) Report(error);
        }
    }

    internal void SelectInstance(Guid id) => Save(State with { Settings = State.Settings with { SelectedInstance = id } });
    internal void SelectAccount(Guid id) => Save(State with { Settings = State.Settings with { SelectedAccount = id } });
    internal void SetStatusPopupDraggable(bool value) =>
        Save(State with { Settings = State.Settings with { StatusPopupDraggable = value } });
    internal void SetLanguage(InterfaceLanguage language) =>
        Save(State with { Settings = State.Settings with { Language = language.Code } });
    internal void RefreshVersions() => localVersions = LocalVersions.Scan(State.Settings.GameDirectory);

    internal void SaveSettings(LauncherSettings settings)
    {
        var previousDirectory = State.Settings.GameDirectory;
        if (LocalVersions.SameDirectory(settings.GameDirectory, previousDirectory))
        {
            Save(State with { Settings = settings }, refreshVersions: true);
            return;
        }
        var selections = (State.DirectorySelections ?? [])
            .Where(selection => !LocalVersions.SameDirectory(selection.GameDirectory, previousDirectory)).ToList();
        if (CurrentInstance is { } current)
            selections.Add(new(previousDirectory, current.Id));
        var selected = selections.FirstOrDefault(selection =>
            LocalVersions.SameDirectory(selection.GameDirectory, settings.GameDirectory))?.InstanceId;
        Save(AssignLegacyDirectories(State with
        {
            Settings = settings with { SelectedInstance = selected },
            DirectorySelections = selections.ToArray()
        }), refreshVersions: true);
    }
    internal void AddInstance(InstanceConfig instance) => Save(State with
    {
        Instances = State.Instances.Append(instance.LocalVersion is null
            ? instance with { ManagedGameDirectory = State.Settings.GameDirectory } : instance).ToArray(),
        Settings = State.Settings with { SelectedInstance = instance.Id }
    });
    internal void UpdateInstance(InstanceConfig instance)
    {
        var existing = State.Instances.FirstOrDefault(version => version.Id == instance.Id);
        if (instance.LocalVersion is null && instance.ManagedGameDirectory is null)
            instance = instance with { ManagedGameDirectory = existing?.ManagedGameDirectory ?? State.Settings.GameDirectory };
        Save(State with
        {
            Instances = existing is null ? State.Instances.Append(instance).ToArray()
                : State.Instances.Select(version => version.Id == instance.Id ? instance : version).ToArray()
        });
    }
    internal void RemoveInstance(InstanceConfig instance)
    {
        Instances.Delete(State.Settings.GameDirectory, instance);
        Save(State with { Instances = State.Instances.Where(x => x.Id != instance.Id).ToArray() });
    }
    internal void AddAccount(AccountProfile account) => Save(State with
    {
        Accounts = State.Accounts.Where(x => x.Id != account.Id).Append(account).ToArray(),
        Settings = State.Settings with { SelectedAccount = account.Id }
    });
    internal void RemoveAccount(AccountProfile account) => Save(State with
    {
        Accounts = State.Accounts.Where(x => x.Id != account.Id).ToArray()
    });

    private LauncherState AssignLegacyDirectories(LauncherState state)
    {
        var root = state.Settings.GameDirectory;
        return state with
        {
            Instances = state.Instances.Select(version =>
                version.LocalVersion is null && version.ManagedGameDirectory is null && Instances.HasPrivateFolder(root, version)
                    ? version with { ManagedGameDirectory = root }
                    : version).ToArray()
        };
    }

    private void Save(LauncherState state, bool refreshVersions = false)
    {
        if (StartupError is not null)
            throw new InvalidOperationException(T("无法读取配置。请检查配置与备份。", "Could not load the configuration. Inspect the configuration and its backup."));
        store.Save(state);
        State = state;
        if (refreshVersions) RefreshVersions();
        Notify(nameof(State));
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}
