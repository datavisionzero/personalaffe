using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Personalaffe.Api.Http;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class McpClientRegistrationTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData(null, "none", true)]
    [InlineData("none", "private_key_jwt", false)]
    [InlineData("private_key_jwt", null, false)]
    [InlineData(null, null, false)]
    public async Task Published_methods_take_precedence_over_the_legacy_preference(
        string? preference, string? supportedMethod, bool accepted)
    {
        await using var instance = await AnInstance.StartedWithAsync(postgres, services =>
            services.AddHttpClient(nameof(OAuthClients)).ConfigurePrimaryHttpMessageHandler(() =>
                new PublishedClientMetadata(metadata =>
                {
                    if (preference is null) metadata.Remove("token_endpoint_auth_method");
                    else metadata["token_endpoint_auth_method"] = preference;
                    if (supportedMethod is null) metadata.Remove("token_endpoint_auth_methods_supported");
                    else metadata["token_endpoint_auth_methods_supported"] = new[] { supportedMethod };
                })), new Dictionary<string, string?> { [PublicUrlSettings.Variable] = "https://workspace.example" });
        await using var scope = instance.Services.CreateAsyncScope();
        var clients = scope.ServiceProvider.GetRequiredService<OAuthClients>();
        var client = await clients.ResolveAsync(PublishedClientMetadata.ChatGpt, TestContext.Current.CancellationToken);
        Assert.Equal(accepted ? "none" : null, client?.AuthMethod);
    }

    [Theory]
    [InlineData("client_secret_basic")]
    [InlineData("client_secret_post")]
    public async Task Dynamic_client_secret_is_required_for_exchange_and_revocation(string method)
    {
        const string origin = "https://workspace.example";
        const string redirect = "https://claude.ai/api/mcp/auth_callback";
        var ct = TestContext.Current.CancellationToken;
        await using var instance = AnInstance.Configured(await postgres.CreateDatabaseAsync(),
            new Dictionary<string, string?> { [PublicUrlSettings.Variable] = origin });
        using var remote = instance.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(origin) });
        using var response = await remote.PostAsJsonAsync("/oauth/register", new
        {
            client_name = "My client", redirect_uris = new[] { redirect }, token_endpoint_auth_method = method,
        }, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var registration = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        var id = registration.GetProperty("client_id").GetString()!;
        var secret = registration.GetProperty("client_secret").GetString()!;
        var verifier = new string('s', 72);
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        await using var scope = instance.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<McpGrantStore>();
        var code = await store.IssueCodeAsync(id, redirect, origin + "/mcp", challenge, "My client", Permissions.Full, ct);
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = id, ["grant_type"] = "authorization_code", ["code"] = code,
            ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
        };
        using var refused = await remote.PostAsync("/oauth/token", new FormUrlEncodedContent(fields), ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        if (method == "client_secret_basic")
        {
            remote.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(id + ":" + secret)));
            fields.Remove("client_id");
        }
        else
        {
            fields["client_secret"] = secret;
        }
        using var exchange = await remote.PostAsync("/oauth/token", new FormUrlEncodedContent(fields), ct);
        exchange.EnsureSuccessStatusCode();
        var bearer = (await exchange.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("access_token").GetString()!;
        Assert.NotNull(await store.AuthenticateAsync(bearer, origin + "/mcp", ct));

        fields.Remove("grant_type");
        fields.Remove("code");
        fields.Remove("code_verifier");
        fields.Remove("redirect_uri");
        fields["token"] = bearer;
        using var revoke = await remote.PostAsync("/oauth/revoke", new FormUrlEncodedContent(fields), ct);
        revoke.EnsureSuccessStatusCode();
        Assert.Null(await store.AuthenticateAsync(bearer, origin + "/mcp", ct));
    }
}
