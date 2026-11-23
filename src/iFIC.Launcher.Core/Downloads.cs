using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace iFIC.Launcher.Core;

public sealed record DownloadFile(string Url, string Path, long Size = 0, string? Sha1 = null, string? Sha512 = null);

public sealed class Downloads(HttpClient http)
{
    public async Task<JsonDocument> JsonAsync(string url, CancellationToken token)
    {
        RequireHttps(url);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token);
        return await JsonDocument.ParseAsync(input, cancellationToken: token);
    }

    public async Task FetchAsync(DownloadFile file, bool mirror, CancellationToken token)
    {
        RequireHttps(file.Url);
        if (await IsValidAsync(file.Path, file, token)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file.Path)!);
        var temporary = file.Path + ".ific-part";
        RejectLink(temporary);
        var mirroredUrl = mirror && (file.Sha1 is not null || file.Sha512 is not null)
            ? MirrorUrl(file.Url) : file.Url;
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await TransferAsync(attempt == 0 ? mirroredUrl : file.Url, temporary, file, token);
                if (!await IsValidAsync(temporary, file, token))
                {
                    File.Delete(temporary);
                    throw new InvalidDataException($"Download verification failed: {Path.GetFileName(file.Path)}");
                }
                File.Move(temporary, file.Path, overwrite: true);
                return;
            }
            catch (Exception e) when (!token.IsCancellationRequested && attempt < 2 &&
                e is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                if (attempt == 0 && mirroredUrl != file.Url) File.Delete(temporary);
                await Task.Delay(TimeSpan.FromMilliseconds(350 * (1 << attempt)), token);
            }
        }
    }

    private async Task TransferAsync(string url, string temporary, DownloadFile file, CancellationToken token)
    {
        var existing = new FileInfo(temporary);
        var offset = existing.Exists ? existing.Length : 0;
        if (offset > 0 && file.Size == offset && await IsValidAsync(temporary, file, token)) return;
        if (offset > 0 && file.Size <= offset) offset = 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            File.Delete(temporary);
        response.EnsureSuccessStatusCode();
        var append = response.StatusCode == HttpStatusCode.PartialContent;
        if (append && (offset <= 0 || response.Content.Headers.ContentRange?.From != offset))
        {
            File.Delete(temporary);
            throw new InvalidDataException("Unexpected download range.");
        }

        await using var input = await response.Content.ReadAsStreamAsync(token);
        await using var output = new FileStream(temporary, append ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
        var buffer = new byte[65536];
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (true)
        {
            idle.CancelAfter(TimeSpan.FromSeconds(25));
            var read = await input.ReadAsync(buffer, idle.Token);
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            if (read == 0) break;
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
        token.ThrowIfCancellationRequested();
    }

    public static async Task<bool> IsValidAsync(string path, DownloadFile file, CancellationToken token)
    {
        RejectLink(path);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length == 0 && file.Sha1 is null && file.Sha512 is null
            || file.Size > 0 && info.Length != file.Size) return false;
        if (file.Sha512 is null && file.Sha1 is null) return true;
        await using var stream = File.OpenRead(path);
        var hash = file.Sha512 is not null
            ? await SHA512.HashDataAsync(stream, token)
            : await SHA1.HashDataAsync(stream, token);
        return string.Equals(Convert.ToHexString(hash), file.Sha512 ?? file.Sha1, StringComparison.OrdinalIgnoreCase);
    }

    public async Task FetchAllAsync(IEnumerable<DownloadFile> files, LauncherSettings settings, string stage,
        IProgress<OperationProgress>? progress, CancellationToken token)
    {
        var list = files.DistinctBy(x => x.Path).ToArray();
        var count = 0;
        progress?.Report(new(stage, 0, list.Length));
        await Parallel.ForEachAsync(list, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(settings.ParallelDownloads, 1, 32)
        }, async (file, ct) =>
        {
            await FetchAsync(file, settings.UseMirror, ct);
            progress?.Report(new(stage, Interlocked.Increment(ref count), list.Length));
        });
    }

    public static Uri RequireHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)
            throw new InvalidDataException("An HTTPS download URL is required.");
        return uri;
    }

    private static void RejectLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("A linked download destination is not supported.");
        }
        catch (IOException e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
    }

    private static string MirrorUrl(string url)
    {
        var uri = RequireHttps(url);
        var prefix = uri.Host switch
        {
            "resources.download.minecraft.net" => "/assets",
            "libraries.minecraft.net" or "maven.minecraftforge.net" or "maven.fabricmc.net" => "/maven",
            "piston-meta.mojang.com" or "piston-data.mojang.com" or "launchermeta.mojang.com" => "",
            _ => null
        };
        return prefix is null ? url : "https://bmclapi2.bangbang93.com" + prefix + uri.PathAndQuery;
    }
}
