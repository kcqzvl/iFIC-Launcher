using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace iFIC.Launcher.Core;

internal static class MicrosoftBrowserSignIn
{
    private const string AuthorizeUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize";

    internal static async Task<Dictionary<string, string>> AuthorizeAsync(string clientId, string scope,
        Action<Uri> openBrowser, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        token.ThrowIfCancellationRequested();
        listener.Start();
        var redirectUri = $"http://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var query = HttpUtility.ParseQueryString("");
        query["client_id"] = clientId;
        query["response_type"] = "code";
        query["response_mode"] = "query";
        query["redirect_uri"] = redirectUri;
        query["scope"] = scope;
        query["state"] = state;
        query["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        query["code_challenge_method"] = "S256";
        query["prompt"] = "select_account";
        openBrowser(new Uri($"{AuthorizeUrl}?{query}"));

        try
        {
            while (true)
            {
                using var browser = await listener.AcceptTcpClientAsync(deadline.Token).ConfigureAwait(false);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                request.CancelAfter(TimeSpan.FromSeconds(2));
                using var stream = browser.GetStream();
                string? target;
                try { target = await ReadRequestTargetAsync(stream, request.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { continue; }
                catch (IOException) { continue; }

                var callback = target is not null && target.StartsWith("/?", StringComparison.Ordinal)
                    ? HttpUtility.ParseQueryString(target[1..]) : null;
                var valid = string.Equals(callback?["state"], state, StringComparison.Ordinal);
                var code = valid ? callback!["code"] : null;
                var error = valid ? callback!["error"] : null;
                var returned = !string.IsNullOrEmpty(code) || !string.IsNullOrEmpty(error);
                try { await ReplyAsync(stream, returned, request.Token).ConfigureAwait(false); }
                catch (IOException) { }
                catch (OperationCanceledException) when (!deadline.IsCancellationRequested) { }
                deadline.Token.ThrowIfCancellationRequested();

                if (!returned) continue;
                if (!string.IsNullOrEmpty(error))
                    throw new InvalidOperationException("Microsoft authorization was cancelled or denied.");
                return new()
                {
                    ["client_id"] = clientId, ["grant_type"] = "authorization_code", ["code"] = code!,
                    ["redirect_uri"] = redirectUri, ["code_verifier"] = verifier, ["scope"] = scope
                };
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken token)
    {
        // Read one bounded HTTP request. The only accepted request is GET /?… from the loopback browser.
        var buffer = new byte[16 * 1024];
        var received = 0;
        while (received < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(received), token).ConfigureAwait(false);
            if (count == 0) return null;
            var start = Math.Max(0, received - 3);
            received += count;
            if (buffer.AsSpan(start, received - start).IndexOf("\r\n\r\n"u8) < 0) continue;
            var end = buffer.AsSpan(0, received).IndexOf("\r\n"u8);
            var line = Encoding.ASCII.GetString(buffer, 0, end).Split(' ');
            return line is ["GET", var target, "HTTP/1.0" or "HTTP/1.1"] ? target : null;
        }
        return null;
    }

    private static Task ReplyAsync(NetworkStream stream, bool returned, CancellationToken token)
    {
        var status = returned ? "200 OK" : "400 Bad Request";
        var message = returned
            ? "已返回 iFIC Launcher，请回到启动器查看结果。\nReturn to iFIC Launcher to see the result."
            : "Invalid iFIC Launcher sign-in callback.";
        var response = $"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\n"
            + $"Content-Length: {Encoding.UTF8.GetByteCount(message)}\r\nCache-Control: no-store\r\n"
            + $"Referrer-Policy: no-referrer\r\nConnection: close\r\n\r\n{message}";
        return stream.WriteAsync(Encoding.UTF8.GetBytes(response).AsMemory(), token).AsTask();
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
