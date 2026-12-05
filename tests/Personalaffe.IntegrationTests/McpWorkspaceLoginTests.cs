using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Personalaffe.Api.Http;
using Personalaffe.Application.Ports;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class McpWorkspaceLoginTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData(null, PublishedClientMetadata.NativeCallback)]
    [InlineData(PublishedClientMetadata.ChatGpt, PublishedClientMetadata.ChatGptCallback)]
    [InlineData(PublishedClientMetadata.Claude, PublishedClientMetadata.ClaudeCallback)]
    [InlineData(PublishedClientMetadata.Codex, PublishedClientMetadata.NativeCallback)]
    [InlineData(PublishedClientMetadata.ClaudeCode, PublishedClientMetadata.NativeCallback)]
    public async Task Workspace_login_grants_a_remote_client_access_until_the_owner_revokes_it(string? client, string callback)
    {
        const string origin = "https://workspace.example";
        var ct = TestContext.Current.CancellationToken;
        await using var instance = await AnInstance.StartedWithAsync(postgres,
            services => services.AddHttpClient(nameof(OAuthClients))
                .ConfigurePrimaryHttpMessageHandler(() => new PublishedClientMetadata()),
            new Dictionary<string, string?> { [PublicUrlSettings.Variable] = origin });
        var options = new WebApplicationFactoryClientOptions { BaseAddress = new Uri(origin), AllowAutoRedirect = false };
        using var remote = instance.CreateClient(options);
        using var owner = instance.CreateClient(options);
        await AnOwner.SetUpAsync(instance, ct);
        owner.DefaultRequestHeaders.Add("Origin", origin);
        owner.DefaultRequestHeaders.Add(CsrfProtection.Header, "1");
        using var login = await owner.PostAsJsonAsync("/api/session", new { email = AnOwner.Address, password = AnOwner.Secret }, ct);
        login.EnsureSuccessStatusCode();

        var metadata = await remote.GetFromJsonAsync<JsonElement>(McpOAuth.MetadataPath, ct);
        Assert.Equal(origin, metadata.GetProperty("authorization_servers")[0].GetString());
        var issuer = await remote.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server", ct);
        if (client is null)
        {
            using var registration = await remote.PostAsJsonAsync(issuer.GetProperty("registration_endpoint").GetString(),
                new { client_name = "My MCP client", redirect_uris = new[] { callback }, token_endpoint_auth_method = "none" }, ct);
            registration.EnsureSuccessStatusCode();
            client = (await registration.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("client_id").GetString()!;
        }
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var request = QueryHelpers.AddQueryString(issuer.GetProperty("authorization_endpoint").GetString()!,
            new Dictionary<string, string?>
            {
                ["client_id"] = client, ["response_type"] = "code", ["redirect_uri"] = callback,
                ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
                ["code_challenge_method"] = "S256", ["resource"] = origin + "/mcp",
                ["scope"] = McpOAuth.Scope, ["state"] = "client-state",
            });
        using var authorize = await remote.GetAsync(request, ct);
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        var screen = new Uri(new Uri(origin), authorize.Headers.Location!);
        Assert.Equal("/connect/mcp", screen.AbsolutePath);
        var ticket = QueryHelpers.ParseQuery(screen.Fragment[1..])["request"].ToString();
        using var approve = await owner.PostAsJsonAsync("/oauth/consent", new
        {
            request = ticket, allow = true, permissions = new { scratchpad = "read", tasks = "none" },
        }, ct);
        approve.EnsureSuccessStatusCode();
        var location = new Uri((await approve.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("redirect_to").GetString()!);
        var result = QueryHelpers.ParseQuery(location.Query);
        Assert.Equal(callback, location.GetLeftPart(UriPartial.Path));
        Assert.Equal(origin, result["iss"]);
        Assert.Equal("client-state", result["state"]);

        using var exchange = await remote.PostAsync(issuer.GetProperty("token_endpoint").GetString(),
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code_verifier"] = verifier,
                ["redirect_uri"] = callback, ["code"] = result["code"].ToString(), ["resource"] = origin + "/mcp",
            }), ct);
        exchange.EnsureSuccessStatusCode();
        var tokens = await exchange.Content.ReadFromJsonAsync<JsonElement>(ct);
        remote.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(origin + "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
        }, remote);
        await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: ct);
        Assert.NotEqual(true, (await mcp.CallToolAsync("read_scratchpad", cancellationToken: ct)).IsError);
        Assert.Equal(true, (await mcp.CallToolAsync("read_lists", cancellationToken: ct)).IsError);
        using var wrongResource = await remote.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongResource.StatusCode);

        var agents = await owner.GetFromJsonAsync<JsonElement[]>("/api/agents", ct);
        var id = Assert.Single(agents!).GetProperty("id").GetGuid();
        using var revoke = await owner.DeleteAsync("/api/agents/" + id, ct);
        revoke.EnsureSuccessStatusCode();
        using var refused = await remote.PostAsync("/mcp", null, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }
}
