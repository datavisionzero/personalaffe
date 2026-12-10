using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.Api.Http;

public static class OAuthServerEndpoints
{
    private static readonly string[] Grants = ["authorization_code", "refresh_token"];
    private static readonly string[] ClientAuth = ["none", "client_secret_basic", "client_secret_post"];

    // One scope per resource: the MCP endpoint and the REST API. A token carries exactly one.
    private static readonly string[] Scopes = [McpOAuth.Scope, McpOAuth.ApiScope];
    private const int BodyLimit = 32 * 1024;
    private static readonly JsonSerializerOptions RegistrationJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        AllowDuplicateProperties = false,
    };

    public static void MapMcpAuthorizationServer(this IEndpointRouteBuilder endpoints, McpOAuthSettings settings)
    {
        endpoints.MapGet("/.well-known/oauth-authorization-server", (HttpContext http) =>
        {
            http.Response.Headers.AccessControlAllowOrigin = "*";
            return Results.Json(new
            {
                issuer = settings.Origin,
                authorization_endpoint = settings.Origin + "/oauth/authorize",
                token_endpoint = settings.Origin + "/oauth/token",
                registration_endpoint = settings.Origin + "/oauth/register",
                revocation_endpoint = settings.Origin + "/oauth/revoke",
                response_types_supported = new[] { "code" },
                grant_types_supported = Grants,
                scopes_supported = Scopes,
                token_endpoint_auth_methods_supported = ClientAuth,
                revocation_endpoint_auth_methods_supported = ClientAuth,
                code_challenge_methods_supported = new[] { "S256" },
                authorization_response_iss_parameter_supported = true,
                client_id_metadata_document_supported = true,
            });
        }).AllowAnonymous().ExcludeFromDescription();

        var oauth = endpoints.MapGroup("/oauth").AllowAnonymous().ExcludeFromDescription();
        oauth.MapPost("/register", RegisterAsync).RequireRateLimiting(OAuthClientServices.RegistrationRate);
        oauth.MapPost("/token", (HttpContext http, OAuthClients clients, McpGrantStore store, CancellationToken ct) =>
            TokenOrRevokeAsync(http, clients, store, settings, revoke: false, ct));
        oauth.MapPost("/revoke", (HttpContext http, OAuthClients clients, McpGrantStore store, CancellationToken ct) =>
            TokenOrRevokeAsync(http, clients, store, settings, revoke: true, ct));
    }

    private sealed record Registration(string? ClientName, string[]? RedirectUris,
        string? TokenEndpointAuthMethod, string[]? GrantTypes, string[]? ResponseTypes, string? Scope);

    private static async Task<IResult> RegisterAsync(HttpContext http, McpGrantStore store, CancellationToken ct)
    {
        NoStore(http);
        if (!http.Request.HasJsonContentType()) return Error("invalid_client_metadata");
        var bytes = await BodyAsync(http.Request, ct);
        if (bytes is null) return Error("invalid_client_metadata", 413);

        Registration? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<Registration>(bytes.Value.Span, RegistrationJson);
        }
        catch (JsonException)
        {
            return Error("invalid_client_metadata");
        }

        if (metadata is null) return Error("invalid_client_metadata");
        var method = metadata.TokenEndpointAuthMethod ?? "client_secret_basic";
        var redirects = metadata.RedirectUris;
        // A private-use scheme (RFC 8252 §7.1) identifies a native app, which cannot keep a secret.
        if (redirects is not { Length: > 0 and <= 16 }
            || !redirects.All(redirect => OAuthClient.IsRedirectUri(redirect, publicClient: method == "none")))
            return Error("invalid_redirect_uri");

        var requested = metadata.Scope?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!ClientAuth.Contains(method)
            || metadata.ClientName is { } n && (n.Length > 200 || n.Any(char.IsControl))
            || metadata.ResponseTypes is { } responses && (responses.Length != 1 || responses[0] != "code")
            || metadata.GrantTypes is { } grants && !grants.Contains("authorization_code")
            || requested is not null && (requested.Length == 0 || requested.Except(Scopes, StringComparer.Ordinal).Any()))
            return Error("invalid_client_metadata");

        var name = string.IsNullOrWhiteSpace(metadata.ClientName) ? "MCP client" : metadata.ClientName.Trim();
        var secret = method == "none" ? null : WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var hash = secret is null ? null : Convert.ToHexString(OAuthClient.HashSecret(secret));
        var client = await store.RegisterClientAsync(name, redirects, method, hash, ct);
        if (client is null)
        {
            http.Response.Headers.RetryAfter = "3600";
            return Error("temporarily_unavailable", 429);
        }

        var result = new Dictionary<string, object>
        {
            ["client_id"] = client.ClientId,
            ["client_name"] = name,
            ["redirect_uris"] = redirects,
            ["grant_types"] = Grants,
            ["response_types"] = new[] { "code" },
            ["scope"] = string.Join(' ', requested?.Distinct(StringComparer.Ordinal) ?? Scopes),
            ["token_endpoint_auth_method"] = method,
        };
        if (secret is not null)
        {
            result["client_secret"] = secret;
            result["client_secret_expires_at"] = 0;
        }
        return Results.Json(result, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> TokenOrRevokeAsync(HttpContext http, OAuthClients clients, McpGrantStore store,
        McpOAuthSettings settings, bool revoke, CancellationToken ct)
    {
        NoStore(http);
        if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var type)
            || !string.Equals(type.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
            return Error("invalid_request");

        var bytes = await BodyAsync(http.Request, ct);
        if (bytes is null) return Error("invalid_request", 413);
        using var reader = new FormReader(Encoding.UTF8.GetString(bytes.Value.Span)) { ValueCountLimit = 32 };
        Dictionary<string, StringValues> fields;
        try
        {
            fields = await reader.ReadFormAsync(ct);
        }
        catch (InvalidDataException)
        {
            return Error("invalid_request");
        }
        if (fields.Values.Any(values => values.Count != 1)) return Error("invalid_request");
        var form = new FormCollection(fields);
        var client = await AuthenticateAsync(http.Request, form, clients, ct);
        if (client is null)
        {
            if (http.Request.Headers.ContainsKey("Authorization"))
                http.Response.Headers.WWWAuthenticate = "Basic realm=\"personalaffe\"";
            return Error("invalid_client", 401);
        }

        if (revoke)
        {
            var token = form["token"].ToString();
            if (token.Length == 0) return Error("invalid_request");
            await store.RevokeAsync(token, client.Id, ct);
            return Results.Ok();
        }

        // A grant is for one resource, stored with it. Clients may omit resource on
        // token requests: the grant's own is then used, never the other one. One that
        // is named must match the grant exactly, so an MCP grant cannot be turned
        // into an API token or the other way round.
        if (!settings.TryResolve(
                form.TryGetValue("resource", out var target) ? target.ToString() : null,
                form.TryGetValue("scope", out var scope) ? scope.ToString() : null,
                fallback: null, out var resource, out var refusal))
            return Error(refusal!);

        McpTokens? tokens;
        switch (form["grant_type"].ToString())
        {
            case "authorization_code":
                var code = form["code"].ToString();
                var redirect = form["redirect_uri"].ToString();
                var verifier = form["code_verifier"].ToString();
                if (code.Length == 0 || redirect.Length == 0 || verifier.Length == 0) return Error("invalid_request");
                if (!client.AllowsRedirect(redirect)) return Error("invalid_grant");
                tokens = await store.ExchangeCodeAsync(code, client.Id, redirect, resource, verifier, ct);
                break;
            case "refresh_token":
                var refresh = form["refresh_token"].ToString();
                if (refresh.Length == 0) return Error("invalid_request");
                tokens = await store.RefreshAsync(refresh, client.Id, resource, ct);
                break;
            case "":
                return Error("invalid_request");
            default:
                return Error("unsupported_grant_type");
        }

        return tokens is null ? Error("invalid_grant") : Results.Json(new
        {
            access_token = tokens.AccessToken,
            refresh_token = tokens.RefreshToken,
            token_type = "Bearer",
            expires_in = tokens.ExpiresIn,
            scope = McpOAuthSettings.ScopeOf(tokens.Resource),
        });
    }

    private static async Task<OAuthClient?> AuthenticateAsync(HttpRequest request, IFormCollection form, OAuthClients clients, CancellationToken ct)
    {
        // A signed assertion requests a different authentication method from a public-client exchange.
        if (form.ContainsKey("client_assertion") || form.ContainsKey("client_assertion_type")) return null;
        var clientId = form["client_id"].ToString();
        string? secret = form.TryGetValue("client_secret", out var supplied) ? supplied.ToString() : null;
        var method = secret is null ? "none" : "client_secret_post";
        if (request.Headers.TryGetValue("Authorization", out var authorization))
        {
            if (authorization.Count != 1 || secret is not null
                || !AuthenticationHeaderValue.TryParse(authorization[0], out var header)
                || !header.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase)
                || header.Parameter is not { Length: > 0 and <= 4096 } encoded) return null;
            byte[] decoded;
            try { decoded = Convert.FromBase64String(encoded); }
            catch (FormatException) { return null; }
            var pair = Encoding.UTF8.GetString(decoded).Split(':', 2);
            if (pair.Length != 2) return null;
            var id = WebUtility.UrlDecode(pair[0]);
            if (clientId.Length > 0 && clientId != id) return null;
            clientId = id;
            secret = WebUtility.UrlDecode(pair[1]);
            method = "client_secret_basic";
        }

        var client = await clients.ResolveAsync(clientId, ct);
        return client?.AuthMethod == method && (secret is null || client.AcceptsSecret(secret)) ? client : null;
    }

    private static async Task<ReadOnlyMemory<byte>?> BodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > BodyLimit) return null;
        var buffer = new byte[BodyLimit + 1];
        var length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        if (length > BodyLimit) return null;
        return buffer.AsMemory(0, length);
    }

    private static IResult Error(string code, int status = StatusCodes.Status400BadRequest) =>
        Results.Json(new { error = code }, statusCode: status);

    private static void NoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
    }
}
