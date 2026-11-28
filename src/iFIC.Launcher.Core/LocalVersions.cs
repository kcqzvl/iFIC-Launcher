using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace iFIC.Launcher.Core;

public static class LocalVersions
{
    public static InstanceConfig[] Scan(string root)
    {
        try
        {
            var versions = SafePath.Under(root, "versions");
            if (!Directory.Exists(versions)) return [];
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return Directory.EnumerateDirectories(versions, "*", options)
                .Select(path => Inspect(root, Path.GetFileName(path)))
                .OfType<InstanceConfig>()
                .OrderBy(version => version.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return [];
        }
    }

    public static bool SameDirectory(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static string Folder(string root, LocalVersionSource source)
    {
        if (!SameDirectory(root, source.GameDirectory))
            throw new InvalidDataException("This version belongs to another game directory.");
        return SafePath.Under(root, $"versions/{SafePath.Segment(source.DirectoryName)}");
    }

    internal static string FilePath(string root, string id, string extension)
    {
        id = SafePath.Segment(id);
        return SafePath.Under(root, $"versions/{id}/{id}.{extension}");
    }

    internal static (GameMetadata Metadata, string Jar) Read(string root, LocalVersionSource source)
    {
        _ = Folder(root, source);
        var profiles = new List<JsonElement>();
        var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string? id = source.DirectoryName;
        var jarId = id;
        string? explicitJar = null;
        while (id is not null)
        {
            if (!visited.Add(id) || visited.Count > 32)
                throw new InvalidDataException("Invalid version inheritance.");
            using var stream = File.OpenRead(FilePath(root, id, "json"));
            using var document = JsonDocument.Parse(stream);
            var profile = document.RootElement;
            if (profile.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid version profile.");
            profiles.Add(profile.Clone());
            explicitJar ??= profile.String("jar");
            jarId = id;
            id = profile.String("inheritsFrom");
        }
        profiles.Reverse();
        var metadata = new GameMetadata(profiles[0], profiles[^1], profiles.Skip(1).SkipLast(1).ToArray());
        return (metadata, FilePath(root, explicitJar ?? jarId, "jar"));
    }

    private static InstanceConfig? Inspect(string root, string name)
    {
        try
        {
            var source = new LocalVersionSource(root, name);
            using var stream = File.OpenRead(FilePath(root, name, "json"));
            using var document = JsonDocument.Parse(stream);
            var profile = document.RootElement;
            if (profile.ValueKind != JsonValueKind.Object || profile.String("id") is null ||
                profile.String("mainClass") is null && profile.String("inheritsFrom") is null)
                return null;
            var game = profile.String("clientVersion") ?? profile.String("inheritsFrom") ?? profile.String("id")!;
            var installed = false;
            try
            {
                var (metadata, jar) = Read(root, source);
                game = profile.String("clientVersion") ?? metadata.Vanilla.String("clientVersion") ??
                    metadata.Vanilla.String("id") ?? game;
                installed = FilePresent(metadata.Client(jar)) && metadata.Libraries(root).All(library => FilePresent(library.File))
                    && (metadata.AssetIndex(root, local: true) is not { } index || FilePresent(index))
                    && (metadata.LoggingFile(root) is not { } log || FilePresent(log));
            }
            catch (Exception error) when (IsProfileError(error)) { }

            var (loader, loaderVersion) = Loader(profile, game);
            var key = Path.Combine(Path.TrimEndingDirectorySeparator(root), name);
            if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
            return new(id, name, game, loader, loaderVersion, Installed: installed, LocalVersion: source);
        }
        catch (Exception error) when (IsProfileError(error))
        {
            return null;
        }
    }

    internal static (LoaderKind Kind, string? Version) Loader(JsonElement profile, string game)
    {
        if (profile.TryGetProperty("arguments", out var args) && args.ValueKind == JsonValueKind.Object &&
            args.TryGetProperty("game", out var arguments) && arguments.ValueKind == JsonValueKind.Array)
        {
            var values = arguments.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString()).ToArray();
            var neoForge = Array.IndexOf(values, "--fml.neoForgeVersion");
            if (neoForge >= 0 && neoForge + 1 < values.Length) return (LoaderKind.NeoForge, values[neoForge + 1]);
        }
        if (profile.TryGetProperty("libraries", out var libraries) && libraries.ValueKind == JsonValueKind.Array)
        {
            foreach (var library in libraries.EnumerateArray())
            {
                var coordinate = GameMetadata.Field(library, "name")?.Split(':');
                if (coordinate is not { Length: >= 3 }) continue;
                var kind = (coordinate[0], coordinate[1]) switch
                {
                    ("net.fabricmc", "fabric-loader") => LoaderKind.Fabric,
                    ("org.quiltmc", "quilt-loader") => LoaderKind.Quilt,
                    ("net.minecraftforge", "forge") => LoaderKind.Forge,
                    ("net.neoforged", "neoforge" or "forge") => LoaderKind.NeoForge,
                    _ => LoaderKind.Vanilla
                };
                if (kind == LoaderKind.Vanilla) continue;
                var version = coordinate[2];
                if (kind is LoaderKind.Forge or LoaderKind.NeoForge)
                {
                    if (version.StartsWith(game + "-", StringComparison.Ordinal)) version = version[(game.Length + 1)..];
                    if (version.EndsWith("-" + game, StringComparison.Ordinal)) version = version[..^(game.Length + 1)];
                }
                return (kind, version);
            }
        }
        return (LoaderKind.Vanilla, null);
    }

    private static bool FilePresent(DownloadFile file)
    {
        var info = new FileInfo(file.Path);
        return info.Exists && info.Length > 0 && (file.Size == 0 || info.Length == file.Size);
    }

    private static bool IsProfileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or
            InvalidOperationException or ArgumentException or FormatException or IndexOutOfRangeException or PlatformNotSupportedException;
}
