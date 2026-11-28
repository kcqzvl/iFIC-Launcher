using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace iFIC.Launcher.Core;

internal sealed record GameMetadata(JsonElement Vanilla, JsonElement Profile, JsonElement[]? ParentProfiles = null)
{
    internal static string Platform => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "osx" : "linux";
    internal static string ArchitectureName => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
    internal string Type => Value("type") ?? "release";
    internal string MainClass => Value("mainClass")
        ?? throw new InvalidDataException("Minecraft main class is missing.");
    internal string AssetId => Field(Descriptor("assetIndex"), "id") ?? Value("assets") ?? "legacy";
    private IEnumerable<JsonElement> Profiles =>
        new[] { Vanilla }.Concat(ParentProfiles ?? []).Append(Profile).Distinct();

    private string? Value(string name) => Profiles.Reverse().Select(profile => Field(profile, name)).FirstOrDefault(value => value is not null);

    private JsonElement Descriptor(string name) => Profiles.Reverse()
        .Select(profile => ObjectProperty(profile, name)).FirstOrDefault(value => value.ValueKind == JsonValueKind.Object);

    internal DownloadFile Client(string path)
    {
        var client = Profiles.Reverse().Select(profile => ObjectProperty(ObjectProperty(profile, "downloads"), "client"))
            .FirstOrDefault(value => value.ValueKind == JsonValueKind.Object);
        return Download(client, path);
    }

    internal DownloadFile? AssetIndex(string root, bool local = false)
    {
        var index = Descriptor("assetIndex");
        if (index.ValueKind != JsonValueKind.Object) return null;
        var id = SafePath.Segment(AssetId);
        var file = Download(index, SafePath.Under(root, $"assets/indexes/{id}.json"));
        if (local && file.Sha1 is { Length: 40 } hash && hash.All(Uri.IsHexDigit) && !MatchesHash(file.Path, hash))
            return file with { Path = SafePath.Under(root, $"assets/indexes/{id}-{hash}.json") };
        return file;
    }

