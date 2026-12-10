using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.Api.Http;

public sealed record McpOAuthSettings(string Origin, string Issuer, string? Subject, Guid? AgentId)
{
    public const string IssuerVariable = "PERSONALAFFE_MCP_ISSUER";
    public const string SubjectVariable = "PERSONALAFFE_MCP_SUBJECT";
    public const string AgentVariable = "PERSONALAFFE_MCP_AGENT_ID";

    public bool Integrated => AgentId is null;
    public string Resource => Origin + "/mcp";
    public string MetadataUrl => Origin + McpOAuth.MetadataPath;

    /// <summary>The REST API as an OAuth resource. Only the built-in issuer issues tokens for it.</summary>
    public string ApiResource => Origin + McpGrantStore.ApiPath;
    public string ApiMetadataUrl => Origin + McpOAuth.ApiMetadataPath;

    /// <summary>
    /// The resource an authorization or token request is for, from its optional
    /// <c>resource</c> and <c>scope</c>. Neither given is <paramref name="fallback"/>.
    /// </summary>
    /// <remarks>
    /// Each resource has exactly one scope, so a scope alone also names it. A resource
    /// this issuer does not serve is <c>invalid_target</c>; a scope that is unknown or
    /// belongs to the other resource is <c>invalid_scope</c>.
    /// </remarks>
    internal bool TryResolve(string? resource, string? scope, string? fallback, out string? resolved, out string? error)
    {
        resolved = null;
        if (resource is not null && resource != Resource && resource != ApiResource)
        {
            error = "invalid_target";
            return false;
        }

        string? implied = scope switch
        {
            null => null,
            McpOAuth.Scope => Resource,
            McpOAuth.ApiScope => ApiResource,
            _ => "",
        };
        if (implied == "" || (resource is not null && implied is not null && implied != resource))
        {
            error = "invalid_scope";
            return false;
        }

        error = null;
        resolved = resource ?? implied ?? fallback;
        return true;
    }

    internal static string ScopeOf(string resource) => McpGrantStore.IsApi(resource) ? McpOAuth.ApiScope : McpOAuth.Scope;

    public static McpOAuthSettings? FromVariables(string? issuer, string? subject, string? agent, string? publicUrl)
    {
        issuer = issuer?.Trim();
        if (string.IsNullOrEmpty(issuer) && string.IsNullOrWhiteSpace(subject) && string.IsNullOrWhiteSpace(agent))
        {
            if (!IsHttpsAddress(publicUrl, out var publicOrigin) || publicOrigin!.AbsolutePath != "/")
            {
                return null;
            }

            var address = publicOrigin.GetLeftPart(UriPartial.Authority);
            return new McpOAuthSettings(address, address, null, null);
        }

        if (!IsHttpsAddress(issuer, out _))
        {
            throw new ArgumentException($"{IssuerVariable} must be the exact HTTPS issuer URL.");
        }

        if (string.IsNullOrWhiteSpace(subject))
        {
            throw new ArgumentException($"{SubjectVariable} must be the permitted user's subject identifier.");
        }

        if (!Guid.TryParse(agent, out var agentId) || agentId == Guid.Empty)
        {
            throw new ArgumentException($"{AgentVariable} must identify the local agent access granted to MCP.");
        }

        if (!IsHttpsAddress(publicUrl, out var origin) || origin!.AbsolutePath != "/")
        {
            throw new ArgumentException($"{PublicUrlSettings.Variable} must name the public HTTPS origin when MCP is enabled.");
        }

        return new McpOAuthSettings(origin.GetLeftPart(UriPartial.Authority), issuer!, subject, agentId);
    }

    private static bool IsHttpsAddress(string? value, out Uri? address) =>
        Uri.TryCreate(value, UriKind.Absolute, out address)
        && address.Scheme == Uri.UriSchemeHttps && address.Host.Length > 0
        && address.UserInfo.Length == 0 && address.Query.Length == 0 && address.Fragment.Length == 0;
}

/// <summary>Authentication and discovery for the protected workspace resource.</summary>
public static class McpOAuth
{
    public const string Scheme = "McpBearer";
    public const string Policy = "mcp-access";
    public const string Scope = "personalaffe.mcp";
    public const string MetadataPath = "/.well-known/oauth-protected-resource/mcp";

    /// <summary>The one scope of the REST API resource, for an app signed in through the built-in issuer.</summary>
    public const string ApiScope = "personalaffe.api";
    public const string ApiMetadataPath = "/.well-known/oauth-protected-resource/api";

