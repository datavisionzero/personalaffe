using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;
using Personalaffe.Api.Http;
using Personalaffe.Domain;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class McpOAuthTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Discovery_and_challenge_identify_the_configured_resource_and_issuer()
    {
        var ct = TestContext.Current.CancellationToken;
        using var issuer = await McpTestIssuer.CreateAsync(postgres, Permissions.None, ct);
        using var client = issuer.Client();
        client.DefaultRequestHeaders.Authorization = null;
        client.DefaultRequestHeaders.Host = "other.example";
        var metadata = await client.GetFromJsonAsync<JsonElement>(McpOAuth.MetadataPath, ct);
        Assert.Equal(McpTestIssuer.Origin + "/mcp", metadata.GetProperty("resource").GetString());
        Assert.Equal(McpTestIssuer.Issuer, metadata.GetProperty("authorization_servers")[0].GetString());
        Assert.Equal(McpOAuth.Scope, metadata.GetProperty("scopes_supported")[0].GetString());
        using var challenge = await client.PostAsync("/mcp", null, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Contains("resource_metadata=\"" + McpTestIssuer.Origin + McpOAuth.MetadataPath + "\"",
            Assert.Single(challenge.Headers.WwwAuthenticate).Parameter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tokens_bind_to_the_resource_owner_and_local_grant_and_are_isolated_from_REST()
    {
        var ct = TestContext.Current.CancellationToken;
        using var issuer = await McpTestIssuer.CreateAsync(postgres, Permissions.Full, ct);
        using var client = issuer.Client();
        using var rest = await client.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, rest.StatusCode);

        using var unrelated = RSA.Create(2048);
        var wrongKey = new RsaSecurityKey(unrelated) { KeyId = "current" };
        foreach (var token in new[]
        {
            issuer.Token(issuer: "https://another.example"),
            issuer.Token(audience: McpTestIssuer.Origin + "/api"),
            issuer.Token(audience: McpTestIssuer.Origin + "/mcp/"),
            issuer.Token(subject: "another user"),
            issuer.Token(type: "JWT"),
            issuer.Token(expired: true),
            issuer.Token(signingKey: wrongKey),
            issuer.AgentSecret,
        })
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var refused = await client.PostAsync("/mcp", null, ct);
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            Assert.Contains("invalid_token", Assert.Single(refused.Headers.WwwAuthenticate).Parameter, StringComparison.Ordinal);
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.Token(scope: "unrelated"));
        using var forbidden = await client.PostAsync("/mcp", null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Contains("insufficient_scope", Assert.Single(forbidden.Headers.WwwAuthenticate).Parameter, StringComparison.Ordinal);

        await using var db = AnInstance.ContextFor(issuer.Instance.ConnectionString);
        var grant = await db.AgentAccess.FindAsync([issuer.AgentId], ct);
        grant!.Revoke(DateTimeOffset.UtcNow);
        await db.SaveChangesAsync(ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.Token());
        using var revoked = await client.PostAsync("/mcp", null, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }
}
