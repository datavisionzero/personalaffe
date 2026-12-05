using System.Net;
using System.Net.Http.Json;

namespace Personalaffe.IntegrationTests;

// Snapshots of the OAuth fields used by the issuer. No vendor network calls in CI.
internal sealed class PublishedClientMetadata(Action<Dictionary<string, object>>? customize = null) : HttpMessageHandler
{
    public const string ChatGpt = "https://chatgpt.com/oauth/client.json";
    public const string Codex = "https://chatgpt.com/oauth/codex/client.json";
    public const string Claude = "https://claude.ai/oauth/mcp-oauth-client-metadata";
    public const string ClaudeCode = "https://claude.ai/oauth/claude-code-client-metadata";
    public const string ChatGptCallback = "https://chatgpt.com/connector_platform_oauth_redirect";
    public const string ClaudeCallback = "https://claude.ai/api/mcp/auth_callback";
    public const string NativeCallback = "http://127.0.0.1:49153/callback";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var id = request.RequestUri!.AbsoluteUri;
        var name = id switch
        {
            ChatGpt => "ChatGPT", Codex => "Codex", Claude => "Claude", ClaudeCode => "Claude Code",
            _ => throw new InvalidOperationException($"Unexpected metadata URL {id}"),
        };
        string[] redirects = id switch
        {
            ChatGpt => [ChatGptCallback],
            Claude => [ClaudeCallback],
            _ => ["http://localhost/callback", "http://127.0.0.1/callback"],
        };
        var metadata = new Dictionary<string, object>
        {
            ["client_id"] = id, ["client_name"] = name, ["redirect_uris"] = redirects,
            ["response_types"] = new[] { "code" }, ["grant_types"] = new[] { "authorization_code", "refresh_token" },
            ["token_endpoint_auth_method"] = id == ChatGpt ? "private_key_jwt" : "none",
        };
        if (id == ChatGpt) metadata["token_endpoint_auth_methods_supported"] = new[] { "none", "private_key_jwt" };
        if (id == Codex) metadata["token_endpoint_auth_methods_supported"] = new[] { "none" };
        customize?.Invoke(metadata);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(metadata) });
    }
}
