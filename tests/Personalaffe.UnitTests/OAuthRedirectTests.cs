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
