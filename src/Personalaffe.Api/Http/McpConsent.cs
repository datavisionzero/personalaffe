using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Personalaffe.Domain;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.Api.Http;

/// <summary>The browser leg of authorization code flow. The workspace handles owner login, MFA and unlock.</summary>
public static class McpConsent
{
    private sealed record AuthorizationRequest(
        string ClientId, string ClientName, string RedirectUri, string Challenge, string? State, string Resource);

    public sealed record Decision(string Request, bool? Allow, PermissionsShape? Permissions);

    public static void MapMcpConsent(this IEndpointRouteBuilder endpoints, McpOAuthSettings settings)
    {
        // Keep a pending request intact across sign-in without putting any authorization
        // state in the browser session. Only an unlocked owner can turn it into a code.
        var protector = endpoints.ServiceProvider.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Personalaffe.MCP.authorization-request.v1", settings.Resource)
            .ToTimeLimitedDataProtector();
        var group = endpoints.MapGroup("/oauth").ExcludeFromDescription();

        group.MapGet("/authorize", async (HttpContext http, OAuthClients clients) =>
        {
            var query = http.Request.Query;
            if (query.Any(pair => pair.Value.Count != 1))
            {
                return Invalid("Repeated authorization parameter.");
            }

            var clientId = query["client_id"].ToString();
            var redirect = query["redirect_uri"].ToString();
            if (clientId.Length == 0 || redirect.Length == 0)
            {
                return Invalid("A registered client and redirect URI are required.");
            }

            var client = await clients.ResolveAsync(clientId, http.RequestAborted);
            if (client is null || !client.AllowsRedirect(redirect))
            {
                return Invalid("The client or redirect URI is not registered.");
            }

            string? state = query.ContainsKey("state") ? query["state"].ToString() : null;
            IResult Error(string error) => Results.Redirect(Callback(redirect, settings.Origin, state, "error", error));

            if (query["response_type"] != "code")
            {
                return Error("unsupported_response_type");
            }

            if (query.TryGetValue("response_mode", out var mode) && mode != "query")
            {
                return Error("invalid_request");
            }

            // The MCP endpoint, unless the request names the REST API by resource or scope.
            if (!settings.TryResolve(
                    query.TryGetValue("resource", out var named) ? named.ToString() : null,
                    query.TryGetValue("scope", out var scope) ? scope.ToString() : null,
                    fallback: settings.Resource, out var resource, out var refusal))
            {
                return Error(refusal!);
            }

            var challenge = query["code_challenge"].ToString();
            if (query["code_challenge_method"] != "S256" || challenge.Length != 43
                || !challenge.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                return Error("invalid_request");
            }

            var request = new AuthorizationRequest(clientId, client.Name, redirect, challenge, state, resource!);
            var ticket = protector.Protect(JsonSerializer.Serialize(request), TimeSpan.FromMinutes(10));
            return Results.LocalRedirect("/connect/mcp#request=" + ticket);
        }).AllowAnonymous();

        group.MapGet("/consent", (string request) =>
        {
            var pending = Read(protector, request);
            return pending is null ? Invalid(Expired)
                : Results.Ok(new
                {
                    pending.ClientName, pending.ClientId, pending.RedirectUri, pending.Resource,
                    Kind = McpGrantStore.IsApi(pending.Resource) ? "app" : "mcp",
                });
        }).RequireAuthorization(Authentication.OwnerPolicy);

        group.MapPost("/consent", async (Decision decision, McpGrantStore grants, CancellationToken ct) =>
        {
            var pending = Read(protector, decision.Request);
            if (pending is null)
            {
                return Invalid(Expired);
            }

            if (decision.Allow is null || (decision.Allow.Value && decision.Permissions is null))
            {
                return Invalid("Choose whether to allow access and which application permissions to grant.");
            }

            var redirect = decision.Allow.Value
                ? Callback(pending.RedirectUri, settings.Origin, pending.State, "code",
                    await grants.IssueCodeAsync(pending.ClientId, pending.RedirectUri, pending.Resource,
                        pending.Challenge, pending.ClientName, decision.Permissions!.Granted(), ct))
                : Callback(pending.RedirectUri, settings.Origin, pending.State, "error", "access_denied");
            return Results.Ok(new { RedirectTo = redirect });
        }).RequireAuthorization(Authentication.OwnerPolicy);
    }

    private const string Expired = "This connection request expired. Start again from the app or client that asked for access.";

    private static AuthorizationRequest? Read(ITimeLimitedDataProtector protector, string? ticket)
    {
        if (string.IsNullOrEmpty(ticket) || ticket.Length > 24_000)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<AuthorizationRequest>(protector.Unprotect(ticket));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    // The redirect may be a native app's private-use scheme. The consent screen goes
    // there with location.replace, which no CSP directive governs (form-action covers
    // form submissions only), and /oauth/authorize answers errors with a plain 302.
    private static string Callback(string redirect, string issuer, string? state, string key, string value)
    {
        var parameters = new Dictionary<string, string?> { [key] = value, ["iss"] = issuer, ["state"] = state };
        return QueryHelpers.AddQueryString(redirect, parameters);
    }

    private static IResult Invalid(string message) => Results.BadRequest(new { error = "invalid_request", error_description = message });
}
