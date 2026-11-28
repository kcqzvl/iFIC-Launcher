using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace iFIC.Launcher.Core;

public interface IInstallationService
{
    Task InstallAsync(InstanceConfig instance, LauncherSettings settings, IProgress<OperationProgress>? progress, CancellationToken token);
}

public interface ILaunchService
{
    Task<LaunchResult> LaunchAsync(InstanceConfig instance, LauncherSettings settings, LaunchIdentity identity,
        IProgress<string>? log, IProgress<OperationProgress>? progress, Action? started, CancellationToken token);
}

public sealed record LaunchResult(int ExitCode, string LogPath, string? CrashReport);

public sealed class GameService(GameCatalog catalog, Downloads downloads, IJavaRuntimeService java,
    InstanceService instances, LauncherPaths paths, HttpClient http) : IInstallationService, ILaunchService
{
    private readonly SemaphoreSlim installationLock = new(1);

    public async Task InstallAsync(InstanceConfig instance, LauncherSettings settings,
        IProgress<OperationProgress>? progress, CancellationToken token)
    {
        using var lease = instances.Enter(settings.GameDirectory, instance.Id);
        await installationLock.WaitAsync(token);
        try
        {
            var root = settings.GameDirectory;
            using var sharedFolderLease = settings.VersionIsolation ? null : instances.Enter(root, InstanceService.SharedGameFolderLock);
            if (instance.LocalVersion is { } source)
            {
                var (metadata, localJar) = LocalVersions.Read(root, source);
                await java.ResolveAsync(instance.JavaPath, metadata.Java, settings, true, progress, token);
                await CompleteAsync(instance, settings, metadata, localJar, progress, download: true, token);
                progress?.Report(new("Ready", 1, 1));
                return;
            }

            var version = (await catalog.VersionsAsync(token)).FirstOrDefault(x => x.Id == instance.GameVersion)
                ?? throw new InvalidOperationException("The Minecraft version is unavailable.");
            var versionId = SafePath.Segment(version.Id);
            var standardJson = LocalVersions.FilePath(root, versionId, "json");
            var jsonPath = ManagedVersionFile(root, versionId, "json");
            var jar = ManagedVersionFile(root, versionId, "jar");
            var versionDownload = new DownloadFile(version.Url, standardJson, Sha1: version.Sha1);
            if (jsonPath == standardJson && File.Exists(standardJson) &&
                !await Downloads.IsValidAsync(standardJson, versionDownload, token))
            {
                jsonPath = PrivateVersionFile(root, versionId, "json");
                jar = PrivateVersionFile(root, versionId, "jar");
            }
            if (jsonPath != standardJson && instance.Loader is LoaderKind.Forge or LoaderKind.NeoForge)
                throw new InvalidDataException("The loader installer requires an unmodified base version in this game directory.");
            await downloads.FetchAsync(new(version.Url, jsonPath, Sha1: version.Sha1), settings.UseMirror, token);
            var vanilla = await GameMetadata.ReadAsync(jsonPath, token);
            var baseMetadata = new GameMetadata(vanilla);
            var runtime = await java.ResolveAsync(instance.JavaPath, baseMetadata.Java, settings, true, progress, token);
            await CompleteAsync(instance, settings, baseMetadata, jar, progress, download: true, token);

            if (instance.Loader != LoaderKind.Vanilla)
            {
                await InstallLoaderAsync(instance, settings, runtime, progress, token);
                var profile = await GameMetadata.ReadAsync(ProfileFile(root, instance), token);
                await CompleteAsync(instance, settings, new(vanilla, profile), jar, progress, download: true, token);
            }

            Directory.CreateDirectory(instances.Folder(root, instance));
            progress?.Report(new("Ready", 1, 1));
        }
        finally { installationLock.Release(); }
    }

    private async Task InstallLoaderAsync(InstanceConfig instance, LauncherSettings settings, JavaRuntime runtime,
        IProgress<OperationProgress>? progress, CancellationToken token)
    {
        var root = settings.GameDirectory;
        var loader = SafePath.Segment(instance.LoaderVersion ?? throw new InvalidDataException("Missing loader version."));
        var game = SafePath.Segment(instance.GameVersion);
        var target = ProfileFile(root, instance);

        progress?.Report(new("Loader"));
        if (instance.Loader is LoaderKind.Fabric or LoaderKind.Quilt)
        {
            var gameId = Uri.EscapeDataString(game);
            var loaderId = Uri.EscapeDataString(loader);
            var url = instance.Loader == LoaderKind.Fabric
                ? $"https://meta.fabricmc.net/v2/versions/loader/{gameId}/{loaderId}/profile/json"
                : $"https://meta.quiltmc.org/v3/versions/loader/{gameId}/{loaderId}/profile/json";
            await downloads.FetchAsync(new(url, target), false, token);
            return;
        }

        var available = await catalog.LoadersAsync(game, instance.Loader, token);
        var selected = available.FirstOrDefault(x => x.Id == loader)
            ?? throw new InvalidOperationException("The selected loader installer is unavailable.");
        var coordinate = SafePath.Segment(selected.Coordinate!);
        var (repository, artifact) = GameCatalog.ForgeRepository(game, instance.Loader);
        var name = $"{artifact}-{coordinate}-installer.jar";
        var urlForInstaller = $"{repository}/{coordinate}/{name}";
        using var shaResponse = await http.GetAsync(urlForInstaller + ".sha1", token);
        string? sha1 = shaResponse.IsSuccessStatusCode
            ? (await shaResponse.Content.ReadAsStringAsync(token)).Trim().Split(' ')[0] : null;
        if (sha1 is not null && (sha1.Length != 40 || !sha1.All(Uri.IsHexDigit))) sha1 = null;
        var installer = SafePath.Under(root, $"installers/{name}");
        await downloads.FetchAsync(new(urlForInstaller, installer, Sha1: sha1), settings.UseMirror, token);

        using var zip = ZipFile.OpenRead(installer);
        var entry = zip.GetEntry("version.json") ?? zip.GetEntry("install_profile.json")
            ?? throw new InvalidDataException("The installer does not contain a game profile.");
        await using var stream = entry.Open();
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        var json = document.RootElement;
        if (json.TryGetProperty("versionInfo", out var versionInfo)) json = versionInfo;
        var generatedId = SafePath.Segment(json.String("id") ?? throw new InvalidDataException("The loader profile has no ID."));
        var generatedFile = LocalVersions.FilePath(root, generatedId, "json");

        if (zip.GetEntry("install_profile.json") is { } installerProfile)
        {
            await using var profileStream = installerProfile.Open();
            using var installerDocument = await JsonDocument.ParseAsync(profileStream, cancellationToken: token);
            var dependencies = ReadInstallerLibraries(root, installerDocument.RootElement)
                .Concat(ReadInstallerLibraries(root, json));
            await downloads.FetchAllAsync(dependencies, settings, "Loader", progress, token);
        }

        var launcherProfiles = SafePath.Under(root, "launcher_profiles.json");
        if (!File.Exists(launcherProfiles))
            await File.WriteAllTextAsync(launcherProfiles, "{\"profiles\":{}}", token);
        var info = new ProcessStartInfo(runtime.Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "-jar", installer, "--installClient", root })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start the loader installer.");
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            Stop(process);
            throw;
        }
        var report = await stdout + await stderr;
        Directory.CreateDirectory(paths.Logs);
        await File.WriteAllTextAsync(Path.Combine(paths.Logs, $"install-{instance.Id:N}.log"), report, token);
        if (process.ExitCode != 0 || !File.Exists(generatedFile))
            throw new InvalidOperationException($"The loader installer failed (exit {process.ExitCode}). See the installation log.");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = target + ".tmp";
        File.Copy(generatedFile, temp, overwrite: true);
        File.Move(temp, target, overwrite: true);
    }

    private static IEnumerable<DownloadFile> ReadInstallerLibraries(string root, JsonElement profile)
    {
        if (!profile.TryGetProperty("libraries", out var libraries)) yield break;
        foreach (var library in libraries.EnumerateArray())
        {
            if (!GameMetadata.Allowed(library) || !library.TryGetProperty("downloads", out var download)
                || !download.TryGetProperty("artifact", out var artifact) || string.IsNullOrEmpty(artifact.String("url")))
                continue;
            yield return GameMetadata.Artifact(root, artifact, GameMetadata.MavenPath(library.String("name")!));
        }
    }

    private async Task<LibraryDownload[]> CompleteAsync(InstanceConfig instance, LauncherSettings settings,
        GameMetadata metadata, string jar, IProgress<OperationProgress>? progress, bool download, CancellationToken token)
    {
        var root = settings.GameDirectory;
        var libraries = metadata.Libraries(root).ToArray();
        var files = libraries.Select(x => x.File).Append(metadata.Client(jar)).ToList();
        if (metadata.LoggingFile(root) is { } loggingFile)
            files.Add(loggingFile);

        if (metadata.AssetIndex(root, local: instance.LocalVersion is not null) is { } descriptor)
        {
            await EnsureAsync(descriptor, settings, download, token);
            var assets = await GameMetadata.ReadAsync(descriptor.Path, token);
            var objects = assets.GetProperty("objects").EnumerateObject().Select(x =>
            {
                var hash = x.Value.String("hash")!;
                if (hash.Length != 40 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("Invalid Minecraft asset hash.");
                var relative = hash[..2] + "/" + hash;
                return (x.Name, File: new DownloadFile("https://resources.download.minecraft.net/" + relative,
                    SafePath.Under(root, "assets/objects/" + relative), x.Value.Number("size"), hash));
            }).ToArray();
            files.AddRange(objects.Select(x => x.File));
            await ProcessFilesAsync(files, settings, progress, download, token);
            var virtualAssets = assets.TryGetProperty("virtual", out var legacy) && legacy.ValueKind == JsonValueKind.True;
            var mapResources = assets.TryGetProperty("map_to_resources", out var map) && map.ValueKind == JsonValueKind.True;
            foreach (var (name, asset) in objects)
            {
                if (virtualAssets)
                    CopyAsset(asset.Path, SafePath.Under(root, $"assets/virtual/{metadata.AssetId}/{name}"));
                if (mapResources)
                    CopyAsset(asset.Path, SafePath.Under(instances.GameFolder(settings, instance), $"resources/{name}"));
            }
        }
        else await ProcessFilesAsync(files, settings, progress, download, token);
        return libraries;
    }

    private Task ProcessFilesAsync(List<DownloadFile> files, LauncherSettings settings, IProgress<OperationProgress>? progress,
        bool download, CancellationToken token) => download
            ? downloads.FetchAllAsync(files.Where(x => x.Url.Length > 0), settings, "Game files", progress, token)
                .ContinueWith(async downloadTask =>
                {
                    await downloadTask;
                    foreach (var file in files.Where(x => x.Url.Length == 0))
                        await EnsureAsync(file, settings, false, token);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap()
            : Parallel.ForEachAsync(files.DistinctBy(x => x.Path), new ParallelOptions
            {
                CancellationToken = token, MaxDegreeOfParallelism = Math.Clamp(settings.ParallelDownloads, 1, 32)
            }, async (file, ct) => await EnsureAsync(file, settings, false, ct));

    private async Task EnsureAsync(DownloadFile file, LauncherSettings settings, bool download, CancellationToken token)
    {
        if (download && file.Url.Length != 0)
            await downloads.FetchAsync(file, settings.UseMirror, token);
        else if (!await Downloads.IsValidAsync(file.Path, file, token))
            throw new InvalidDataException($"Missing or damaged file: {Path.GetFileName(file.Path)}. Run Repair.");
    }

    private static void CopyAsset(string source, string target)
    {
        if (File.Exists(target)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(source, target);
    }

    public Task<LaunchResult> LaunchAsync(InstanceConfig instance, LauncherSettings settings, LaunchIdentity identity,
        IProgress<string>? log, IProgress<OperationProgress>? progress, Action? started, CancellationToken token) =>
        RunGameAsync(instance, settings, identity, log, progress, _ => started?.Invoke(), token);

    public Task<LaunchResult> LaunchDetachedAsync(InstanceConfig instance, LauncherSettings settings, LaunchIdentity identity,
        Action<string> started) => RunGameAsync(instance, settings, identity, null, null, started, CancellationToken.None);

    private async Task<LaunchResult> RunGameAsync(InstanceConfig instance, LauncherSettings settings, LaunchIdentity identity,
        IProgress<string>? log, IProgress<OperationProgress>? progress, Action<string> started, CancellationToken token)
    {
        if (!instance.Installed) throw new InvalidOperationException("Install this version before launching.");
        using var lease = instances.Enter(settings.GameDirectory, instance.Id);
        var root = settings.GameDirectory;
        using var sharedFolderLease = settings.VersionIsolation ? null : instances.Enter(root, InstanceService.SharedGameFolderLock);
        GameMetadata metadata;
        string jar;
        if (instance.LocalVersion is { } source)
        {
            (metadata, jar) = LocalVersions.Read(root, source);
        }
        else
        {
            var vanilla = await GameMetadata.ReadAsync(ManagedVersionFile(root, instance.GameVersion, "json"), token);
            metadata = instance.Loader == LoaderKind.Vanilla ? new GameMetadata(vanilla)
                : new(vanilla, await GameMetadata.ReadAsync(ProfileFile(root, instance), token));
            jar = ManagedVersionFile(root, instance.GameVersion, "jar");
        }
        progress?.Report(new("Verify files"));
        var libraries = await CompleteAsync(instance, settings, metadata, jar, progress, download: false, token);
        var runtime = await java.ResolveAsync(instance.JavaPath, metadata.Java, settings, instance.LocalVersion is not null, progress, token);
        var gameDir = instances.GameFolder(settings, instance);
        Directory.CreateDirectory(gameDir);
        var natives = SafePath.Under(InstanceService.PrivateFolder(root, instance), "natives");
        Directory.CreateDirectory(natives);
        foreach (var library in libraries.Where(x => x.Extract))
        {
            using var archive = ZipFile.OpenRead(library.File.Path);
            foreach (var entry in archive.Entries.Where(x => x.Name.Length > 0 &&
                !library.Exclude.Any(prefix => x.FullName.StartsWith(prefix, StringComparison.Ordinal))))
            {
                token.ThrowIfCancellationRequested();
                var nativeFile = SafePath.Under(natives, entry.FullName);
                Directory.CreateDirectory(Path.GetDirectoryName(nativeFile)!);
                entry.ExtractToFile(nativeFile, overwrite: true);
            }
        }

        var info = new ProcessStartInfo(runtime.Executable)
        {
            WorkingDirectory = gameDir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        var classpath = string.Join(Path.PathSeparator, libraries.Where(x => !x.Extract).Select(x => x.File.Path).Append(jar));
        var jarVersion = instance.LocalVersion is null
            ? metadata.Profile.String("jar") ?? instance.GameVersion
            : Path.GetFileNameWithoutExtension(jar);
        var data = new Dictionary<string, string>
        {
            ["auth_player_name"] = identity.Profile.Name,
            ["auth_uuid"] = identity.Profile.PlayerId.ToString("N"),
            ["auth_access_token"] = identity.AccessToken, ["auth_session"] = identity.AccessToken,
            ["auth_xuid"] = "", ["clientid"] = AccountService.ClientIdForAccount(identity.Profile, settings.MicrosoftClientId) ?? "",
            ["user_type"] = identity.Profile.Kind == AccountKind.Microsoft ? "msa" : "legacy",
            ["user_properties"] = "{}", ["version_name"] = metadata.Profile.String("id") ?? instance.GameVersion,
            ["version_type"] = metadata.Type, ["game_directory"] = gameDir,
            ["assets_root"] = Path.Combine(root, "assets"),
            ["assets_index_name"] = metadata.AssetIndex(root, local: instance.LocalVersion is not null) is { } assetIndex
                ? Path.GetFileNameWithoutExtension(assetIndex.Path) : metadata.AssetId,
            ["game_assets"] = Path.Combine(root, "assets", "virtual", metadata.AssetId),
            ["natives_directory"] = natives, ["launcher_name"] = "iFIC Launcher", ["launcher_version"] = "0.1.0beta",
            ["classpath"] = classpath, ["classpath_separator"] = Path.PathSeparator.ToString(),
            ["library_directory"] = Path.Combine(root, "libraries"), ["libraries_directory"] = Path.Combine(root, "libraries"),
            ["primary_jar"] = jar
        };
        string Expand(string value, bool jvmArgument = false)
        {
            foreach (var item in data)
            {
                // Forge-family bootstrap profiles use this JVM placeholder to identify the inherited client JAR.
                var replacement = jvmArgument && item.Key == "version_name"
                    ? jarVersion : item.Value;
                value = value.Replace("\u0024{" + item.Key + "}", replacement, StringComparison.Ordinal);
            }
            return value;
        }
        if (settings.MemoryAllocation?.CollectBeforeLaunch == true)
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
        info.ArgumentList.Add("-Xmx" + GameMemory.Resolve(instance, settings, GameMemory.Read()) + "M");
        var jvm = metadata.Arguments("jvm").ToArray();
        if (OperatingSystem.IsMacOS() && !jvm.Contains("-XstartOnFirstThread")) info.ArgumentList.Add("-XstartOnFirstThread");
        if (!jvm.Contains("-cp") && !jvm.Contains("-classpath"))
        {
            info.ArgumentList.Add("-cp");
            info.ArgumentList.Add(classpath);
        }
        if (!jvm.Any(x => x.StartsWith("-Djava.library.path=", StringComparison.Ordinal)))
            info.ArgumentList.Add("-Djava.library.path=" + natives);
        if (GameMetadata.Field(metadata.LoggingConfig, "argument") is { } logArg && metadata.LoggingFile(root) is { } logFile)
            info.ArgumentList.Add(logArg.Replace("\u0024{path}", logFile.Path, StringComparison.Ordinal));
        foreach (var arg in jvm.Select(value => Expand(value, jvmArgument: true)).Concat(instance.JvmArguments ?? []))
            info.ArgumentList.Add(arg);
        info.ArgumentList.Add(metadata.MainClass);
        foreach (var arg in metadata.Arguments("game").Select(value => Expand(value))) info.ArgumentList.Add(arg);

        Directory.CreateDirectory(paths.Logs);
        var logPath = Path.Combine(paths.Logs, $"game-{instance.Id:N}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}.log");
        var launchedAt = DateTime.UtcNow;
        await using var writer = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true };
        var synchronized = TextWriter.Synchronized(writer);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Minecraft.");
        started(logPath);
        var output = CaptureAsync(process.StandardOutput);
        var errors = CaptureAsync(process.StandardError);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException) { Stop(process); }
        await Task.WhenAll(output, errors);
        token.ThrowIfCancellationRequested();
        var crashFolder = Path.Combine(gameDir, "crash-reports");
        var crash = Directory.Exists(crashFolder)
            ? new DirectoryInfo(crashFolder).EnumerateFiles("*.txt").Where(x => x.LastWriteTimeUtc >= launchedAt)
                .MaxBy(x => x.LastWriteTimeUtc)?.FullName : null;
        return new(process.ExitCode, logPath, crash);

        async Task CaptureAsync(StreamReader reader)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                var safe = Redact(line, identity.AccessToken);
                synchronized.WriteLine(safe);
                log?.Report(safe);
            }
        }
    }

    public static string Redact(string line, string token) => string.IsNullOrEmpty(token) || token == "0"
        ? line : line.Replace(token, "[redacted]", StringComparison.Ordinal);

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    private static string ManagedVersionFile(string root, string version, string extension) =>
        File.Exists(PrivateVersionFile(root, version, "json")) ? PrivateVersionFile(root, version, extension)
            : LocalVersions.FilePath(root, version, extension);

    private static string PrivateVersionFile(string root, string version, string extension)
    {
        var id = SafePath.Segment(version);
        return SafePath.Under(root, $"ific-versions/{id}/{id}.{extension}");
    }

    private static string ProfileFile(string root, InstanceConfig instance) =>
        SafePath.Under(root, $"ific-profiles/{instance.Loader.ToString().ToLowerInvariant()}/" +
            $"{SafePath.Segment(instance.GameVersion)}/{SafePath.Segment(instance.LoaderVersion!)}.json");
}
