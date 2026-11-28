using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Flurl.Http;
using MinecraftLaunch;
using MinecraftLaunch.Base.Models.Authentication.Microsoft;
using MinecraftLaunch.Components.Authenticator;

namespace iFIC.Launcher.Core;

public sealed record DevicePrompt(string Code, string Url);
public interface IAccountService
{
    AccountProfile Offline(string name);
    Task<AccountProfile> SignInAsync(string? clientId, IProgress<DevicePrompt> prompt, CancellationToken token);
    Task<AccountProfile> SignInWithBrowserAsync(string? clientId, Action<Uri> openBrowser, CancellationToken token);
    Task<LaunchIdentity> IdentityAsync(AccountProfile profile, string? clientId, CancellationToken token);
    Task RemoveAsync(AccountProfile profile, string? clientId, CancellationToken token);
}

public sealed class AccountService(HttpClient http, CredentialStore credentials) : IAccountService
{
    private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private const string Scope = "XboxLive.signin offline_access openid profile email";
    private static readonly string? BuiltInClientId = NormalizeClientId(typeof(AccountService).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(item => item.Key == "MicrosoftClientId")?.Value);
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> sessions = new();

    static AccountService() => InitializeHelper.Initialize(settings => settings.UserAgent = "iFIC-Launcher/0.1.0beta");

