using System.ComponentModel;
using System.Net;

using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed class LauncherViewModel : INotifyPropertyChanged
{
    private readonly StateStore store;
    private readonly GameService game;
    private CancellationTokenSource? operation;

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
    internal bool GameRunning { get; private set; }
    internal OperationProgress? Progress { get; private set; }
    internal string? Message { get; private set; }
    internal bool MessageIsError { get; private set; }
    internal LaunchResult? LastLaunch { get; private set; }
    internal List<string> RecentLogs { get; } = [];
    internal event Action<string>? LogReceived;

    internal InstanceConfig? CurrentInstance => State.Instances.FirstOrDefault(x => x.Id == State.Settings.SelectedInstance)
        ?? State.Instances.FirstOrDefault();
    internal AccountProfile? CurrentAccount => State.Accounts.FirstOrDefault(x => x.Id == State.Settings.SelectedAccount)
        ?? State.Accounts.FirstOrDefault();
    internal bool Chinese => State.Settings.Language != "en";
    internal string T(string zh, string en) => Chinese ? zh : en;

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
            GameRunning = false;
            Notify(nameof(Busy));
        }
    }

    internal void Cancel() => operation?.Cancel();
    internal void Report(Exception ex) => Post(ex is HttpRequestException
        ? T("网络请求失败。请检查网络并重试。", "The network request failed. Check your connection and retry.") + " " + ex.Message
        : ex.Message, error: true);

    internal void Post(string text, bool error = false)
    {
        Message = text;
        MessageIsError = error;
        Notify(nameof(Message));
    }

    internal async Task InstallAsync(InstanceConfig instance)
    {
        await RunAsync(async (progress, token) =>
        {
            if (instance.Installed)
            {
                instance = instance with { Installed = false };
                UpdateInstance(instance);
            }
            var settings = State.Settings;
            await Task.Run(() => game.InstallAsync(instance, settings, progress, token), token);
            UpdateInstance(instance with { Installed = true });
            Post(T("安装完毕", "Installation complete"));
        });
    }

    internal async Task LaunchAsync(InstanceConfig instance, AccountProfile account)
    {
        await RunAsync(async (progress, token) =>
        {
            RecentLogs.Clear();
            LastLaunch = null;
            var identity = await Accounts.IdentityAsync(account, State.Settings.MicrosoftClientId, token);
            var settings = State.Settings;
            var logs = new Progress<string>(line =>
            {
                if (RecentLogs.Count >= 500) RecentLogs.RemoveAt(0);
                RecentLogs.Add(line);
                LogReceived?.Invoke(line);
            });
            IProgress<bool> started = new Progress<bool>(_ =>
            {
                if (operation?.Token != token || token.IsCancellationRequested) return;
                GameRunning = true;
                Notify(nameof(GameRunning));
            });
            LastLaunch = await Task.Run(() => game.LaunchAsync(instance, settings, identity,
                logs, progress, () => started.Report(true), token), token);
            UpdateInstance(instance with { LastPlayed = DateTimeOffset.UtcNow });
            Post(T($"游戏已退出，退出码 {LastLaunch.ExitCode}", $"Game exited with code {LastLaunch.ExitCode}"),
                LastLaunch.ExitCode != 0);
        }, "Launch");
    }

    internal void SelectInstance(Guid id) => Save(State with { Settings = State.Settings with { SelectedInstance = id } });
    internal void SelectAccount(Guid id) => Save(State with { Settings = State.Settings with { SelectedAccount = id } });
    internal void SaveSettings(LauncherSettings settings) => Save(State with { Settings = settings });
    internal void SwitchGameDirectory(string path) => Save(State with
    {
        Settings = State.Settings with { GameDirectory = path },
        Instances = State.Instances.Select(x => x with { Installed = false }).ToArray()
    });
    internal void AddInstance(InstanceConfig instance) => Save(State with
    {
        Instances = State.Instances.Append(instance).ToArray(),
        Settings = State.Settings with { SelectedInstance = instance.Id }
    });
    internal void UpdateInstance(InstanceConfig instance) => Save(State with
    {
        Instances = State.Instances.Select(x => x.Id == instance.Id ? instance : x).ToArray()
    });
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

    private void Save(LauncherState state)
    {
        if (StartupError is not null)
            throw new InvalidOperationException(T("无法读取配置。请检查配置与备份。", "Could not load the configuration. Inspect the configuration and its backup."));
        store.Save(state);
        State = state;
        Notify(nameof(State));
    }

    private void Notify(string name) => PropertyChanged?.Invoke(this, new(name));
}