    public static void AddMcpOAuth(this IServiceCollection services, McpOAuthSettings settings)
    {
        // The default authentication middleware runs before the browser write guard.
        // On MCP endpoints even a request carrying a session cookie uses only OAuth.
        services.Configure<AuthenticationSchemeOptions>(Authentication.Scheme, options =>
            options.ForwardDefaultSelector = context =>
                context.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                    .Any(data => data.Policy == Policy) == true ? Scheme : null);

        services.AddSingleton(settings);
        if (settings.Integrated)
        {
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, McpAccessHandler>(Scheme, _ => { });
            services.AddOAuthClients();
        }
        else
        {
            AddExternalBearer(services, settings);
        }

        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .AddAuthenticationSchemes(Scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.User.FindAll("scope")
                .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .Contains(Scope, StringComparer.Ordinal)));
    }

    private static void AddExternalBearer(IServiceCollection services, McpOAuthSettings settings)
    {
        services.AddAuthentication().AddJwtBearer(Scheme, options =>
        {
            options.Authority = settings.Issuer;
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.SaveToken = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                ValidateIssuer = true,
                IssuerValidatorUsingConfiguration = (issuer, _, _, discovery) =>
                    issuer == settings.Issuer && discovery?.Issuer == issuer
                        ? issuer
                        : throw new SecurityTokenInvalidIssuerException("Unexpected MCP issuer."),
                ValidateAudience = true,
                ValidAudience = settings.Resource,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                RequireExpirationTime = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.Zero,
                ValidTypes = ["at+jwt", "application/at+jwt"],
                ValidAlgorithms = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"],
            };
            options.Events = new JwtBearerEvents
            {
                OnTokenValidated = async context =>
                {
                    if (context.Principal?.FindFirst("sub")?.Value != settings.Subject)
                    {
                        context.Fail("This subject has no MCP grant.");
                        return;
                    }

                    var store = context.HttpContext.RequestServices.GetRequiredService<IAgentAccessStore>();
                    var access = await store.FindAsync(settings.AgentId!.Value, context.HttpContext.RequestAborted);
                    if (access is null || access.Revoked)
                    {
                        context.Fail("This agent access is unavailable.");
                        return;
                    }

                    context.HttpContext.Features.Set(Caller.Agent(access));
                },
                OnChallenge = context =>
                {
                    context.HandleResponse();
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = Challenge(settings,
                        context.AuthenticateFailure is null ? null : "invalid_token");
                    return Task.CompletedTask;
                },
                OnForbidden = context =>
                {
                    context.Response.Headers.WWWAuthenticate = Challenge(settings, "insufficient_scope");
                    return Task.CompletedTask;
                },
            };
        });
    }

    public static void MapMcpOAuthMetadata(this IEndpointRouteBuilder app, McpOAuthSettings settings)
    {
        app.MapGet(MetadataPath, (HttpContext http) =>
        {
            http.Response.Headers.AccessControlAllowOrigin = "*";
            return Results.Json(new
            {
                resource = settings.Resource,
                authorization_servers = new[] { settings.Issuer },
                scopes_supported = new[] { Scope },
                bearer_methods_supported = new[] { "header" },
                resource_name = "personalaffe",
            });
        }).AllowAnonymous().ExcludeFromDescription();

        // The REST API is a resource of the built-in issuer only. With an external
        // issuer an app keeps using an agent token (docs/operations.md).
        if (!settings.Integrated)
        {
            return;
        }

        app.MapGet(ApiMetadataPath, (HttpContext http) =>
        {
            http.Response.Headers.AccessControlAllowOrigin = "*";
            return Results.Json(new
            {
                resource = settings.ApiResource,
                authorization_servers = new[] { settings.Issuer },
                scopes_supported = new[] { ApiScope },
                bearer_methods_supported = new[] { "header" },
                resource_name = "personalaffe API",
            });
        }).AllowAnonymous().ExcludeFromDescription();
    }

    internal static string Challenge(McpOAuthSettings settings, string? error) =>
        $"Bearer resource_metadata=\"{settings.MetadataUrl}\", scope=\"{Scope}\""
        + (error is null ? "" : $", error=\"{error}\"");

    /// <summary>What the door says on a refused <c>/api</c> request when apps can sign in.</summary>
    internal static string ApiChallenge(McpOAuthSettings settings, string? error) =>
        $"Bearer resource_metadata=\"{settings.ApiMetadataUrl}\", scope=\"{ApiScope}\""
        + (error is null ? "" : $", error=\"{error}\"");
}
