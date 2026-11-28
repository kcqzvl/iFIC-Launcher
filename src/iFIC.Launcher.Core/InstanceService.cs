using System.Text.Json;

namespace iFIC.Launcher.Core;

public sealed class InstanceService
{
    internal static readonly Guid SharedGameFolderLock = new("3a99ad8d-c4b3-4f89-82bf-c16b41dbeaeb");
    private static readonly string[] PlayerFolders = ["saves", "mods", "resourcepacks", "shaderpacks", "config", "screenshots"];
    private static readonly string[] PlayerFiles = ["options.txt", "optionsof.txt", "servers.dat", "icon.png"];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> busy = new();

    public IDisposable Enter(Guid id)
    {
        if (!busy.TryAdd(id, 0))
            throw new InvalidOperationException("An operation is already running for this version.");
        return new Lease(() => busy.TryRemove(id, out _));
    }

    internal IDisposable Enter(string root, Guid id)
    {
        var local = Enter(id);
        try
        {
            var locks = SafePath.Under(root, "instance-locks");
            Directory.CreateDirectory(locks);
            FileStream file;
            try
            {
                file = new FileStream(SafePath.Under(locks, $"{id:N}.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException error) when ((error.HResult & 0xffff) is 11 or 13 or 32 or 33)
            {
                throw new InstanceInUseException(error);
            }
            return new Lease(() =>
            {
                try { file.Dispose(); }
                finally { local.Dispose(); }
            });
        }
        catch
        {
            local.Dispose();
            throw;
        }
    }

    public string Folder(string root, InstanceConfig instance) =>
        instance.LocalVersion is { UseSourceFolder: true } local
            ? LocalVersions.Folder(root, local)
            : PrivateFolder(root, instance);

    internal static string PrivateFolder(string root, InstanceConfig instance) =>
        SafePath.Under(root, "instances/" + instance.Id.ToString("N"));

    public bool HasPrivateFolder(string root, InstanceConfig instance)
    {
        try { return Directory.Exists(PrivateFolder(root, instance)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    public string GameFolder(LauncherSettings settings, InstanceConfig instance) =>
        settings.VersionIsolation ? Folder(settings.GameDirectory, instance) : settings.GameDirectory;

    public bool HasPlayerData(string root, InstanceConfig instance)
    {
        var folder = Folder(root, instance);
        return PlayerFolders.Any(name => Directory.Exists(Path.Combine(folder, name))) ||
            PlayerFiles.Any(name => File.Exists(Path.Combine(folder, name)));
    }

    public InstanceConfig Create(string name, GameVersion game, LoaderKind loader, LoaderVersion? version)
    {
        name = ValidateName(name);
        if (loader != LoaderKind.Vanilla && version is null)
            throw new ArgumentException("Select a loader version.");
        return new(Guid.NewGuid(), name, game.Id, loader, version?.Id);
    }

    public async Task<InstanceConfig> DuplicateAsync(string root, InstanceConfig instance, string name, CancellationToken token)
    {
        using var lease = Enter(root, instance.Id);
        var copy = instance with { Id = Guid.NewGuid(), Name = ValidateName(name), LastPlayed = null,
            Installed = instance.LocalVersion is not null && instance.Installed,
            LocalVersion = instance.LocalVersion is { } local ? local with { UseSourceFolder = false } : null };
        await CopyPlayerDataAsync(Folder(root, instance), Folder(root, copy), token);
        return copy;
    }

    public async Task<InstanceConfig> ImportAsync(string root, string source, CancellationToken token)
    {
        source = Path.GetFullPath(source);
        var name = new DirectoryInfo(source).Name;
        var profile = Path.Combine(source, name + ".json");
        if (!File.Exists(profile))
            throw new InvalidDataException("Choose a version folder inside versions that contains its matching version JSON.");
        await using var stream = File.OpenRead(profile);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        var json = doc.RootElement;
        var game = json.String("inheritsFrom") ?? json.String("id") ?? throw new InvalidDataException("Missing version ID.");
        var loader = LoaderKind.Vanilla;
        string? loaderVersion = null;
        if (json.TryGetProperty("libraries", out var libraries))
        {
            foreach (var library in libraries.EnumerateArray())
            {
                var coordinate = library.String("name")?.Split(':');
                if (coordinate is not { Length: >= 3 }) continue;
                (loader, loaderVersion) = (coordinate[0], coordinate[1]) switch
                {
                    ("net.fabricmc", "fabric-loader") => (LoaderKind.Fabric, coordinate[2]),
                    ("org.quiltmc", "quilt-loader") => (LoaderKind.Quilt, coordinate[2]),
                    ("net.minecraftforge", "forge") => (LoaderKind.Forge, coordinate[2].Replace(game + "-", "", StringComparison.Ordinal)),
                    ("net.neoforged", "neoforge") => (LoaderKind.NeoForge, coordinate[2]),
                    ("net.neoforged", "forge") => (LoaderKind.NeoForge, coordinate[2].Replace(game + "-", "", StringComparison.Ordinal)),
                    _ => (loader, loaderVersion)
                };
            }
        }
        if (loader == LoaderKind.Vanilla && json.String("inheritsFrom") is not null)
            throw new InvalidDataException("The imported profile uses an unrecognized loader.");
        var instance = new InstanceConfig(Guid.NewGuid(), ValidateName(name), game, loader, loaderVersion);
        await CopyPlayerDataAsync(source, Folder(root, instance), token);
        return instance;
    }

    public void Delete(string root, InstanceConfig instance)
    {
        if (instance.LocalVersion is { UseSourceFolder: true })
            throw new InvalidOperationException("This version is managed in the game directory.");
        using var lease = Enter(root, instance.Id);
        var folder = Folder(root, instance);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    public static string ValidateName(string name) => name.Trim() is { Length: > 0 and <= 80 } value
        ? value : throw new ArgumentException("Enter a version name between 1 and 80 characters.");

    private static async Task CopyPlayerDataAsync(string source, string target, CancellationToken token)
    {
        try
        {
            Directory.CreateDirectory(target);
            foreach (var name in PlayerFolders)
            {
                var sourceFolder = SafePath.Under(source, name);
                if (!Directory.Exists(sourceFolder)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(sourceFolder, "*", options))
                    await CopyAsync(file, SafePath.Under(target, Path.GetRelativePath(source, file)), token);
            }
            foreach (var name in PlayerFiles)
            {
                var path = SafePath.Under(source, name);
                if (File.Exists(path)) await CopyAsync(path, SafePath.Under(target, name), token);
            }
        }
        catch
        {
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            throw;
        }
    }

    private static async Task CopyAsync(string source, string target, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await using var input = File.OpenRead(source);
        await using var output = File.Create(target);
        await input.CopyToAsync(output, token);
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private Action? action = release;
        public void Dispose() => Interlocked.Exchange(ref action, null)?.Invoke();
    }
}

public sealed class InstanceInUseException(Exception? error)
    : InvalidOperationException("This version is already running or being modified. Open a separate version for another game.", error);

internal static class JsonFields
{
    public static string? String(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    public static long Number(this JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt64(out var n) ? n : 0;
}

public static class SafePath
{
    public static string Under(string root, string relative, bool inspectLinks = true)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new InvalidDataException($"Invalid relative path: {relative}");
        var parts = relative.Replace('\\', '/').Split('/');
        if (parts.Any(x => x is "" or "." or ".." || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || OperatingSystem.IsWindows() && (x.EndsWith('.') || x.EndsWith(' '))))
            throw new InvalidDataException($"Invalid relative path: {relative}");
        var path = Path.GetFullPath(root);
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            if (inspectLinks)
            {
                try
                {
                    if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidDataException($"Unexpected linked path: {relative}");
                }
                catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
            }
        }
        return path;
    }

    public static string Segment(string value)
    {
        if (value.Contains('/') || value.Contains('\\')) throw new InvalidDataException("Invalid file name.");
        _ = Under(Path.GetTempPath(), value, inspectLinks: false);
        return value;
    }
}
