using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MinecraftLaunch.Base.Models.Authentication.Microsoft;
using MinecraftLaunch.Components.Authenticator;

namespace iFIC.Launcher.Core;

public sealed record DevicePrompt(string Code, string Url);
public interface IAccountService
{
    AccountProfile Offline(string name);
    Task<AccountProfile> SignInAsync(string? clientId, IProgress<DevicePrompt> prompt, CancellationToken token);
    Task<LaunchIdentity> IdentityAsync(AccountProfile profile, string? clientId, CancellationToken token);
    Task RemoveAsync(AccountProfile profile, string? clientId, CancellationToken token);
}

public sealed class AccountService(HttpClient http, CredentialStore credentials) : IAccountService
{
    private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> sessions = new();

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
            var account = await auth.AuthenticateAsync(oauth, token);
            var profile = new AccountProfile(account.Uuid, AccountKind.Microsoft, account.Name, account.Uuid);
            var key = Key(profile, client);
            await credentials.SaveAsync(key, account.RefreshToken, token);
            sessions[key] = (account.AccessToken, DateTimeOffset.UtcNow.AddMinutes(20));
            return profile;
        }
        catch (OperationCanceledException) { throw; }
        catch (TimeoutException) { throw new InvalidOperationException("Microsoft sign-in expired. Request a new code."); }
        catch (Exception) { throw new InvalidOperationException("Microsoft sign-in failed. Check the Client ID and Java Edition entitlement."); }
    }

    public async Task<LaunchIdentity> IdentityAsync(AccountProfile profile, string? clientId, CancellationToken token)
    {
        if (profile.Kind == AccountKind.Offline) return new(profile, "0");
        var client = ValidateClient(clientId);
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
                ["scope"] = "XboxLive.signin offline_access openid profile email"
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
        if (profile.Kind != AccountKind.Microsoft || !Guid.TryParse(clientId, out var id)) return;
        var key = Key(profile, id.ToString("D"));
        sessions.TryRemove(key, out _);
        await credentials.DeleteAsync(key, token);
    }

    private static string Key(AccountProfile profile, string clientId) => $"{profile.Id:N}-{clientId}";
    private static string ValidateClient(string? clientId) => Guid.TryParse(clientId, out var guid)
        ? guid.ToString("D") : throw new ArgumentException("Set the Microsoft Client ID in Settings.");
}
