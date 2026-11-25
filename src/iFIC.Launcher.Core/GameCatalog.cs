using System.Text.Json;
using System.Xml.Linq;

namespace iFIC.Launcher.Core;

public sealed class GameCatalog(HttpClient http, Downloads downloads)
{
    public const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    private readonly SemaphoreSlim indexLock = new(1);
    private GameVersion[]? cache;

    public Task<GameVersion[]> VersionsAsync(CancellationToken token) => ReadVersionsAsync(false, token);

    public Task<GameVersion[]> RefreshVersionsAsync(CancellationToken token) => ReadVersionsAsync(true, token);

    private async Task<GameVersion[]> ReadVersionsAsync(bool refresh, CancellationToken token)
    {
        await indexLock.WaitAsync(token);
        try
        {
            if (!refresh && cache is not null) return cache;
            using var manifest = await downloads.JsonAsync(ManifestUrl, token);
            return cache = manifest.RootElement.GetProperty("versions").EnumerateArray()
                .Select(x => new GameVersion(x.String("id")!, x.String("type")!, x.String("url")!, x.String("sha1")))
                .ToArray();
        }
        finally { indexLock.Release(); }
    }

    public async Task<LoaderVersion[]> LoadersAsync(string game, LoaderKind loader, CancellationToken token)
    {
        var id = Uri.EscapeDataString(game);
        if (loader == LoaderKind.Vanilla) return [];
        if (loader is LoaderKind.Fabric or LoaderKind.Quilt)
        {
            var url = loader == LoaderKind.Fabric ? $"https://meta.fabricmc.net/v2/versions/loader/{id}"
                : $"https://meta.quiltmc.org/v3/versions/loader/{id}";
            using var results = await downloads.JsonAsync(url, token);
            return results.RootElement.EnumerateArray().Select(x => x.GetProperty("loader"))
                .Select(x => new LoaderVersion(x.String("version")!, IsStable(x))).ToArray();
        }

        var (feed, _) = ForgeRepository(game, loader);
        using var response = await http.GetAsync(feed + "/maven-metadata.xml", token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        var xml = await XDocument.LoadAsync(stream, LoadOptions.None, token);
        var prefix = loader == LoaderKind.Forge || game == "1.20.1"
            ? game + "-" : NeoPrefix(game);
        if (prefix is null) return [];
        return xml.Descendants("version")
            .Select(x => x.Value)
            .Where(x => x.StartsWith(prefix, StringComparison.Ordinal))
            .Reverse()
            .Select(x => new LoaderVersion(loader == LoaderKind.Forge || game == "1.20.1" ? x[prefix.Length..] : x,
                StableVersion(x), x)).ToArray();
    }

    public static (string Repository, string Artifact) ForgeRepository(string game, LoaderKind loader) =>
        loader == LoaderKind.Forge
            ? ("https://maven.minecraftforge.net/net/minecraftforge/forge", "forge")
            : game == "1.20.1"
                ? ("https://maven.neoforged.net/releases/net/neoforged/forge", "forge")
                : ("https://maven.neoforged.net/releases/net/neoforged/neoforge", "neoforge");

    private static string? NeoPrefix(string game)
    {
        var parts = game.Split('.');
        if (parts.Length is < 2 or > 3 || parts[0] != "1" || !int.TryParse(parts[1], out var minor) ||
            minor < 20 || parts.Length == 3 && !int.TryParse(parts[2], out _)) return null;
        return $"{minor}.{(parts.Length == 3 ? parts[2] : "0")}.";
    }

    private static bool IsStable(JsonElement value) => value.TryGetProperty("stable", out var stable) &&
        stable.ValueKind is JsonValueKind.True or JsonValueKind.False ? stable.GetBoolean() : StableVersion(value.String("version")!);
    private static bool StableVersion(string value) => !value.Contains("beta", StringComparison.OrdinalIgnoreCase) &&
        !value.Contains("alpha", StringComparison.OrdinalIgnoreCase) && !value.Contains("-rc", StringComparison.OrdinalIgnoreCase);
}
