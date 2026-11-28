using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace iFIC.Launcher.Core;

public sealed record ResourceInstallItem(string Title, ResourceKind Kind, ResourceVersion Version, bool Optional);
public interface IResourceService
{
    Task<ResourceProject[]> SearchAsync(InstanceConfig instance, ResourceKind kind, string search, CancellationToken token);
    Task<ResourceVersion[]> VersionsAsync(InstanceConfig instance, ResourceKind kind, string id, CancellationToken token);
    Task<ResourceInstallItem[]> PlanAsync(InstanceConfig instance, ResourceKind kind, ResourceProject project,
        ResourceVersion version, CancellationToken token);
    Task InstallAsync(LauncherSettings settings, InstanceConfig instance, IEnumerable<ResourceInstallItem> items,
        IProgress<OperationProgress>? progress, CancellationToken token, LocalResource? replace = null);
}

public sealed class ResourceService(Downloads downloads, InstanceService instances) : IResourceService
{
    private const string Api = "https://api.modrinth.com/v2";
    private const string Disabled = ".disabled";

    public string Folder(LauncherSettings settings, InstanceConfig instance, ResourceKind kind) =>
        SafePath.Under(instances.GameFolder(settings, instance), kind switch
        {
            ResourceKind.Mod => "mods", ResourceKind.ResourcePack => "resourcepacks", _ => "shaderpacks"
        });

