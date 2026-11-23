using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace iFIC.Launcher.Core;

public sealed record JavaRequirement(int Major, string Component);
public sealed record JavaRuntime(string Executable, int Major, Architecture Architecture);
public interface IJavaRuntimeService
{
    Task<JavaRuntime> ResolveAsync(string? overridePath, JavaRequirement requirement, LauncherSettings settings,
        bool allowDownload, IProgress<OperationProgress>? progress, CancellationToken token);
}

public sealed class JavaRuntimeService(Downloads downloads) : IJavaRuntimeService
{
    private const string RuntimeIndex = "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
    private static readonly string ExecutableName = OperatingSystem.IsWindows() ? "java.exe" : "java";
    private static readonly SemaphoreSlim RuntimeLock = new(1);
    public static string PlatformKey => (OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.X64) => "windows-x64",
        (false, true, Architecture.Arm64) => "mac-os-arm64",
        (false, true, Architecture.X64) => "mac-os",
        (false, false, Architecture.X64) => "linux",
        _ => throw new PlatformNotSupportedException("No supported Java runtime for this platform.")
    };

    public async Task<JavaRuntime> ResolveAsync(string? overridePath, JavaRequirement requirement, LauncherSettings settings,
        bool allowDownload, IProgress<OperationProgress>? progress, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            var java = await InspectAsync(overridePath, token);
            return Matches(java, requirement) ? java! : throw new InvalidOperationException(
                $"The configured Java must be Java {requirement.Major} for {RuntimeInformation.ProcessArchitecture}.");
        }

        var component = SafePath.Segment(requirement.Component);
        var root = SafePath.Under(settings.GameDirectory, $"runtime/{component}/{PlatformKey}");
        var managed = ManagedExecutable(root);
        foreach (var path in Candidates(managed).Distinct())
        {
            var java = await InspectAsync(path, token);
            if (Matches(java, requirement)) return java!;
        }
        if (!allowDownload) throw new InvalidOperationException($"Java {requirement.Major} is missing. Run Repair while online.");

        await RuntimeLock.WaitAsync(token);
        try
        {
            var java = await InspectAsync(managed, token);
            if (Matches(java, requirement)) return java!;
            await InstallAsync(root, component, settings, progress, token);
            java = await InspectAsync(managed, token);
            return Matches(java, requirement) ? java! : throw new InvalidDataException("The installed Java could not be verified.");
        }
        finally { RuntimeLock.Release(); }
    }

    private async Task InstallAsync(string root, string component, LauncherSettings settings,
        IProgress<OperationProgress>? progress, CancellationToken token)
    {
        using var index = await downloads.JsonAsync(RuntimeIndex, token);
        if (!index.RootElement.TryGetProperty(PlatformKey, out var platform)
            || !platform.TryGetProperty(component, out var builds) || builds.GetArrayLength() == 0)
            throw new InvalidOperationException($"Mojang does not offer {component} for {PlatformKey}. Set a compatible Java path.");
        var descriptor = builds[0].GetProperty("manifest");
        var staging = root + ".install";
        Directory.CreateDirectory(staging);
        var manifestPath = SafePath.Under(staging, "runtime-manifest.json");
        await downloads.FetchAsync(new(descriptor.String("url")!, manifestPath, descriptor.Number("size"),
            descriptor.String("sha1")), false, token);
        using var manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(manifestPath, token));
        var files = new List<DownloadFile>();
        var executables = new List<string>();
        var links = new List<(string Path, string Destination)>();
        foreach (var item in manifest.RootElement.GetProperty("files").EnumerateObject())
        {
            var path = SafePath.Under(staging, item.Name);
            var info = item.Value;
            switch (info.String("type"))
            {
                case "directory":
                    Directory.CreateDirectory(path);
                    break;
                case "file":
                    var raw = info.GetProperty("downloads").GetProperty("raw");
                    files.Add(new(raw.String("url")!, path, raw.Number("size"), raw.String("sha1")));
                    if (info.TryGetProperty("executable", out var executable) && executable.ValueKind == JsonValueKind.True)
                        executables.Add(path);
                    break;
                case "link":
                    var target = info.String("target") ?? throw new InvalidDataException("Missing runtime link target.");
                    if (Path.IsPathRooted(target)) throw new InvalidDataException("Absolute runtime link target.");
                    var absoluteTarget = Path.GetFullPath(target, Path.GetDirectoryName(path)!);
                    _ = SafePath.Under(staging, Path.GetRelativePath(staging, absoluteTarget), inspectLinks: false);
                    links.Add((path, absoluteTarget));
                    break;
                default:
                    throw new InvalidDataException("Unknown runtime manifest entry.");
            }
        }

        await downloads.FetchAllAsync(files, settings, "Java", progress, token);
        if (!OperatingSystem.IsWindows())
            foreach (var path in executables)
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute |
                    UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        foreach (var (path, target) in links)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var relative = Path.GetRelativePath(Path.GetDirectoryName(path)!, target);
            if (Directory.Exists(target)) Directory.CreateSymbolicLink(path, relative);
            else File.CreateSymbolicLink(path, relative);
        }
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.Move(staging, root);
    }

    private static string ManagedExecutable(string root) => OperatingSystem.IsMacOS()
        ? Path.Combine(root, "jre.bundle", "Contents", "Home", "bin", ExecutableName)
        : Path.Combine(root, "bin", ExecutableName);

    private static IEnumerable<string> Candidates(string managed)
    {
        yield return managed;
        var javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome))
            yield return Path.Combine(javaHome, "bin", ExecutableName);
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator,
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (Path.IsPathFullyQualified(directory)) yield return Path.Combine(directory, ExecutableName);

        var parents = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Java"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Eclipse Adoptium") }
            : OperatingSystem.IsMacOS()
                ? ["/Library/Java/JavaVirtualMachines"]
                : ["/usr/lib/jvm", "/usr/local/lib/jvm"];
        foreach (var parent in parents.Where(Directory.Exists))
            foreach (var child in Directory.EnumerateDirectories(parent))
                yield return OperatingSystem.IsMacOS()
                    ? Path.Combine(child, "Contents", "Home", "bin", ExecutableName)
                    : Path.Combine(child, "bin", ExecutableName);
    }

    private static bool Matches(JavaRuntime? java, JavaRequirement requirement) =>
        java?.Major == requirement.Major && java.Architecture == RuntimeInformation.ProcessArchitecture;

    public static async Task<JavaRuntime?> InspectAsync(string path, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
        if (OperatingSystem.IsWindows() && Path.GetFileName(path).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
            path = Path.Combine(Path.GetDirectoryName(path)!, "java.exe");
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        info.ArgumentList.Add("-XshowSettings:properties");
        info.ArgumentList.Add("-version");
        try
        {
            using var process = Process.Start(info)!;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return process.ExitCode == 0 ? ParseInfo(path, await stdout + await stderr) : null;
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

    public static JavaRuntime? ParseInfo(string path, string output)
    {
        var version = Regex.Match(output, @"(?m)^\s*java\.version\s*=\s*(?:1\.)?(\d+)");
        var arch = Regex.Match(output, @"(?m)^\s*os\.arch\s*=\s*([^\s]+)").Groups[1].Value;
        if (!int.TryParse(version.Groups[1].Value, out var major)) return null;
        return arch switch
        {
            "amd64" or "x86_64" => new(path, major, Architecture.X64),
            "aarch64" or "arm64" => new(path, major, Architecture.Arm64),
            "x86" or "i386" => new(path, major, Architecture.X86),
            _ => null
        };
    }
}
