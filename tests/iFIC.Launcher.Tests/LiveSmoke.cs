using iFIC.Launcher.Core;
using Xunit;

namespace iFIC.Launcher.Tests;

public sealed class LiveSmoke(ITestOutputHelper output)
{
    [Fact(Skip = "Set IFIC_SMOKE_DATA to enable real game tests.", SkipUnless = nameof(Enabled))]
    [Trait("Category", "LiveGame")]
    public async Task InstallAndStartGame()
    {
        var configured = Environment.GetEnvironmentVariable("IFIC_SMOKE_DATA");
        var paths = new LauncherPaths(Path.GetFullPath(configured!));
        var settings = new LauncherSettings(paths.DefaultGameDirectory, ParallelDownloads: 24);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("iFIC-Launcher-Smoketest/0.1.0beta");
        var downloads = new Downloads(http);
        var catalog = new GameCatalog(http, downloads);
        var instances = new InstanceService();
        var game = new GameService(catalog, downloads, new JavaRuntimeService(downloads), instances, paths, http);
        var account = new AccountService(http, new(paths)).Offline("iFIC_Smoke");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(14));
        var games = await catalog.VersionsAsync(timeout.Token);
        var version = Environment.GetEnvironmentVariable("IFIC_SMOKE_VERSION") ?? "1.21.1";
        var entry = games.Single(x => x.Id == version);
        var types = (Environment.GetEnvironmentVariable("IFIC_SMOKE_LOADERS") ?? "Vanilla,Fabric")
            .Split(',').Select(Enum.Parse<LoaderKind>).ToArray();
        foreach (var loader in types)
        {
            var build = loader == LoaderKind.Vanilla ? null
                : (await catalog.LoadersAsync(entry.Id, loader, timeout.Token)).First(x => x.Stable);
            var instance = instances.Create($"Smoke {loader}", entry, loader, build);
            output.WriteLine($"Installing {loader} {build?.Id}");
            await game.InstallAsync(instance, settings, null, timeout.Token);
            using var running = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            running.CancelAfter(TimeSpan.FromMinutes(3));
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = false;
            var launched = game.LaunchAsync(instance with { Installed = true }, settings, new(account, "0"),
                new Callback<string>(line =>
                {
                    output.WriteLine(line);
                    if (line.Contains("Sound engine started", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("Created: 1024x", StringComparison.OrdinalIgnoreCase))
                        ready.TrySetResult();
                }), null, () => started = true, running.Token);
            if (await Task.WhenAny(ready.Task, launched) == launched)
            {
                var result = await launched;
                Assert.Fail($"Game exited before initialization with {result.ExitCode}. {result.LogPath}");
            }
            Assert.True(started);
            await Task.Delay(TimeSpan.FromSeconds(7), timeout.Token);
            Assert.False(launched.IsCompleted, "Game exited immediately after initializing.");
            await running.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await launched);
        }
    }

    public static bool Enabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("IFIC_SMOKE_DATA"));

    private sealed class Callback<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }
}
