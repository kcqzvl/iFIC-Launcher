using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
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