    public LocalResource[] Local(LauncherSettings settings, InstanceConfig instance, ResourceKind kind)
    {
        var folder = Folder(settings, instance, kind);
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateFileSystemInfos()
            .Where(x => (x.Attributes & FileAttributes.ReparsePoint) == 0)
            .Where(x => x is DirectoryInfo ? kind != ResourceKind.Mod : Accepted(x.Name, kind))
            .Select(x => new LocalResource(x.Name, x.FullName, !x.Name.EndsWith(Disabled, StringComparison.OrdinalIgnoreCase),
                x is FileInfo file ? file.Length : 0))
            .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task ImportAsync(LauncherSettings settings, InstanceConfig instance, ResourceKind kind,
        string source, CancellationToken token)
    {
        using var lease = instances.Enter(settings.GameDirectory, instance.Id);
        using var sharedFolder = EnterSharedFolder(settings);
        var name = Path.GetFileName(source);
        if (!Accepted(name, kind)) throw new InvalidDataException("The chosen file type does not match this resource category.");
        var folder = Folder(settings, instance, kind);
        Directory.CreateDirectory(folder);
        var target = SafePath.Under(folder, name);
        var sibling = target.EndsWith(Disabled, StringComparison.OrdinalIgnoreCase)
            ? target[..^Disabled.Length] : target + Disabled;
        if (File.Exists(target) || File.Exists(sibling)) throw new IOException("A resource with the same name is already installed.");
        var temp = target + ".ific-part";
        try
        {
            await using (var input = File.OpenRead(source))
            await using (var output = new FileStream(temp, FileMode.CreateNew))
                await input.CopyToAsync(output, token);
            File.Move(temp, target);
        }
        finally { File.Delete(temp); }
    }

    public void Toggle(LauncherSettings settings, InstanceConfig instance, ResourceKind kind, LocalResource resource)
    {
        using var lease = instances.Enter(settings.GameDirectory, instance.Id);
        using var sharedFolder = EnterSharedFolder(settings);
        var folder = Folder(settings, instance, kind);
        var source = SafePath.Under(folder, SafePath.Segment(resource.Name));
        var target = resource.Enabled ? source + Disabled : source[..^Disabled.Length];
        if (Directory.Exists(source))
        {
            var disabledFolder = SafePath.Under(instances.GameFolder(settings, instance), ".ific-disabled/" + ProjectType(kind));
            Directory.CreateDirectory(disabledFolder);
            Directory.Move(source, SafePath.Under(disabledFolder, resource.Name));
        }
        else if (!resource.Enabled && Directory.Exists(resource.Path))
            Directory.Move(SafePath.Under(instances.GameFolder(settings, instance),
                ".ific-disabled/" + ProjectType(kind) + "/" + SafePath.Segment(resource.Name[..^Disabled.Length])), target);
        else File.Move(source, target);
    }

    public LocalResource[] LocalWithDisabled(LauncherSettings settings, InstanceConfig instance, ResourceKind kind)
    {
        var folder = SafePath.Under(instances.GameFolder(settings, instance), ".ific-disabled/" + ProjectType(kind));
        if (!Directory.Exists(folder)) return Local(settings, instance, kind);
        return Local(settings, instance, kind).Concat(new DirectoryInfo(folder).EnumerateDirectories()
            .Where(x => (x.Attributes & FileAttributes.ReparsePoint) == 0)
            .Select(x => new LocalResource(x.Name + Disabled, x.FullName, false, 0))).ToArray();
    }

    public void Delete(LauncherSettings settings, InstanceConfig instance, ResourceKind kind, LocalResource resource)
    {
        using var lease = instances.Enter(settings.GameDirectory, instance.Id);
        using var sharedFolder = EnterSharedFolder(settings);
        var path = SafePath.Under(Folder(settings, instance, kind), SafePath.Segment(resource.Name));
        if (!resource.Enabled && Directory.Exists(resource.Path))
            path = SafePath.Under(instances.GameFolder(settings, instance),
                ".ific-disabled/" + ProjectType(kind) + "/" + SafePath.Segment(resource.Name[..^Disabled.Length]));
        if (Directory.Exists(path)) Directory.Delete(path, true);
        else File.Delete(path);
    }

    public async Task<ResourceProject[]> SearchAsync(InstanceConfig instance, ResourceKind kind, string search, CancellationToken token)
    {
        if (kind == ResourceKind.Mod && instance.Loader == LoaderKind.Vanilla) return [];
        var groups = new List<string[]> { new[] { "project_type:" + ProjectType(kind) }, new[] { "versions:" + instance.GameVersion } };
        if (kind == ResourceKind.Mod) groups.Add(["categories:" + Loader(instance)]);
        var facets = Uri.EscapeDataString(JsonSerializer.Serialize(groups));
        using var result = await downloads.JsonAsync($"{Api}/search?limit=25&query={Uri.EscapeDataString(search)}&facets={facets}", token);
        return result.RootElement.GetProperty("hits").EnumerateArray().Select(x => new ResourceProject(
            x.String("project_id")!, x.String("title")!, x.String("description") ?? "", x.String("slug") ?? "")).ToArray();
    }

    public async Task<ResourceVersion[]> VersionsAsync(InstanceConfig instance, ResourceKind kind, string id, CancellationToken token)
    {
        var games = Uri.EscapeDataString(JsonSerializer.Serialize(new[] { instance.GameVersion }));
        var loaders = kind == ResourceKind.Mod ? "&loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { Loader(instance) })) : "";
        using var result = await downloads.JsonAsync($"{Api}/project/{Uri.EscapeDataString(id)}/version?game_versions={games}{loaders}", token);
        return result.RootElement.EnumerateArray().Select(ParseVersion)
            .Where(x => Compatible(instance, kind, x) && x.Files.Length != 0).ToArray();
    }

    public async Task<ResourceProject?> IdentifyAsync(LocalResource resource, CancellationToken token)
    {
        if (!File.Exists(resource.Path)) return null;
        await using var stream = File.OpenRead(resource.Path);
        var hash = Convert.ToHexStringLower(await SHA512.HashDataAsync(stream, token));
        try
        {
            using var version = await downloads.JsonAsync($"{Api}/version_file/{hash}?algorithm=sha512", token);
            var id = version.RootElement.String("project_id")!;
            using var project = await downloads.JsonAsync($"{Api}/project/{Uri.EscapeDataString(id)}", token);
            var data = project.RootElement;
            return new(id, data.String("title") ?? id, data.String("description") ?? "", data.String("slug") ?? "");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
    }

    public async Task<ResourceInstallItem[]> PlanAsync(InstanceConfig instance, ResourceKind kind, ResourceProject project,
        ResourceVersion version, CancellationToken token)
    {
        if (!Compatible(instance, kind, version)) throw new InvalidDataException("This Modrinth file is incompatible with the selected version.");
        var plan = new List<ResourceInstallItem>();
        var visited = new Dictionary<string, int>(StringComparer.Ordinal);
        await AddRequiredAsync(project.Title, kind, version, optional: false);
        return plan.ToArray();

        async Task AddRequiredAsync(string title, ResourceKind itemKind, ResourceVersion item, bool optional)
        {
            if (visited.TryGetValue(item.Id, out var previous))
            {
                if (optional || !plan[previous].Optional) return;
                plan[previous] = plan[previous] with { Optional = false };
            }
            else
            {
                visited.Add(item.Id, plan.Count);
                plan.Add(new(title, itemKind, item, optional));
            }
            if (visited.Count > 40) throw new InvalidDataException("The Modrinth dependency list is too large.");

            foreach (var dependency in item.Dependencies.Where(x => x.Type == "required" || !optional && x.Type == "optional")
                         .OrderByDescending(x => x.Type == "required"))
            {
                if (dependency.ProjectId is null && dependency.VersionId is null) continue;
                var optionalDep = optional || dependency.Type == "optional";
                ResourceVersion? exact = null;
                if (dependency.VersionId is { } versionId)
                {
                    using var pinned = await downloads.JsonAsync($"{Api}/version/{Uri.EscapeDataString(versionId)}", token);
                    exact = ParseVersion(pinned.RootElement);
                }
                var projectId = exact?.ProjectId ?? dependency.ProjectId!;
                using var info = await downloads.JsonAsync($"{Api}/project/{Uri.EscapeDataString(projectId)}", token);
                var data = info.RootElement;
                var dependencyKind = data.String("project_type") switch
                {
                    "mod" => (ResourceKind?)ResourceKind.Mod, "resourcepack" => ResourceKind.ResourcePack,
                    "shader" => ResourceKind.Shader, _ => null
                };
                var name = data.String("title") ?? projectId;
                if (dependencyKind is not { } nextKind)
                {
                    if (optionalDep) continue;
                    throw new InvalidDataException($"Unsupported Modrinth dependency: {name}.");
                }
                var next = exact ?? (await VersionsAsync(instance, nextKind, projectId, token)).FirstOrDefault();
                if (next is null || !Compatible(instance, nextKind, next))
                {
                    if (optionalDep) continue;
                    throw new InvalidDataException($"No compatible version for Modrinth dependency: {name}.");
                }
                await AddRequiredAsync(name, nextKind, next, optionalDep);
            }
        }
    }

    public async Task InstallAsync(LauncherSettings settings, InstanceConfig instance, IEnumerable<ResourceInstallItem> items,
        IProgress<OperationProgress>? progress, CancellationToken token, LocalResource? replace = null)
    {
        using var lease = instances.Enter(settings.GameDirectory, instance.Id);
        using var sharedFolder = EnterSharedFolder(settings);
        var plan = items.ToArray();
        var files = plan.Select(item =>
        {
            if (!Compatible(instance, item.Kind, item.Version)) throw new InvalidDataException("Incompatible Modrinth resource.");
            var file = item.Version.Files.FirstOrDefault(x => x.Primary) ?? item.Version.Files.First();
            if (file.Sha512.Length != 128 || !file.Sha512.All(Uri.IsHexDigit) || !Accepted(file.Name, item.Kind)
                || Downloads.RequireHttps(file.Url).Host != "cdn.modrinth.com")
                throw new InvalidDataException("Modrinth returned an invalid resource file.");
            var target = SafePath.Under(Folder(settings, instance, item.Kind), SafePath.Segment(file.Name));
            return new DownloadFile(file.Url, target, file.Size, Sha512: file.Sha512);
        }).ToArray();
        if (files.GroupBy(x => x.Path, OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            .Any(x => x.Select(file => file.Sha512).Distinct().Count() > 1))
            throw new InvalidDataException("Two Modrinth downloads use the same file name.");
        string? oldPath = null;
        if (replace is not null)
        {
            var folder = Folder(settings, instance, plan[0].Kind);
            oldPath = SafePath.Under(folder, SafePath.Segment(replace.Name));
            if (!File.Exists(oldPath)) throw new FileNotFoundException("The original resource no longer exists.", oldPath);
            if (!replace.Enabled) files[0] = files[0] with { Path = files[0].Path + Disabled };
        }
        foreach (var file in files)
        {
            if (file.Path == oldPath) continue;
            var alternate = file.Path.EndsWith(Disabled, StringComparison.OrdinalIgnoreCase)
                ? file.Path[..^Disabled.Length] : file.Path + Disabled;
            if (File.Exists(alternate) ||
                File.Exists(file.Path) && !await Downloads.IsValidAsync(file.Path, file, token))
                throw new IOException($"A different copy of {Path.GetFileName(file.Path)} already exists.");
        }
        var sourceSettings = settings with { UseMirror = false };
        if (oldPath is null)
        {
            await downloads.FetchAllAsync(files, sourceSettings, "Modrinth", progress, token);
            return;
        }
        await downloads.FetchAllAsync(files.Skip(1), sourceSettings, "Modrinth", progress, token);
        await downloads.FetchAsync(files[0], false, token);
        if (!string.Equals(oldPath, files[0].Path, OperatingSystem.IsLinux() ? StringComparison.Ordinal :
                StringComparison.OrdinalIgnoreCase)) File.Delete(oldPath);
    }

    private IDisposable? EnterSharedFolder(LauncherSettings settings) =>
        settings.VersionIsolation ? null : instances.Enter(settings.GameDirectory, InstanceService.SharedGameFolderLock);

    public static bool Compatible(InstanceConfig instance, ResourceKind kind, ResourceVersion version) =>
        version.GameVersions.Contains(instance.GameVersion, StringComparer.Ordinal) &&
        (kind != ResourceKind.Mod || instance.Loader != LoaderKind.Vanilla && version.Loaders.Contains(Loader(instance), StringComparer.Ordinal));

    private static bool Accepted(string name, ResourceKind kind)
    {
        var enabled = name.EndsWith(Disabled, StringComparison.OrdinalIgnoreCase) ? name[..^Disabled.Length] : name;
        var extension = Path.GetExtension(enabled);
        return extension.Equals(kind == ResourceKind.Mod ? ".jar" : ".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static string Loader(InstanceConfig instance) => instance.Loader.ToString().ToLowerInvariant();
    private static string ProjectType(ResourceKind kind) => kind switch { ResourceKind.Mod => "mod", ResourceKind.ResourcePack => "resourcepack", _ => "shader" };
    private static string[] Strings(JsonElement data, string property) => data.GetProperty(property).EnumerateArray().Select(x => x.GetString()!).ToArray();

    private static ResourceVersion ParseVersion(JsonElement data) => new(
        data.String("id")!, data.String("name") ?? "", data.String("version_number") ?? "", data.String("project_id")!,
        Strings(data, "game_versions"), Strings(data, "loaders"),
        data.GetProperty("files").EnumerateArray().Select(x => new ResourceFile(
            x.String("filename")!, x.String("url")!, x.GetProperty("hashes").String("sha512") ?? "",
            x.Number("size"), x.GetProperty("primary").GetBoolean())).ToArray(),
        data.GetProperty("dependencies").EnumerateArray().Select(x => new ResourceDependency(
            x.String("project_id"), x.String("version_id"), x.String("dependency_type") ?? "")).ToArray());
}
