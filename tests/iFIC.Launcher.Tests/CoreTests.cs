using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using iFIC.Launcher.Core;
using Xunit;

namespace iFIC.Launcher.Tests;

public sealed class CoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "iFIC tests \u6d4b\u8bd5 " + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ConfigurationRecoversPreviousAtomicSave()
    {
        var paths = new LauncherPaths(root);
        var store = new StateStore(paths);
        var initial = store.Load();
        store.Save(initial);
        store.Save(initial with { Settings = initial.Settings with { Language = "en" } });
        File.WriteAllText(paths.Config, "{broken");
        Assert.Equal("zh-CN", store.Load().Settings.Language);
        Assert.Equal("zh-CN", store.Load().Settings.Language);
    }

    [Fact]
    public async Task DuplicateSeparatesSavesAndDeleteRetainsSharedFiles()
    {
        var service = new InstanceService();
        var source = Profile();
        var folder = service.Folder(root, source);
        var save = Path.Combine(folder, "saves", "world", "level.dat");
        Directory.CreateDirectory(Path.GetDirectoryName(save)!);
        await File.WriteAllTextAsync(save, "my world", TestContextToken);
        var assets = Path.Combine(root, "assets");
        Directory.CreateDirectory(assets);
        var copy = await service.DuplicateAsync(root, source, "\u526f\u672c", TestContextToken);
        Assert.NotEqual(source.Id, copy.Id);
        Assert.False(copy.Installed);
        Assert.Equal("my world", await File.ReadAllTextAsync(Path.Combine(service.Folder(root, copy), "saves", "world", "level.dat"), TestContextToken));
        using (service.Enter(source.Id))
            Assert.Throws<InvalidOperationException>(() => service.Enter(source.Id));
        service.Delete(root, copy);
        Assert.True(File.Exists(save));
        Assert.True(Directory.Exists(assets));
    }

    [Fact]
    public async Task DiscoversInheritedAndFlattenedVersionsInTheSelectedDirectory()
    {
        void WriteVersion(string directory, string id, string profile, bool jar = false)
        {
            var path = Directory.CreateDirectory(Path.Combine(directory, "versions", id)).FullName;
            File.WriteAllText(Path.Combine(path, id + ".json"), profile);
            if (jar) File.WriteAllBytes(Path.Combine(path, id + ".jar"), [1]);
        }

        WriteVersion(root, "1.21.1", """{"id":"1.21.1","mainClass":"example.Main"}""", jar: true);
        WriteVersion(root, "Fabric test", """
            {"id":"Fabric test","inheritsFrom":"1.21.1","mainClass":"example.Fabric",
             "libraries":[{"name":"net.fabricmc:fabric-loader:0.18.4"}]}
            """);
        var library = Path.Combine(root, "libraries", "net", "fabricmc", "fabric-loader", "0.18.4");
        Directory.CreateDirectory(library);
        File.WriteAllBytes(Path.Combine(library, "fabric-loader-0.18.4.jar"), [1]);
        WriteVersion(root, "Example modpack", """
            {"id":"Example modpack","clientVersion":"1.21.1","mainClass":"example.NeoForge",
             "arguments":{"game":["--fml.neoForgeVersion","21.1.224"]}}
            """, jar: true);
        WriteVersion(root, "Incomplete", """{"id":"Incomplete","inheritsFrom":"missing"}""");
        WriteVersion(root, "Invalid", "{");
        var other = Path.Combine(root, "other");
        WriteVersion(other, "1.21.1", """{"id":"1.21.1","mainClass":"example.Main"}""", jar: true);

        var entries = LocalVersions.Scan(root);
        Assert.Equal(4, entries.Length);
        var fabric = Assert.Single(entries, x => x.Loader == LoaderKind.Fabric);
        Assert.Equal("1.21.1", fabric.GameVersion);
        Assert.True(fabric.Installed);
        Assert.Equal("21.1.224", Assert.Single(entries, x => x.Loader == LoaderKind.NeoForge).LoaderVersion);
        Assert.False(Assert.Single(entries, x => x.Name == "Incomplete").Installed);
        Assert.Equal(fabric.Id, Assert.Single(LocalVersions.Scan(root + Path.DirectorySeparatorChar), x => x.Name == fabric.Name).Id);
        Assert.NotEqual(Assert.Single(entries, x => x.Name == "1.21.1").Id, Assert.Single(LocalVersions.Scan(other)).Id);

        var service = new InstanceService();
        var settings = new LauncherSettings(root);
        var original = service.GameFolder(settings, fabric);
        Assert.Equal(Path.Combine(root, "versions", "Fabric test"), original);
        Assert.Equal(root, service.GameFolder(settings with { VersionIsolation = false }, fabric));
        Assert.Throws<InvalidOperationException>(() => service.Delete(root, fabric));
        var duplicate = await service.DuplicateAsync(root, fabric, "Copy", TestContextToken);
        Assert.NotEqual(original, service.GameFolder(settings, duplicate));
        Assert.True(duplicate.Installed);
    }

    [Fact]
    public void VersionIsolationDefaultsOnForOldSettingsAndPersistsWhenDisabled()
    {
        var paths = new LauncherPaths(root);
        Directory.CreateDirectory(root);
        File.WriteAllText(paths.Config, System.Text.Json.JsonSerializer.Serialize(new
        {
            schemaVersion = 1, settings = new { gameDirectory = root }, instances = Array.Empty<object>(), accounts = Array.Empty<object>()
        }));
        var store = new StateStore(paths);
        var loaded = store.Load();
        Assert.True(loaded.Settings.VersionIsolation);
        store.Save(loaded with { Settings = loaded.Settings with { VersionIsolation = false } });
        Assert.False(store.Load().Settings.VersionIsolation);
    }

    [Theory]
    [InlineData("mods/../example.jar")]
    [InlineData("../other")]
    [InlineData("/absolute")]
    [InlineData("D:\\other")]
    public void RejectsEscapingPaths(string relative) =>
        Assert.Throws<InvalidDataException>(() => SafePath.Under(root, relative));

    [Theory]
    [InlineData("1.8.0_462", "amd64", 8, Architecture.X64)]
    [InlineData("21.0.5", "aarch64", 21, Architecture.Arm64)]
    public void InspectsJavaMajorAndArchitecture(string version, string arch, int major, Architecture architecture)
    {
        var java = JavaRuntimeService.ParseInfo("java", $"    java.version = {version}\n    os.arch = {arch}\n");
        Assert.NotNull(java);
        Assert.Equal(major, java.Major);
        Assert.Equal(architecture, java.Architecture);
    }

    [Fact]
    public void OfflineIdentityIsStableAndLogTokenIsRedacted()
    {
        using var http = new HttpClient();
        var accounts = new AccountService(http, new(new(root)));
        var steve = accounts.Offline("Steve");
        Assert.Equal(Guid.Parse("5627dd98-e6be-3c21-b8a8-e92344183641"), steve.PlayerId);
        Assert.Equal(steve, accounts.Offline(" Steve "));
        Assert.Equal("token=[redacted]", GameService.Redact("token=whole-credential", "whole-credential"));
    }

    [Fact]
    public void AccountServiceInitializesMinecraftLaunchHttpClient()
    {
        using var http = new HttpClient();
        _ = new AccountService(http, new(new(root)));
        Assert.NotNull(MinecraftLaunch.Utilities.HttpUtil.FlurlClient);
    }

    [Fact]
    public void MicrosoftSignInUsesCustomIdOnlyWhenSelectedAndKeepsExistingAccountRegistration()
    {
        var custom = Guid.NewGuid().ToString("D");
        var previous = Guid.NewGuid().ToString("D");
        var settings = new LauncherSettings(root, MicrosoftClientId: custom);
        var projectClient = AccountService.ClientIdForSignIn(settings with { MicrosoftClientId = null });
        Assert.Equal(projectClient, AccountService.ClientIdForSignIn(settings));
        Assert.Equal(projectClient, AccountService.ClientIdForSignIn(settings with { MicrosoftSignIn = MicrosoftSignInMethod.DeviceCode }));
        Assert.Equal(custom, AccountService.ClientIdForSignIn(settings with { MicrosoftSignIn = MicrosoftSignInMethod.ClientId }));
        Assert.Null(AccountService.ClientIdForSignIn(settings with { MicrosoftSignIn = MicrosoftSignInMethod.ClientId, MicrosoftClientId = null }));

        var id = Guid.NewGuid();
        var profile = new AccountProfile(id, AccountKind.Microsoft, "Player", id, previous);
        Assert.Equal(previous, AccountService.ClientIdForAccount(profile, custom));
        Assert.Equal(custom, AccountService.ClientIdForAccount(profile with { MicrosoftClientId = null }, custom));
    }

    [Fact]
    public async Task MicrosoftBrowserSignInRejectsWrongStateAndExchangesCodeWithPkce()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var browser = new HttpClient(new HttpClientHandler { UseProxy = false });
        var opened = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exchange = new TaskCompletionSource<(Uri? Uri, string Form)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(request =>
        {
            exchange.SetResult((request.RequestUri, request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            return new(HttpStatusCode.BadRequest);
        }));
        var accounts = new AccountService(http, new(new(root)));
        var clientId = AccountService.ClientIdForSignIn(new(root)) ?? Guid.NewGuid().ToString("D");
        var signIn = accounts.SignInWithBrowserAsync(clientId, uri => opened.SetResult(uri), timeout.Token);
        var authorize = await opened.Task.WaitAsync(timeout.Token);
        var parameters = HttpUtility.ParseQueryString(authorize.Query);
        var redirect = parameters["redirect_uri"];
        Assert.Equal("login.microsoftonline.com", authorize.Host);
        Assert.Equal(clientId, parameters["client_id"]);
        Assert.Equal("S256", parameters["code_challenge_method"]);
        Assert.Equal("localhost", new Uri(redirect!).Host);

        using var invalid = await browser.GetAsync(redirect + "?state=invalid&code=wrong", timeout.Token);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.False(exchange.Task.IsCompleted);

        using var valid = await browser.GetAsync(redirect + "?state=" + parameters["state"] + "&code=expected", timeout.Token);
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => signIn);
        var request = await exchange.Task.WaitAsync(timeout.Token);
        var form = HttpUtility.ParseQueryString(request.Form);
        Assert.Equal("/consumers/oauth2/v2.0/token", request.Uri?.AbsolutePath);
        Assert.Equal(clientId, form["client_id"]);
        Assert.Equal("authorization_code", form["grant_type"]);
        Assert.Equal("expected", form["code"]);
        Assert.Equal(redirect, form["redirect_uri"]);
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]!)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(parameters["code_challenge"], challenge);
    }

    [Fact]
    public void ModrinthRequiresMatchingGameAndModLoader()
    {
        var fabric = Profile() with { Loader = LoaderKind.Fabric };
        var version = new ResourceVersion("v", "Mod", "1", "p", ["1.21.1"], ["fabric"], [], []);
        Assert.True(ResourceService.Compatible(fabric, ResourceKind.Mod, version));
        Assert.False(ResourceService.Compatible(fabric with { Loader = LoaderKind.Forge }, ResourceKind.Mod, version));
        Assert.False(ResourceService.Compatible(fabric with { GameVersion = "1.20.1" }, ResourceKind.ResourcePack, version));
        Assert.True(ResourceService.Compatible(fabric, ResourceKind.ResourcePack, version));
    }

    [Fact]
    public async Task ResumesVerifiedDownload()
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "client.jar");
        var data = Encoding.UTF8.GetBytes("complete");
        await File.WriteAllBytesAsync(path + ".ific-part", data[..3], TestContextToken);
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.Equal(3, request.Headers.Range?.Ranges.Single().From);
            var content = new ByteArrayContent(data[3..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(3, data.Length - 1, data.Length);
            return new(HttpStatusCode.PartialContent) { Content = content };
        }));
        await new Downloads(http).FetchAsync(new("https://example.invalid/client", path, data.Length,
            Convert.ToHexString(SHA1.HashData(data))), false, TestContextToken);
        Assert.Equal(data, await File.ReadAllBytesAsync(path, TestContextToken));
        Assert.False(File.Exists(path + ".ific-part"));
    }

    [Fact]
    public async Task DoesNotPromoteBadHash()
    {
        using var http = new HttpClient(new Handler(_ => new(HttpStatusCode.OK) { Content = new StringContent("unverified") }));
        var file = new DownloadFile("https://example.invalid/client", Path.Combine(root, "client.jar"),
            Sha1: new string('0', 40));
        await Assert.ThrowsAsync<InvalidDataException>(() => new Downloads(http).FetchAsync(file, false, TestContextToken));
        Assert.False(File.Exists(file.Path));
    }

    [Fact]
    public async Task CancelledDownloadDoesNotPromotePartialData()
    {
        using var cancellation = new CancellationTokenSource();
        using var http = new HttpClient(new Handler(_ =>
        {
            cancellation.Cancel();
            return new(HttpStatusCode.OK) { Content = new StringContent("some data") };
        }));
        var target = Path.Combine(root, "file.jar");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new Downloads(http).FetchAsync(new("https://example.invalid/file", target), false, cancellation.Token));
        Assert.False(File.Exists(target));
    }

    private static CancellationToken TestContextToken => CancellationToken.None;
    private static InstanceConfig Profile() => new(Guid.NewGuid(), "Original", "1.21.1", LoaderKind.Vanilla, null, Installed: true);
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
