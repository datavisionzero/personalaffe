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

/// <summary>
/// A native app signs the owner in through the built-in issuer and reaches the REST API
/// with what it was given (<c>docs/operations.md</c>, "Connecting the Android app").
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class AppSignInTests(PostgresFixture postgres)
{
    private const string Origin = "https://workspace.example";
    private const string Api = Origin + "/api";
    private const string Callback = "com.personido.android:/oauth/callback";
    private static readonly WebApplicationFactoryClientOptions Https = new() { BaseAddress = new Uri(Origin), AllowAutoRedirect = false };

    [Fact]
    public async Task An_app_signs_in_with_its_own_scheme_and_reaches_the_api_as_an_agent_until_revoked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var signedIn = await SignedInAsync(ct);
        var (_, owner, app) = signedIn;

        // Discovery starts at the refusal.
        using var anonymous = await app.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(Problem, anonymous.Content.Headers.ContentType?.MediaType);
        var challenge = anonymous.Headers.WwwAuthenticate.ToString();
        Assert.Contains($"resource_metadata=\"{Origin}/.well-known/oauth-protected-resource/api\"", challenge);
        Assert.Contains("scope=\"personalaffe.api\"", challenge);
        var resource = await app.GetFromJsonAsync<JsonElement>(McpOAuth.ApiMetadataPath, ct);
        Assert.Equal(Api, resource.GetProperty("resource").GetString());
        Assert.Equal(Origin, resource.GetProperty("authorization_servers")[0].GetString());
        var issuer = await app.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server", ct);
        Assert.Equal(["personalaffe.mcp", "personalaffe.api"],
            issuer.GetProperty("scopes_supported").EnumerateArray().Select(scope => scope.GetString()));

        var client = await RegisterAsync(app, ct);
        var tokens = await AuthorizeAsync(app, owner, client, Api, McpOAuth.ApiScope, AllSix, ct);
        Assert.Equal("personalaffe.api", tokens.GetProperty("scope").GetString());
        Assert.Equal(3600, tokens.GetProperty("expires_in").GetInt32());

        app.DefaultRequestHeaders.Authorization = Bearer(tokens.GetProperty("access_token").GetString()!);
        var me = await app.GetFromJsonAsync<JsonElement>("/api/me", ct);
        Assert.Equal("agent", me.GetProperty("kind").GetString());
        Assert.Equal("read_write", me.GetProperty("permissions").GetProperty("bookmarks").GetString());
        Assert.Equal("read", me.GetProperty("permissions").GetProperty("long_term_memory").GetString());

        // A bearer request has no session, so the browser's CSRF check does not apply.
        using var captured = await app.PostAsJsonAsync("/api/scratchpad/entries", new { text = "From the phone" }, ct);
        Assert.Equal(HttpStatusCode.Created, captured.StatusCode);

        // An agent, never the owner.
        using var agents = await app.GetAsync("/api/agents", ct);
        Assert.Equal(HttpStatusCode.Forbidden, agents.StatusCode);
        using var sessions = await app.GetAsync("/api/sessions", ct);
        Assert.Equal(HttpStatusCode.Forbidden, sessions.StatusCode);

        var granted = Assert.Single((await owner.GetFromJsonAsync<JsonElement[]>("/api/agents", ct))!);
        Assert.Matches(@"\AApp Personido \([0-9A-F]{12}\)\z", granted.GetProperty("name").GetString());

        using var revoke = await owner.DeleteAsync("/api/agents/" + granted.GetProperty("id").GetGuid(), ct);
        revoke.EnsureSuccessStatusCode();
        using var revoked = await app.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Contains("error=\"invalid_token\"", revoked.Headers.WwwAuthenticate.ToString());
        app.DefaultRequestHeaders.Authorization = null;
        using var refresh = await RefreshAsync(app, client, tokens.GetProperty("refresh_token").GetString()!, ct);
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
    }

    [Fact]
    public async Task An_mcp_token_never_opens_the_api_and_an_api_token_never_opens_mcp()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var signedIn = await SignedInAsync(ct);
        var (_, owner, app) = signedIn;
        var client = await RegisterAsync(app, ct);

        var mcp = await AuthorizeAsync(app, owner, client, Origin + "/mcp", McpOAuth.Scope, AllSix, ct);
        var api = await AuthorizeAsync(app, owner, client, Api, McpOAuth.ApiScope, AllSix, ct);
        Assert.Equal("personalaffe.mcp", mcp.GetProperty("scope").GetString());
        var names = (await owner.GetFromJsonAsync<JsonElement[]>("/api/agents", ct))!
            .Select(agent => agent.GetProperty("name").GetString()![..4]).Order();
        Assert.Equal(["App ", "MCP "], names);

        app.DefaultRequestHeaders.Authorization = Bearer(mcp.GetProperty("access_token").GetString()!);
        using var mcpOnApi = await app.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, mcpOnApi.StatusCode);

        app.DefaultRequestHeaders.Authorization = Bearer(api.GetProperty("access_token").GetString()!);
        using var apiOnMcp = await app.PostAsync("/mcp", null, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, apiOnMcp.StatusCode);
        Assert.Contains("oauth-protected-resource/mcp", apiOnMcp.Headers.WwwAuthenticate.ToString());
        (await app.GetAsync("/api/me", ct)).EnsureSuccessStatusCode();

        // Each with the MCP token works where it belongs.
        app.DefaultRequestHeaders.Authorization = Bearer(mcp.GetProperty("access_token").GetString()!);
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(Origin + "/mcp"), TransportMode = HttpTransportMode.StreamableHttp,
        }, app);
        await using (var session = await McpClient.CreateAsync(transport, cancellationToken: ct))
        {
            Assert.NotEqual(true, (await session.CallToolAsync("read_scratchpad", cancellationToken: ct)).IsError);
        }

        // Neither refresh token can be turned into the other resource's tokens.
        app.DefaultRequestHeaders.Authorization = null;
        using var crossed = await RefreshAsync(app, client, mcp.GetProperty("refresh_token").GetString()!, ct, Api);
        Assert.Equal("invalid_grant", await ErrorAsync(crossed, ct));
        using var crossedScope = await RefreshAsync(app, client, api.GetProperty("refresh_token").GetString()!, ct,
            scope: McpOAuth.Scope);
        Assert.Equal("invalid_grant", await ErrorAsync(crossedScope, ct));
        using var mismatched = await RefreshAsync(app, client, api.GetProperty("refresh_token").GetString()!, ct,
            Api, McpOAuth.Scope);
        Assert.Equal("invalid_scope", await ErrorAsync(mismatched, ct));
        using var elsewhere = await RefreshAsync(app, client, api.GetProperty("refresh_token").GetString()!, ct,
            Origin + "/api/");
        Assert.Equal("invalid_target", await ErrorAsync(elsewhere, ct));
    }

    [Fact]
    public async Task Reusing_a_refresh_token_ends_the_whole_family()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var signedIn = await SignedInAsync(ct);
        var (_, owner, app) = signedIn;
        var client = await RegisterAsync(app, ct);
        var first = await AuthorizeAsync(app, owner, client, Api, McpOAuth.ApiScope, AllSix, ct);

        using var rotation = await RefreshAsync(app, client, first.GetProperty("refresh_token").GetString()!, ct);
        rotation.EnsureSuccessStatusCode();
        var second = await rotation.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("personalaffe.api", second.GetProperty("scope").GetString());
        app.DefaultRequestHeaders.Authorization = Bearer(second.GetProperty("access_token").GetString()!);
        (await app.GetAsync("/api/me", ct)).EnsureSuccessStatusCode();

        app.DefaultRequestHeaders.Authorization = null;
        using var replay = await RefreshAsync(app, client, first.GetProperty("refresh_token").GetString()!, ct);
        Assert.Equal("invalid_grant", await ErrorAsync(replay, ct));

        app.DefaultRequestHeaders.Authorization = Bearer(second.GetProperty("access_token").GetString()!);
        using var after = await app.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        app.DefaultRequestHeaders.Authorization = null;
        using var latest = await RefreshAsync(app, client, second.GetProperty("refresh_token").GetString()!, ct);
        Assert.Equal("invalid_grant", await ErrorAsync(latest, ct));
        var agent = Assert.Single((await owner.GetFromJsonAsync<JsonElement[]>("/api/agents", ct))!);
        Assert.NotEqual(JsonValueKind.Null, agent.GetProperty("revoked_at").ValueKind);
    }

    [Fact]
    public async Task Only_a_public_client_registers_a_private_use_scheme_and_only_one_with_a_dot()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var instance = AnInstance.Configured(await postgres.CreateDatabaseAsync(),
            new Dictionary<string, string?> { [PublicUrlSettings.Variable] = Origin });
        using var app = instance.CreateClient(Https);

        async Task<string?> Register(string redirect, string method, string? scope = null)
        {
            using var response = await app.PostAsJsonAsync("/oauth/register", new Dictionary<string, object?>
            {
                ["client_name"] = "Personido", ["redirect_uris"] = new[] { redirect },
                ["token_endpoint_auth_method"] = method, ["scope"] = scope,
            }.Where(pair => pair.Value is not null).ToDictionary(), ct);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            return response.IsSuccessStatusCode ? body.GetProperty("scope").GetString() : body.GetProperty("error").GetString();
        }

        Assert.Equal("personalaffe.mcp personalaffe.api", await Register(Callback, "none"));
        Assert.Equal("personalaffe.api", await Register(Callback, "none", McpOAuth.ApiScope));
        Assert.Equal("invalid_redirect_uri", await Register(Callback, "client_secret_basic"));
        Assert.Equal("invalid_redirect_uri", await Register("personido:/oauth/callback", "none"));
        Assert.Equal("invalid_redirect_uri", await Register("com.personido.android://oauth/callback", "none"));
        Assert.Equal("invalid_client_metadata", await Register(Callback, "none", "personalaffe.admin"));
    }

    [Fact]
    public async Task Without_the_built_in_issuer_the_api_names_no_sign_in()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var instance = AnInstance.Configured(await postgres.CreateDatabaseAsync(),
            new Dictionary<string, string?> { [PublicUrlSettings.Variable] = "http://workspace.example" });
        using var app = instance.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://workspace.example") });

        using var refused = await app.GetAsync("/api/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Empty(refused.Headers.WwwAuthenticate);
        using var metadata = await app.GetAsync(McpOAuth.ApiMetadataPath, ct);
        Assert.Equal(HttpStatusCode.NotFound, metadata.StatusCode);
    }

    private const string Problem = "application/problem+json";

    private static readonly object AllSix = new
    {
        scratchpad = "read_write", knowledge = "read", tasks = "read", files = "none",
        bookmarks = "read_write", long_term_memory = "read",
    };

    private async Task<SignedIn> SignedInAsync(CancellationToken ct)
    {
        var instance = AnInstance.Configured(await postgres.CreateDatabaseAsync(),
            new Dictionary<string, string?> { [PublicUrlSettings.Variable] = Origin });
        var owner = instance.CreateClient(Https);
        var app = instance.CreateClient(Https);
        await AnOwner.SetUpAsync(instance, ct);
        owner.DefaultRequestHeaders.Add("Origin", Origin);
        owner.DefaultRequestHeaders.Add(CsrfProtection.Header, "1");
        using var login = await owner.PostAsJsonAsync("/api/session", new { email = AnOwner.Address, password = AnOwner.Secret }, ct);
        login.EnsureSuccessStatusCode();
        return new SignedIn(instance, owner, app);
    }

    private static async Task<string> RegisterAsync(HttpClient app, CancellationToken ct)
    {
        using var registration = await app.PostAsJsonAsync("/oauth/register", new
        {
            client_name = "Personido", redirect_uris = new[] { Callback }, token_endpoint_auth_method = "none",
        }, ct);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        return (await registration.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("client_id").GetString()!;
    }

    /// <summary>The whole browser leg and the code exchange, as the app and the owner each see it.</summary>
    private static async Task<JsonElement> AuthorizeAsync(HttpClient app, HttpClient owner, string client,
        string resource, string scope, object permissions, CancellationToken ct)
    {
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        using var authorize = await app.GetAsync(QueryHelpers.AddQueryString("/oauth/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = client, ["response_type"] = "code", ["redirect_uri"] = Callback,
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256", ["resource"] = resource, ["scope"] = scope, ["state"] = "app-state",
        }), ct);
        Assert.Equal(HttpStatusCode.Redirect, authorize.StatusCode);
        var screen = new Uri(new Uri(Origin), authorize.Headers.Location!);
        Assert.Equal("/connect/mcp", screen.AbsolutePath);
        var ticket = QueryHelpers.ParseQuery(screen.Fragment[1..])["request"].ToString();

        var details = await owner.GetFromJsonAsync<JsonElement>(QueryHelpers.AddQueryString("/oauth/consent", "request", ticket), ct);
        Assert.Equal(Callback, details.GetProperty("redirect_uri").GetString());
        Assert.Equal(resource, details.GetProperty("resource").GetString());
        Assert.Equal(resource == Api ? "app" : "mcp", details.GetProperty("kind").GetString());

        using var approve = await owner.PostAsJsonAsync("/oauth/consent", new { request = ticket, allow = true, permissions }, ct);
        approve.EnsureSuccessStatusCode();
        var redirect = (await approve.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("redirect_to").GetString()!;
        Assert.StartsWith(Callback + "?", redirect, StringComparison.Ordinal);
        var result = QueryHelpers.ParseQuery(redirect[(Callback.Length + 1)..]);
        Assert.Equal(Origin, result["iss"]);
        Assert.Equal("app-state", result["state"]);

        using var exchange = await app.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = client, ["code_verifier"] = verifier,
            ["redirect_uri"] = Callback, ["code"] = result["code"].ToString(), ["resource"] = resource,
        }), ct);
        exchange.EnsureSuccessStatusCode();
        return await exchange.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient app, string client, string refresh,
        CancellationToken ct, string? resource = null, string? scope = null)
    {
        var fields = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = client, ["refresh_token"] = refresh,
        };
        if (resource is not null) fields["resource"] = resource;
        if (scope is not null) fields["scope"] = scope;
        return app.PostAsync("/oauth/token", new FormUrlEncodedContent(fields), ct);
    }

    private static async Task<string?> ErrorAsync(HttpResponseMessage response, CancellationToken ct) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("error").GetString();

    private static AuthenticationHeaderValue Bearer(string token) => new("Bearer", token);

    private sealed record SignedIn(AnInstance Instance, HttpClient Owner, HttpClient App) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Owner.Dispose();
            App.Dispose();
            await Instance.DisposeAsync();
        }
    }
}
