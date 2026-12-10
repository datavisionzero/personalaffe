using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.Api.Http;

public sealed record OAuthClient(string Id, string Name, string[] RedirectUris, string AuthMethod, string? SecretHash)
{
    // Only the port may vary on a native callback. Compare the rest of the
    // literal URI so URI normalization cannot turn distinct callbacks into one.
    private static readonly Regex Loopback = new(
        @"\Ahttp://(?<host>localhost|127\.0\.0\.1|\[::1\])(?::[0-9]{1,5})?(?<target>(?:[/?].*)?)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // A native app's own scheme (RFC 8252 §7.1): reverse DNS with at least one dot, so
    // no IANA scheme such as http, javascript or data can pass, lower case, and a single
    // slash because there is no naming authority. Path characters only, nothing after.
    private static readonly Regex PrivateUse = new(
        @"\A[a-z][a-z0-9+\-]*(?:\.[a-z0-9][a-z0-9+\-]*)+:/(?:[A-Za-z0-9\-._~!$&'()+,;=:@%][A-Za-z0-9\-._~!$&'()+,;=:@%/]*)?\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    /// <summary>Whether a redirect URI may be registered.</summary>
    /// <param name="publicClient">
    /// A client without a secret (<c>none</c>), which alone may use a private-use scheme.
    /// </param>
    public static bool IsRedirectUri(string? value, bool publicClient = false) =>
        value is { Length: > 0 and <= 2048 }
        && !value.Any(c => c <= ' ' || c >= 127 || c is '#' or '\\' or '*')
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.IsWellFormedOriginalString() && uri.UserInfo.Length == 0
        && (uri.Host.Length > 0 && (uri.Scheme == "https" || Loopback.IsMatch(value))
            || publicClient && PrivateUse.IsMatch(value));

    public bool AllowsRedirect(string value)
    {
        // A private-use callback is compared literally, like every registered URI.
        if (!IsRedirectUri(value, publicClient: AuthMethod == "none")) return false;
        if (RedirectUris.Contains(value, StringComparer.Ordinal)) return true;
        var requested = Loopback.Match(value);
        return requested.Success && RedirectUris.Any(registered =>
        {
            var allowed = Loopback.Match(registered);
            return allowed.Success && allowed.Groups["host"].Value == requested.Groups["host"].Value
                && allowed.Groups["target"].Value == requested.Groups["target"].Value;
        });
    }

    internal bool AcceptsSecret(string secret) => SecretHash is not null
        && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(SecretHash), HashSecret(secret));

    internal static byte[] HashSecret(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));
}

public sealed class OAuthClients(McpGrantStore store, IHttpClientFactory clients, IMemoryCache cache)
{
    // Only these vendor-owned URLs may initiate outbound traffic. Other clients
    // can register with this instance without a network fetch.
    private static readonly string[] Published =
    [
        "https://claude.ai/oauth/mcp-oauth-client-metadata",
        "https://claude.ai/oauth/claude-code-client-metadata",
        "https://chatgpt.com/oauth/client.json",
        "https://chatgpt.com/oauth/codex/client.json",
    ];

    public async Task<OAuthClient?> ResolveAsync(string clientId, CancellationToken ct)
    {
        if (Published.Contains(clientId, StringComparer.Ordinal))
        {
            if (cache.TryGetValue(clientId, out OAuthClient? cached)) return cached;
            using var http = clients.CreateClient(nameof(OAuthClients));
            try
            {
                // ResponseContentRead enforces MaxResponseContentBufferSize.
                using var response = await http.GetAsync(clientId, ct);
                if (response.StatusCode != HttpStatusCode.OK) return null;
                using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                var metadata = doc.RootElement;
                if (metadata.ValueKind != JsonValueKind.Object
                    || metadata.GetProperty("client_id").GetString() != clientId
                    || !SupportsPublicClient(metadata)
                    || !Supports(metadata, "grant_types", "authorization_code")
                    || !Supports(metadata, "response_types", "code")) return null;
                var name = metadata.GetProperty("client_name").GetString();
                var redirects = metadata.GetProperty("redirect_uris").EnumerateArray().Select(v => v.GetString()!).ToArray();
                if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || redirects.Length is < 1 or > 16
                    || !redirects.All(redirect => OAuthClient.IsRedirectUri(redirect))) return null;
                var client = new OAuthClient(clientId, name, redirects, "none", null);
                return cache.Set(clientId, client, TimeSpan.FromMinutes(5));
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException
                or KeyNotFoundException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                return null;
            }
        }

        if (clientId.Length is 0 or > 128 || clientId.Contains('/')) return null;
        var row = await store.FindClientAsync(clientId, ct);
        return row is null ? null : new OAuthClient(row.ClientId, row.ClientName, row.RedirectUris, row.AuthMethod, row.SecretHash);
    }

    private static bool SupportsPublicClient(JsonElement metadata)
    {
        // The list declares capabilities. The legacy singular field can name a different preference.
        if (metadata.TryGetProperty("token_endpoint_auth_methods_supported", out var methods))
            return methods.ValueKind == JsonValueKind.Array
                && methods.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String)
                && methods.EnumerateArray().Any(value => value.ValueEquals("none"));

        return metadata.TryGetProperty("token_endpoint_auth_method", out var method)
            && method.ValueKind == JsonValueKind.String && method.ValueEquals("none");
    }

    private static bool Supports(JsonElement metadata, string property, string required) =>
        !metadata.TryGetProperty(property, out var values) ||
        values.ValueKind == JsonValueKind.Array && values.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == required);
}

public static class OAuthClientServices
{
    internal const string RegistrationRate = "oauth-registration";

    public static IServiceCollection AddOAuthClients(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddScoped<OAuthClients>();
        services.AddHttpClient(nameof(OAuthClients), http =>
        {
            http.Timeout = TimeSpan.FromSeconds(5);
            http.MaxResponseContentBufferSize = 16384;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
        });
        services.AddRateLimiter(options =>
        {
            options.AddPolicy(RegistrationRate, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "local",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        });
        return services;
    }
}
