using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Infrastructure.Persistence;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class McpGrantStoreTests(PostgresFixture postgres)
{
    private const string Resource = "https://workspace.example/mcp";
    private const string Redirect = "http://127.0.0.1:32123/callback";
    private const string Client = "a-client";
    private static readonly string Verifier = new('X', 64);
    private static readonly string Challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(Verifier)));

    [Fact]
    public async Task Concurrent_rotation_detects_replay_and_revokes_the_whole_family()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseAsync();
        await using var issuing = AnInstance.ContextFor(database);
        await AnInstance.MigratorFor(issuing).ApplyAsync(ct);
        var store = new McpGrantStore(issuing, TimeProvider.System);
        var code = await store.IssueCodeAsync(Client, Redirect, Resource, Challenge, "client", Permissions.Full, ct);
        var tokens = await store.ExchangeCodeAsync(code, Client, Redirect, Resource, Verifier, ct);
        Assert.NotNull(tokens);
        Assert.NotNull(await store.AuthenticateAsync(tokens.AccessToken, Resource, ct));

        async Task<McpTokens?> Refresh()
        {
            await using var connection = AnInstance.ContextFor(database);
            return await new McpGrantStore(connection, TimeProvider.System)
                .RefreshAsync(tokens.RefreshToken, Client, Resource, ct);
        }

        var attempts = await Task.WhenAll(Refresh(), Refresh());
        var winner = Assert.Single(attempts.OfType<McpTokens>());
        Assert.Contains(attempts, attempt => attempt is null);
        Assert.Null(await store.AuthenticateAsync(tokens.AccessToken, Resource, ct));
        Assert.Null(await store.AuthenticateAsync(winner.AccessToken, Resource, ct));
        Assert.Null(await store.RefreshAsync(winner.RefreshToken, Client, Resource, ct));
    }

    [Fact]
    public async Task Codes_are_bound_to_the_request_and_expiring_tokens_use_the_live_permissions()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseAsync();
        await using var issuing = AnInstance.ContextFor(database);
        await AnInstance.MigratorFor(issuing).ApplyAsync(ct);
        var clock = new TestClock();
        var store = new McpGrantStore(issuing, clock);
        var client = await store.RegisterClientAsync("client", [Redirect], "none", null, ct);
        Assert.NotNull(client);
        var id = client.ClientId;
        var code = await store.IssueCodeAsync(id, Redirect, Resource, Challenge, "client", Permissions.Full, ct);

        Assert.Null(await store.ExchangeCodeAsync(code, id, Redirect + "/other", Resource, Verifier, ct));
        Assert.Null(await store.ExchangeCodeAsync(code, id, Redirect, Resource, new string('A', 64), ct));
        Assert.Null(await store.ExchangeCodeAsync(code, id, Redirect, Resource + "/", Verifier, ct));
        Assert.Null(await store.ExchangeCodeAsync(code, Client, Redirect, Resource, Verifier, ct));
        var tokens = await store.ExchangeCodeAsync(code, id, Redirect, Resource, Verifier, ct);
        Assert.NotNull(tokens);
        Assert.Null(await store.AuthenticateAsync(tokens.AccessToken, Resource + "/", ct));
        Assert.Null(await store.AuthenticateAsync(tokens.RefreshToken, Resource, ct));
        Assert.Null(await store.RefreshAsync(tokens.RefreshToken, Client, Resource, ct));
        var caller = await store.AuthenticateAsync(tokens.AccessToken, Resource, ct);
        Assert.NotNull(caller);
        var access = await issuing.AgentAccess.FindAsync([caller.Id], ct);
        access!.Grant(Permissions.None, clock.Now);
        await issuing.SaveChangesAsync(ct);
        Assert.Equal(Permissions.None, (await store.AuthenticateAsync(tokens.AccessToken, Resource, ct))?.Permissions);

        clock.Now = clock.Now.AddHours(2);
        Assert.Null(await store.AuthenticateAsync(tokens.AccessToken, Resource, ct));
        var rotated = await store.RefreshAsync(tokens.RefreshToken, id, Resource, ct);
        Assert.NotNull(rotated);
        await store.RevokeAsync(rotated.RefreshToken, Client, ct);
        Assert.NotNull(await store.AuthenticateAsync(rotated.AccessToken, Resource, ct));
        await store.RevokeAsync(rotated.RefreshToken, id, ct);
        Assert.Null(await store.AuthenticateAsync(rotated.AccessToken, Resource, ct));
        clock.Now = clock.Now.AddDays(2);
        Assert.NotNull(await store.FindClientAsync(id, ct));
    }

    [Fact]
    public async Task An_app_grant_slides_with_every_refresh_and_an_mcp_grant_does_not()
    {
        const string api = "https://workspace.example/api";
        var ct = TestContext.Current.CancellationToken;
        var database = await postgres.CreateDatabaseAsync();
        await using var issuing = AnInstance.ContextFor(database);
        await AnInstance.MigratorFor(issuing).ApplyAsync(ct);
        var clock = new TestClock();
        var store = new McpGrantStore(issuing, clock, new AppGrantSettings(TimeSpan.FromDays(90)));

        var app = await store.ExchangeCodeAsync(
            await store.IssueCodeAsync(Client, Redirect, api, Challenge, "Personido", Permissions.Full, ct),
            Client, Redirect, api, Verifier, ct);
        var mcp = await store.ExchangeCodeAsync(
            await store.IssueCodeAsync(Client, Redirect, Resource, Challenge, "client", Permissions.Full, ct),
            Client, Redirect, null, Verifier, ct);
        Assert.NotNull(app);
        Assert.NotNull(mcp);
        Assert.Equal(api, app.Resource);
        Assert.Equal(Resource, mcp.Resource);

        // Three refreshes 80 days apart: 240 days in all, never 90 without one.
        for (var i = 0; i < 3; i++)
        {
            clock.Now = clock.Now.AddDays(80);
            app = await store.RefreshAsync(app.RefreshToken, Client, null, ct);
            Assert.NotNull(app);
            Assert.NotNull(await store.AuthenticateAsync(app.AccessToken, api, ct));
        }

        // The MCP grant still ends thirty days after consent.
        Assert.Null(await store.RefreshAsync(mcp.RefreshToken, Client, Resource, ct));

        clock.Now = clock.Now.AddDays(91);
        Assert.Null(await store.RefreshAsync(app.RefreshToken, Client, api, ct));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
