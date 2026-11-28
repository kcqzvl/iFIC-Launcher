namespace iFIC.Launcher.Core;

public enum LoaderKind { Vanilla, Fabric, Quilt, Forge, NeoForge }
public enum AccountKind { Offline, Microsoft }
public enum MicrosoftSignInMethod { Browser, DeviceCode, ClientId }
public enum ResourceKind { Mod, ResourcePack, Shader }
public enum ThemeMode { Wallpaper, Default, Custom }
public enum LauncherBrandIcon { Rainbow, Pastel, White }
public enum SurfaceMaterial { Acrylic, Transparent, Blur, Mica }
public sealed record ThemeLayerSettings(string? Color, int Opacity, SurfaceMaterial Material, int SaturationOpacity = 0,
    int BlurStrength = 60);
public sealed record MemoryAllocationSettings(bool Automatic = true, int CustomMiB = 4096, bool CollectBeforeLaunch = false);
public sealed record LocalVersionSource(string GameDirectory, string DirectoryName, bool UseSourceFolder = true);

public sealed record InstanceConfig(
    Guid Id, string Name, string GameVersion, LoaderKind Loader, string? LoaderVersion,
    string? JavaPath = null, int MemoryMiB = 4096, string[]? JvmArguments = null,
    bool Installed = false, DateTimeOffset? LastPlayed = null, bool? OverrideMemory = null,
    LocalVersionSource? LocalVersion = null, string? ManagedGameDirectory = null, string? LoaderApiVersion = null);

public sealed record AccountProfile(Guid Id, AccountKind Kind, string Name, Guid PlayerId, string? MicrosoftClientId = null);
public sealed record LaunchIdentity(AccountProfile Profile, string AccessToken);
public sealed record GameVersion(string Id, string Type, string Url, string? Sha1);
public sealed record LoaderVersion(string Id, bool Stable, string? Coordinate = null);
public sealed record OperationProgress(string Message, int Completed = 0, int Total = 0);
public sealed record LocalResource(string Name, string Path, bool Enabled, long Size);
public sealed record ResourceProject(string Id, string Title, string Description, string Slug);
public sealed record ResourceDependency(string? ProjectId, string? VersionId, string Type);
public sealed record ResourceFile(string Name, string Url, string Sha512, long Size, bool Primary);
public sealed record ResourceVersion(string Id, string Name, string Number, string ProjectId,
    string[] GameVersions, string[] Loaders, ResourceFile[] Files, ResourceDependency[] Dependencies);

public sealed record LauncherSettings(string GameDirectory, string Language = "zh-CN",
    bool UseMirror = false, int ParallelDownloads = 8, string? MicrosoftClientId = null,
    Guid? SelectedInstance = null, Guid? SelectedAccount = null,
    string? WallpaperPath = null, ThemeMode Theme = ThemeMode.Wallpaper, string? CustomThemeColor = null,
    int ThemeOpacity = 100, SurfaceMaterial Material = SurfaceMaterial.Acrylic,
    ThemeLayerSettings? PageTheme = null, ThemeLayerSettings? SecondaryTheme = null,
    ThemeLayerSettings? BackgroundTheme = null, ThemeLayerSettings? ContentTheme = null,
    string? LauncherTitle = null, MemoryAllocationSettings? MemoryAllocation = null,
    MicrosoftSignInMethod MicrosoftSignIn = MicrosoftSignInMethod.Browser, bool VersionIsolation = true,
    bool StatusPopupDraggable = true, string? FontColor = null, string? AvatarShadowColor = null,
    string? IconColor = null, LauncherBrandIcon BrandIcon = LauncherBrandIcon.Rainbow);

public sealed class LauncherPaths(string dataDirectory)
{
    public string DataDirectory { get; } = Path.GetFullPath(dataDirectory);
    public string DefaultGameDirectory => Path.Combine(DataDirectory, "game");
    public string Logs => Path.Combine(DataDirectory, "logs");
    public string Config => Path.Combine(DataDirectory, "launcher.json");

    public static LauncherPaths Default()
    {
        if (OperatingSystem.IsMacOS())
            return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Library", "Application Support", "iFIC Launcher"));
        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var parent = !string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg)
                ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return new(Path.Combine(parent, "ific-launcher"));
        }
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iFIC Launcher"));
    }
}

public sealed record DirectoryVersionSelection(string GameDirectory, Guid InstanceId);

public sealed record LauncherState(int SchemaVersion, LauncherSettings Settings,
    InstanceConfig[] Instances, AccountProfile[] Accounts, DirectoryVersionSelection[]? DirectorySelections = null);
