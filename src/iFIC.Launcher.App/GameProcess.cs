using System.Diagnostics;
using System.Text;
using System.Text.Json;
using iFIC.Launcher.Core;

namespace iFIC.Launcher.App;

internal sealed record RunningGame(string LogPath, Task<LaunchResult> Completion);

internal static class GameProcess
{
    internal const string WorkerArgument = "--run-game";
    private static readonly Encoding Utf8 = new UTF8Encoding(false);

    internal static async Task<RunningGame> StartAsync(LauncherPaths paths, InstanceConfig instance,
        LauncherSettings settings, LaunchIdentity identity, CancellationToken token)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The launcher executable is unavailable.");
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(GameProcess).Assembly.Location);
        info.ArgumentList.Add(WorkerArgument);
        token.ThrowIfCancellationRequested();
        var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the game runner.");
        try
        {
            // Pass the launch identity over the child pipe, with no credentials in the worker arguments.
            var request = JsonSerializer.Serialize(new Request(paths.DataDirectory, instance, settings, identity));
            await process.StandardInput.WriteLineAsync(request.AsMemory(), token);
            process.StandardInput.Close();
            var started = await ReadAsync(process, token);
            return new(started.LogPath ?? throw new InvalidDataException("The game runner did not return a log."), ObserveAsync(process));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            finally { process.Dispose(); }
            throw;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    internal static async Task RunAsync()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
        Request? request = null;
        try
        {
            var line = await input.ReadLineAsync();
            if (line is null) return;
            request = JsonSerializer.Deserialize<Request>(line) ?? throw new InvalidDataException("Invalid game launch request.");
            var paths = new LauncherPaths(request.DataDirectory);
            using var http = new HttpClient();
            var downloads = new Downloads(http);
            var game = new GameService(new GameCatalog(http, downloads), downloads, new JavaRuntimeService(downloads),
                new InstanceService(), paths, http);
            var result = await game.LaunchDetachedAsync(request.Instance, request.Settings, request.Identity,
                logPath => Send(new(LogPath: logPath)));
            Send(new(Result: result));
        }
        catch (Exception error)
        {
            Send(new(Error: GameService.Redact(error.Message, request?.Identity.AccessToken ?? ""),
                InstanceInUse: error is InstanceInUseException));
        }

        void Send(Response response)
        {
            try { output.WriteLine(JsonSerializer.Serialize(response)); }
            catch (IOException) { }
        }
    }

    private static async Task<LaunchResult> ObserveAsync(Process process)
    {
        using (process)
        {
            var completed = await ReadAsync(process, CancellationToken.None);
            return completed.Result ?? throw new InvalidDataException("The game runner did not return an exit status.");
        }
    }

    private static async Task<Response> ReadAsync(Process process, CancellationToken token)
    {
        var line = await process.StandardOutput.ReadLineAsync(token);
        var response = line is not null ? JsonSerializer.Deserialize<Response>(line) : null;
        if (response is null) throw new InvalidOperationException("The game runner exited before reporting its status.");
        if (response.InstanceInUse) throw new InstanceInUseException(null);
        if (response.Error is { } error) throw new InvalidOperationException(error);
        return response;
    }

    private sealed record Request(string DataDirectory, InstanceConfig Instance, LauncherSettings Settings, LaunchIdentity Identity);
    private sealed record Response(string? LogPath = null, LaunchResult? Result = null, string? Error = null, bool InstanceInUse = false);
}
