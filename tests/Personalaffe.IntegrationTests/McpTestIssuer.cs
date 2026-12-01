using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Personalaffe.Api.Http;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;

namespace Personalaffe.IntegrationTests;

/// <summary>Only the HTTPS backchannel is substituted. The instance reads discovery, JWKS and signed JWTs.</summary>
internal sealed class McpTestIssuer : IDisposable
{
    internal const string Origin = "https://workspace.example";
    internal const string Issuer = "https://login.example/realm/owner";
    internal const string Subject = "a-stable-owner-subject";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _key;

    private McpTestIssuer(string database, AgentAccess access, string secret)
    {
        AgentId = access.Id;
        AgentSecret = secret;
        _key = new RsaSecurityKey(_rsa) { KeyId = "current" };
        Instance = AnInstance.AgainstWith(database, services =>
            services.Configure<JwtBearerOptions>(McpOAuth.Scheme, options =>
                options.BackchannelHttpHandler = new Documents(_key)), new Dictionary<string, string?>
        {
            [PublicUrlSettings.Variable] = Origin,
            [McpOAuthSettings.IssuerVariable] = Issuer,
            [McpOAuthSettings.SubjectVariable] = Subject,
            [McpOAuthSettings.AgentVariable] = AgentId.ToString(),
        });
    }

    public AnInstance Instance { get; }
    public Guid AgentId { get; }
    public string AgentSecret { get; }

    public static async Task<McpTestIssuer> CreateAsync(
        PostgresFixture postgres, Permissions permissions, CancellationToken ct)
    {
        var (access, secret) = AgentAccess.Grant("MCP integration", permissions, DateTimeOffset.UtcNow);
        var fixture = new McpTestIssuer(await postgres.CreateDatabaseAsync(), access, secret);
        try
        {
            await AnOwner.SetUpAsync(fixture.Instance, ct);
            await using var context = AnInstance.ContextFor(fixture.Instance.ConnectionString);
            context.AgentAccess.Add(access);
            await context.SaveChangesAsync(ct);
            return fixture;
        }
        catch
        {
            fixture.Dispose();
            throw;
        }
    }

    public HttpClient Client()
    {
        var client = Instance.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri(Origin) });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token());
        return client;
    }

    public string Token(
        string issuer = Issuer, string audience = Origin + "/mcp", string subject = Subject,
        string scope = McpOAuth.Scope, string type = "at+jwt",
        bool expired = false, SecurityKey? signingKey = null)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            TokenType = type,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = subject, ["scope"] = scope, ["client_id"] = "test-client", ["jti"] = Guid.NewGuid().ToString(),
            },
            NotBefore = now.AddMinutes(-10),
            IssuedAt = now.AddMinutes(-10),
            Expires = expired ? now.AddMinutes(-1) : now.AddMinutes(5),
            SigningCredentials = new SigningCredentials(signingKey ?? _key, SecurityAlgorithms.RsaSha256),
        });
    }

    public void Dispose()
    {
        Instance.Dispose();
        _rsa.Dispose();
    }

    private sealed class Documents(RsaSecurityKey signingKey) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var publicKey = signingKey.Rsa.ExportParameters(false);
            return Task.FromResult(request.RequestUri!.AbsoluteUri switch
            {
                Issuer + "/.well-known/openid-configuration" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { issuer = Issuer, jwks_uri = Issuer + "/keys" }),
                },
                Issuer + "/keys" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        keys = new[] { new
                        {
                            kty = "RSA", kid = signingKey.KeyId, use = "sig", alg = "RS256",
                            n = Base64UrlEncoder.Encode(publicKey.Modulus!), e = Base64UrlEncoder.Encode(publicKey.Exponent!),
                        } },
                    }),
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            });
        }
    }
}