    public AccountProfile Offline(string name)
    {
        name = name.Trim();
        if (!Regex.IsMatch(name, "^[A-Za-z0-9_]{3,16}$"))
            throw new ArgumentException("Use 3 to 16 ASCII letters, numbers or underscores.");
        var hash = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
        hash[6] = (byte)((hash[6] & 0x0f) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        var id = new Guid(hash, bigEndian: true);
        return new(id, AccountKind.Offline, name, id);
    }

    public async Task<AccountProfile> SignInAsync(string? clientId, IProgress<DevicePrompt> prompt, CancellationToken token)
    {
        var client = ValidateClient(clientId);
        try
        {
            var auth = new MicrosoftAuthenticator(client);
            var oauth = await auth.DeviceFlowAuthAsync(code =>
            {
                var url = Downloads.RequireHttps(code.VerificationUrl);
                if (url.Host is not ("microsoft.com" or "www.microsoft.com" or "login.microsoftonline.com"))
                    throw new InvalidDataException("Unexpected Microsoft verification URL.");
                prompt.Report(new(code.UserCode, url.AbsoluteUri));
            }, token);
            return await SaveMicrosoftAccountAsync(auth, oauth, client, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw new InvalidOperationException("Microsoft sign-in expired. Request a new code."); }
        catch (FlurlHttpException error) { throw SignInError(error); }
        catch (Exception) { throw new InvalidOperationException("Microsoft sign-in failed. Check the Client ID and Java Edition entitlement."); }
    }

    public async Task<AccountProfile> SignInWithBrowserAsync(string? clientId, Action<Uri> openBrowser, CancellationToken token)
    {
        var client = ValidateClient(clientId);
        Dictionary<string, string> form;
        try { form = await MicrosoftBrowserSignIn.AuthorizeAsync(client, Scope, openBrowser, token); }
        catch (TimeoutException) { throw new InvalidOperationException("Microsoft sign-in timed out. Please try again."); }
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await http.PostAsync(TokenUrl, content, token);
            response.EnsureSuccessStatusCode();
            var oauth = await response.Content.ReadFromJsonAsync<OAuth2TokenResponse>(cancellationToken: token)
                ?? throw new InvalidDataException();
            return await SaveMicrosoftAccountAsync(new MicrosoftAuthenticator(client), oauth, client, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (FlurlHttpException error) { throw SignInError(error); }
        catch (Exception)
        {
            throw new InvalidOperationException(
                "Microsoft sign-in failed. Check the Client ID, desktop redirect URI and Java Edition entitlement.");
        }
    }

    private async Task<AccountProfile> SaveMicrosoftAccountAsync(MicrosoftAuthenticator auth, OAuth2TokenResponse oauth,
        string client, CancellationToken token)
    {
        var account = await auth.AuthenticateAsync(oauth, token);
        token.ThrowIfCancellationRequested();
        var profile = new AccountProfile(account.Uuid, AccountKind.Microsoft, account.Name, account.Uuid, client);
        var key = Key(profile, client);
        await credentials.SaveAsync(key, account.RefreshToken, token);
        sessions[key] = (account.AccessToken, DateTimeOffset.UtcNow.AddMinutes(20));
        return profile;
    }

    public async Task<LaunchIdentity> IdentityAsync(AccountProfile profile, string? clientId, CancellationToken token)
    {
        if (profile.Kind == AccountKind.Offline) return new(profile, "0");
        var client = ClientIdForAccount(profile, clientId)
            ?? throw new InvalidOperationException("Microsoft sign-in is unavailable in this build.");
        var key = Key(profile, client);
        if (sessions.TryGetValue(key, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
            return new(profile, cached.Token);
        var refresh = await credentials.ReadAsync(key, token);
        if (string.IsNullOrEmpty(refresh)) throw new InvalidOperationException("Microsoft credentials expired. Sign in again.");
        try
        {
            using var response = await http.PostAsync(TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = client, ["grant_type"] = "refresh_token", ["refresh_token"] = refresh,
                ["scope"] = Scope
            }), token);
            response.EnsureSuccessStatusCode();
            var oauth = await response.Content.ReadFromJsonAsync<OAuth2TokenResponse>(cancellationToken: token)
                ?? throw new InvalidDataException();
            var account = await new MicrosoftAuthenticator(client).AuthenticateAsync(oauth, token);
            if (account.Uuid != profile.PlayerId) throw new InvalidDataException();
            await credentials.SaveAsync(key, account.RefreshToken ?? refresh, token);
            sessions[key] = (account.AccessToken, DateTimeOffset.UtcNow.AddMinutes(20));
            return new(profile with { Name = account.Name }, account.AccessToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { throw new InvalidOperationException("Microsoft session could not be renewed. Sign in again."); }
    }

    public async Task RemoveAsync(AccountProfile profile, string? clientId, CancellationToken token)
    {
        if (ClientIdForAccount(profile, clientId) is not { } client) return;
        var key = Key(profile, client);
        sessions.TryRemove(key, out _);
        await credentials.DeleteAsync(key, token);
    }

    private static string Key(AccountProfile profile, string clientId) => $"{profile.Id:N}-{clientId}";

    private static InvalidOperationException SignInError(FlurlHttpException error)
    {
        var endpoint = error.Call.Request.Url;
        var status = error.StatusCode;
        var message = (endpoint.Host, endpoint.Path, status) switch
        {
            ("api.minecraftservices.com", "/authentication/login_with_xbox", 403) =>
                "Minecraft services rejected this application's sign-in request (HTTP 403). Check the app's Minecraft API approval.",
            ("api.minecraftservices.com", "/minecraft/profile", 404) =>
                "This Microsoft account has no Minecraft: Java Edition profile.",
            ("xsts.auth.xboxlive.com", _, 401 or 403) =>
                "Xbox Live could not authorize this account. Check the Xbox account and family settings.",
            _ when status is { } code => $"Microsoft sign-in failed at {endpoint.Host} (HTTP {code}).",
            _ => $"Could not connect to {endpoint.Host} for Microsoft sign-in."
        };
        return new InvalidOperationException(message);
    }
    public static string? ClientIdForSignIn(LauncherSettings settings) =>
        settings.MicrosoftSignIn == MicrosoftSignInMethod.ClientId
            ? NormalizeClientId(settings.MicrosoftClientId)
            : BuiltInClientId;

    public static string? ClientIdForAccount(AccountProfile profile, string? legacyClientId) =>
        profile.Kind == AccountKind.Microsoft
            ? NormalizeClientId(profile.MicrosoftClientId) ?? NormalizeClientId(legacyClientId) ?? BuiltInClientId
            : null;

    public static string? NormalizeClientId(string? clientId) =>
        Guid.TryParse(clientId, out var guid) && guid != Guid.Empty ? guid.ToString("D") : null;

    private static string ValidateClient(string? clientId) =>
        (string.IsNullOrWhiteSpace(clientId) ? BuiltInClientId : NormalizeClientId(clientId))
        ?? throw new ArgumentException("A valid Microsoft Client ID is required.");
}
