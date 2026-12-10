using Personalaffe.Api.Http;

namespace Personalaffe.UnitTests;

public sealed class OAuthRedirectTests
{
    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("https://claude.ai/api/mcp/auth_callback?x=1", false)]
    [InlineData("https://claude.ai/api/mcp/other/../auth_callback", false)]
    [InlineData("http://127.0.0.1:52001/callback", true)]
    [InlineData("http://127.0.0.1:52001/other", false)]
    [InlineData("http://localhost:52001/callback", false)]
    [InlineData("http://127.0.0.1:52001/callback?x=1", false)]
    public void Registered_redirects_match_literally_except_for_a_loopback_port(string value, bool allowed)
    {
        var client = new OAuthClient("client", "Client",
            ["https://claude.ai/api/mcp/auth_callback", "http://127.0.0.1/callback"], "none", null);
        Assert.Equal(allowed, client.AllowsRedirect(value));
    }

    [Theory]
    [InlineData("http://example.net/callback")]
    [InlineData("https://example.net/cb#fragment")]
    [InlineData("https://workspace.example@another.example/cb")]
    [InlineData("//example.net/path")]
    [InlineData("https://example.net/*")]
    public void Registration_rejects_an_unsafe_redirect(string value) =>
        Assert.False(OAuthClient.IsRedirectUri(value));
}

public sealed class PrivateUseRedirectTests
{
    [Theory]
    [InlineData("com.personido.android:/oauth/callback", true)]
    [InlineData("com.personido.android:/", true)]
    [InlineData("com.personido.android:/cb.v2/x-y_z~", true)]
    [InlineData("com.personido.android://oauth/callback", false)]
    [InlineData("com.personido.android:oauth/callback", false)]
    [InlineData("personido:/oauth/callback", false)]
    [InlineData("Com.Personido.Android:/oauth/callback", false)]
    [InlineData("com.personido.android:/oauth/callback?x=1", false)]
    [InlineData("com.personido.android:/oauth/callback#x", false)]
    [InlineData("javascript:/alert(1)", false)]
    [InlineData("data:/text", false)]
    public void A_native_app_scheme_is_reverse_dns_with_a_single_slash(string value, bool allowed)
    {
        Assert.Equal(allowed, OAuthClient.IsRedirectUri(value, publicClient: true));
        Assert.False(OAuthClient.IsRedirectUri(value, publicClient: false));
    }

    [Fact]
    public void Only_a_public_client_matches_its_registered_scheme_and_only_literally()
    {
        const string callback = "com.personido.android:/oauth/callback";
        Assert.True(new OAuthClient("app", "App", [callback], "none", null).AllowsRedirect(callback));
        Assert.False(new OAuthClient("app", "App", [callback], "none", null).AllowsRedirect(callback + "/other"));
        Assert.False(new OAuthClient("app", "App", [callback], "client_secret_basic", "00").AllowsRedirect(callback));
    }
}
