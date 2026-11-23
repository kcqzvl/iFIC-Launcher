using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace iFIC.Launcher.Core;

public sealed class CredentialStore(LauncherPaths paths)
{
    private const string Service = "iFIC Launcher";
    private readonly ConcurrentDictionary<string, string> session = new();

    public async Task SaveAsync(string key, string value, CancellationToken token)
    {
        session[key] = value;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var file = FilePath(key);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var protectedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser);
                var temporary = file + ".tmp";
                try
                {
                    await File.WriteAllBytesAsync(temporary, protectedBytes, token);
                    File.Move(temporary, file, overwrite: true);
                }
                finally { File.Delete(temporary); }
            }
            else if (OperatingSystem.IsMacOS())
            {
                // Interactive security input keeps the credential out of the process argument list.
                var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
                await InvokeAsync("/usr/bin/security", ["-i"],
                    $"add-generic-password -U -a {SafePath.Segment(key)} -s \"{Service}\" -w {encoded}\n", token);
            }
            else if (OperatingSystem.IsLinux())
                await InvokeAsync("secret-tool", ["store", "--label=iFIC Launcher", "application", "ific-launcher", "account", key],
                    value, token);
        }
        catch (Exception error) when (Unavailable(error)) { }
    }

    public async Task<string?> ReadAsync(string key, CancellationToken token)
    {
        if (session.TryGetValue(key, out var current)) return current;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var file = FilePath(key);
                if (!File.Exists(file)) return null;
                var bytes = await File.ReadAllBytesAsync(file, token);
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser));
            }
            if (OperatingSystem.IsMacOS())
            {
                var value = await InvokeAsync("/usr/bin/security", ["find-generic-password", "-a", key, "-s", Service, "-w"], null, token);
                return value is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(value));
            }
            if (OperatingSystem.IsLinux())
                return await InvokeAsync("secret-tool", ["lookup", "application", "ific-launcher", "account", key], null, token);
            return null;
        }
        catch (Exception error) when (Unavailable(error)) { return null; }
    }

    public async Task DeleteAsync(string key, CancellationToken token)
    {
        session.TryRemove(key, out _);
        if (OperatingSystem.IsWindows()) File.Delete(FilePath(key));
        else if (OperatingSystem.IsMacOS())
            await InvokeAsync("/usr/bin/security", ["delete-generic-password", "-a", key, "-s", Service], null, token);
        else if (OperatingSystem.IsLinux())
            await InvokeAsync("secret-tool", ["clear", "application", "ific-launcher", "account", key], null, token);
    }

    private string FilePath(string key) => SafePath.Under(paths.DataDirectory, $"credentials/{SafePath.Segment(key)}.bin");

    private static bool Unavailable(Exception error) =>
        error is IOException or UnauthorizedAccessException or CryptographicException or FormatException;

    private static async Task<string?> InvokeAsync(string program, string[] args, string? input, CancellationToken token)
    {
        var options = new ProcessStartInfo(program)
        {
            UseShellExecute = false, RedirectStandardInput = input is not null,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var arg in args) options.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(options)!;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                var read = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var errors = process.StandardError.ReadToEndAsync(deadline.Token);
                if (input is not null)
                {
                    await process.StandardInput.WriteAsync(input.AsMemory(), deadline.Token);
                    process.StandardInput.Close();
                }
                await process.WaitForExitAsync(deadline.Token);
                await errors;
                return process.ExitCode == 0 ? (await read).Trim() : null;
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                token.ThrowIfCancellationRequested();
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }
}
