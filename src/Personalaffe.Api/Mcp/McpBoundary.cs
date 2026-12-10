using Personalaffe.Api.Http;

namespace Personalaffe.Api.Mcp;

internal static class McpBoundary
{
    internal const string Path = "/mcp";

    public static void UseMcpBoundary(this WebApplication app, McpOAuthSettings? settings)
    {
        app.Use(async (http, next) =>
        {
            var path = http.Request.Path;
            var isResource = path.StartsWithSegments(Path);
            var isIssuer = path.StartsWithSegments("/oauth")
                || path.StartsWithSegments("/.well-known/oauth-authorization-server");
            if (isResource || isIssuer)
            {
                http.Response.Headers.CacheControl = "private, no-store";
                if (settings is null || (isIssuer && !settings.Integrated))
                {
                    http.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                if (!http.Request.IsHttps)
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }

                // Native clients omit Origin. A browser must speak for the configured
                // workspace origin, independently of Host and forwarded headers.
                if (isResource && http.Request.Headers.TryGetValue("Origin", out var origins)
                    && (origins.Count != 1 || !string.Equals(origins[0], settings.Origin, StringComparison.OrdinalIgnoreCase)))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }
            else if ((settings is null && path.StartsWithSegments(McpOAuth.MetadataPath))
                || (settings is not { Integrated: true } && path.StartsWithSegments(McpOAuth.ApiMetadataPath)))
            {
                // Otherwise the web application's fallback would answer with a page.
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next(http);
        });
    }
}
