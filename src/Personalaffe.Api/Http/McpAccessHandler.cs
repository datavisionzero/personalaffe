using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.Api.Http;

/// <summary>Accept only access tokens issued for this instance's MCP resource.</summary>
public sealed class McpAccessHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    McpOAuthSettings settings,
    McpGrantStore grants) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.Authorization.Count == 0)
        {
            return AuthenticateResult.NoResult();
        }

        if (Request.Headers.Authorization.Count != 1
            || !AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var header)
            || !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(header.Parameter))
        {
            return AuthenticateResult.Fail("Invalid MCP credential.");
        }

        var caller = await grants.AuthenticateAsync(header.Parameter, settings.Resource, Context.RequestAborted);
        if (caller is null)
        {
            return AuthenticateResult.Fail("Invalid MCP credential.");
        }

        Context.Features.Set(caller);
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, caller.Id.ToString()),
            new Claim("scope", McpOAuth.Scope),
        ], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = McpOAuth.Challenge(settings,
            Request.Headers.ContainsKey("Authorization") ? "invalid_token" : null);
        return Task.CompletedTask;
    }
}
