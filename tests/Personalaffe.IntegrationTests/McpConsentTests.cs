using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Personalaffe.Api.Http;
using Personalaffe.Application.Ports;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class McpConsentTests(PostgresFixture postgres)
{
    private const string Origin = "https://workspace.example";
    private const string Callback = "https://client.example/oauth/return";
    private static readonly WebApplicationFactoryClientOptions Browser = new() { BaseAddress = new Uri(Origin), AllowAutoRedirect = false };

    [Fact]
    public async Task Consent_requires_an_unlocked_owner_and_a_same_origin_decision()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new Clock();
        await using var instance = await AnInstance.StartedWithAsync(postgres, services => services.AddSingleton<TimeProvider>(clock),
            new Dictionary<string, string?> { [PublicUrlSettings.Variable] = Origin });
        await AnOwner.SetUpAsync(instance, ct);
        using var remote = instance.CreateClient(Browser);
        using var browser = instance.CreateClient(Browser);

        using var registration = await remote.PostAsJsonAsync("/oauth/register",
            new { client_name = "Consent test", redirect_uris = new[] { Callback }, token_endpoint_auth_method = "none" }, ct);
        registration.EnsureSuccessStatusCode();
        var client = (await registration.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("client_id").GetString();
        var parameters = new Dictionary<string, string?>
        {
            ["client_id"] = client, ["response_type"] = "code", ["redirect_uri"] = Callback + "/other",
            ["code_challenge"] = new string('A', 43), ["code_challenge_method"] = "S256", ["state"] = "test-state",
        };
        using var wrong = await remote.GetAsync(QueryHelpers.AddQueryString("/oauth/authorize", parameters), ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Null(wrong.Headers.Location);

        parameters["redirect_uri"] = Callback;
        parameters["code_challenge_method"] = "plain";
        using var plain = await remote.GetAsync(QueryHelpers.AddQueryString("/oauth/authorize", parameters), ct);
        Assert.Equal(Callback, plain.Headers.Location!.GetLeftPart(UriPartial.Path));
        var error = QueryHelpers.ParseQuery(plain.Headers.Location.Query);
        Assert.Equal("invalid_request", error["error"]);
        Assert.Equal(Origin, error["iss"]);
        Assert.Equal("test-state", error["state"]);

        parameters["code_challenge_method"] = "S256";
        using var start = await remote.GetAsync(QueryHelpers.AddQueryString("/oauth/authorize", parameters), ct);
        var screen = new Uri(new Uri(Origin), start.Headers.Location!);
        var ticket = QueryHelpers.ParseQuery(screen.Fragment[1..])["request"].ToString();
        var review = QueryHelpers.AddQueryString("/oauth/consent", "request", ticket);
        var decision = new { request = ticket, allow = false };
        using var anon = await remote.GetAsync(review, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anon.StatusCode);
        using var login = await browser.PostAsJsonAsync("/api/session", new { email = AnOwner.Address, password = AnOwner.Secret }, ct);
        login.EnsureSuccessStatusCode();
        var details = await browser.GetFromJsonAsync<JsonElement>(review, ct);
        Assert.Equal("Consent test", details.GetProperty("client_name").GetString());
        Assert.Equal(Callback, details.GetProperty("redirect_uri").GetString());
        using var csrf = await browser.PostAsJsonAsync("/oauth/consent", decision, ct);
        Assert.Equal(HttpStatusCode.Forbidden, csrf.StatusCode);

        browser.DefaultRequestHeaders.Add("Origin", Origin);
        browser.DefaultRequestHeaders.Add(CsrfProtection.Header, "1");
        using var corrupt = await browser.PostAsJsonAsync("/oauth/consent", new { request = "bad-ticket", allow = true }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, corrupt.StatusCode);
        using var denied = await browser.PostAsJsonAsync("/oauth/consent", decision, ct);
        denied.EnsureSuccessStatusCode();
        var result = await denied.Content.ReadFromJsonAsync<JsonElement>(ct);
        var callback = new Uri(result.GetProperty("redirect_to").GetString()!);
        Assert.Equal("access_denied", QueryHelpers.ParseQuery(callback.Query)["error"]);
        Assert.False(QueryHelpers.ParseQuery(callback.Query).ContainsKey("code"));
        Assert.Empty((await browser.GetFromJsonAsync<JsonElement[]>("/api/agents", ct))!);

        using var enable = await browser.PutAsJsonAsync("/api/security/inactivity-lock",
            new { enabled = true, pin = "0042", inactivity_minutes = 1, current_password = AnOwner.Secret }, ct);
        enable.EnsureSuccessStatusCode();
        clock.Now += TimeSpan.FromMinutes(2);
        using var locked = await browser.PostAsJsonAsync("/oauth/consent",
            new { request = ticket, allow = true, permissions = new { files = "read_write" } }, ct);
        Assert.Equal((HttpStatusCode)423, locked.StatusCode);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