    private static bool MatchesHash(string path, string sha1)
    {
        if (!File.Exists(path)) return false;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(stream))
            .Equals(sha1, StringComparison.OrdinalIgnoreCase);
    }

    internal JsonElement LoggingConfig => Profiles.Reverse().Select(profile => ObjectProperty(ObjectProperty(profile, "logging"), "client"))
        .FirstOrDefault(value => value.ValueKind == JsonValueKind.Object);

    internal DownloadFile? LoggingFile(string root)
    {
        var file = ObjectProperty(LoggingConfig, "file");
        return Field(file, "id") is { } id ? Download(file, SafePath.Under(root, "assets/log_configs/" + SafePath.Segment(id))) : null;
    }

    private static DownloadFile Download(JsonElement data, string path) =>
        data.ValueKind == JsonValueKind.Object ? new(data.String("url") ?? "", path, data.Number("size"), data.String("sha1")) : new("", path);

    private static JsonElement ObjectProperty(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;
    internal JavaRequirement Java
    {
        get
        {
            var java = Descriptor("javaVersion");
            if (java.ValueKind != JsonValueKind.Object)
                return new(8, "jre-legacy");
            return new((int)java.Number("majorVersion"), java.String("component") ?? "jre-legacy");
        }
    }

    internal static async Task<JsonElement> ReadAsync(string file, CancellationToken token)
    {
        await using var stream = File.OpenRead(file);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return doc.RootElement.Clone();
    }

    internal IEnumerable<LibraryDownload> Libraries(string root)
    {
        var entries = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var source in Profiles)
        {
            if (!source.TryGetProperty("libraries", out var libraries)) continue;
            foreach (var item in libraries.EnumerateArray())
            {
                if (!Allowed(item)) continue;
                var name = item.String("name") ?? throw new InvalidDataException("Library without a coordinate.");
                var parts = name.Split(':');
                if (parts.Length is < 3 or > 4) throw new InvalidDataException($"Invalid library coordinate: {name}");
                var key = string.Join(':', parts.Take(2).Append(parts.Length == 4 ? parts[3] : ""));
                entries[key] = item;
            }
        }

        foreach (var library in entries.Values)
        {
            var name = library.String("name")!;
            if (library.TryGetProperty("downloads", out var descriptors))
            {
                if (descriptors.TryGetProperty("artifact", out var artifact))
                    yield return new(Artifact(root, artifact, MavenPath(name)), false, []);
                if (library.TryGetProperty("natives", out var natives) && natives.String(Platform) is { } format
                    && descriptors.TryGetProperty("classifiers", out var classifiers))
                {
                    var classifier = format.Replace("\u0024{arch}", "64", StringComparison.Ordinal);
                    if (ArchitectureName == "arm64" && classifiers.TryGetProperty(classifier + "-arm64", out var arm))
                        yield return new(Artifact(root, arm, MavenPath(name + ":" + classifier + "-arm64")), true, Exclusions(library));
                    else if (classifiers.TryGetProperty(classifier, out var native) && ArchitectureName != "arm64")
                        yield return new(Artifact(root, native, MavenPath(name + ":" + classifier)), true, Exclusions(library));
                    else if (ArchitectureName == "arm64")
                        throw new PlatformNotSupportedException("This Minecraft version needs x64 Java and x64 launcher under Rosetta.");
                }
            }
            else
            {
                var path = MavenPath(name);
                var repository = library.String("url") ?? "https://libraries.minecraft.net/";
                yield return new(new(repository.TrimEnd('/') + "/" + path, SafePath.Under(root, "libraries/" + path)), false, []);
            }
        }
    }

    internal IEnumerable<string> Arguments(string type)
    {
        if (type == "game" && Value("minecraftArguments") is { } legacy)
        {
            foreach (var match in Regex.Matches(legacy, @"[^\s""]+|""([^""]*)""").Cast<Match>())
                yield return match.Groups[1].Success ? match.Groups[1].Value : match.Value;
            yield break;
        }
        foreach (var doc in Profiles)
        {
            if (!doc.TryGetProperty("arguments", out var args) || !args.TryGetProperty(type, out var values)) continue;
            foreach (var value in values.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.String) yield return value.GetString()!;
                else if (Allowed(value))
                {
                    var data = value.GetProperty("value");
                    if (data.ValueKind == JsonValueKind.String) yield return data.GetString()!;
                    else foreach (var part in data.EnumerateArray()) yield return part.GetString()!;
                }
            }
        }
    }

    private static string[] Exclusions(JsonElement item) =>
        item.TryGetProperty("extract", out var extract) && extract.TryGetProperty("exclude", out var list)
            ? list.EnumerateArray().Select(x => x.GetString()!).ToArray() : ["META-INF/"];

    internal static DownloadFile Artifact(string root, JsonElement artifact, string fallback) => new(
        artifact.String("url") ?? "", SafePath.Under(root, "libraries/" + (artifact.String("path") ?? fallback)),
        artifact.Number("size"), artifact.String("sha1"));

    internal static string MavenPath(string name)
    {
        var type = name.Split('@');
        var parts = type[0].Split(':');
        var classifier = parts.Length == 4 ? "-" + parts[3] : "";
        var ext = type.Length == 2 ? type[1] : "jar";
        return $"{parts[0].Replace('.', '/')}/{parts[1]}/{parts[2]}/{parts[1]}-{parts[2]}{classifier}.{ext}";
    }

    internal static bool Allowed(JsonElement value)
    {
        if (!value.TryGetProperty("rules", out var rules)) return true;
        var allowed = false;
        foreach (var rule in rules.EnumerateArray())
        {
            if (rule.TryGetProperty("features", out var features) &&
                features.EnumerateObject().Any(x => x.Value.ValueKind == JsonValueKind.True)) continue;
            if (rule.TryGetProperty("os", out var os))
            {
                if (os.String("name") is { } name && name != Platform) continue;
                if (os.String("arch") is { } arch && !(ArchitectureName == "x64" && arch is "x64" or "amd64" or "x86_64")
                    && !(ArchitectureName == "arm64" && arch is "arm64" or "aarch64")) continue;
                if (os.String("version") is { } version && !Regex.IsMatch(Environment.OSVersion.VersionString,
                        version, RegexOptions.None, TimeSpan.FromMilliseconds(100))) continue;
            }
            allowed = rule.String("action") == "allow";
        }
        return allowed;
    }

    internal static string? Field(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object ? value.String(property) : null;
    public GameMetadata(JsonElement vanilla) : this(vanilla, JsonSerializer.SerializeToElement(new { })) { }
}

internal sealed record LibraryDownload(DownloadFile File, bool Extract, string[] Exclude);
