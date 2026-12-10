using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;

namespace Personalaffe.Infrastructure.Persistence;

/// <summary>A freshly issued pair, and the resource the grant behind it is for.</summary>
public sealed record McpTokens(string AccessToken, string RefreshToken, int ExpiresIn, string Resource);

public sealed record McpRegisteredClient(string ClientId, string ClientName, string[] RedirectUris, string AuthMethod, string? SecretHash);

/// <summary>
/// Persistent OAuth credentials for the two resources of the built-in issuer: the MCP endpoint
/// (<c>{origin}/mcp</c>) and the REST API (<c>{origin}/api</c>). The workspace agent owns the
/// application permissions.
/// </summary>
/// <remarks>
/// A grant is for exactly one resource, stored with it, and its tokens are accepted for that
/// resource only. An MCP grant ends a fixed thirty days after consent. An app grant for the API
/// slides: every redemption moves its end to <see cref="AppGrantSettings.Idle"/> after it.
/// </remarks>
public sealed class McpGrantStore(PersonalaffeDbContext db, TimeProvider clock, AppGrantSettings? apps = null)
{
    /// <summary>The path of the REST API resource, after the origin.</summary>
    public const string ApiPath = "/api";

    private const int AccessLifetimeSeconds = 3600;
    private const string CodePrefix = "pac_";
    private const string AccessPrefix = "pat_";
    private const string RefreshPrefix = "par_";
    private static readonly TimeSpan GrantLifetime = TimeSpan.FromDays(30);
    private readonly TimeSpan _appIdle = (apps ?? AppGrantSettings.Default).Idle;

    /// <summary>Whether a resource is the REST API rather than the MCP endpoint.</summary>
    /// <remarks>The origin has no path (<c>McpOAuthSettings</c>), so the suffix decides.</remarks>
    public static bool IsApi(string resource) => resource.EndsWith(ApiPath, StringComparison.Ordinal);

    public async Task<McpRegisteredClient?> RegisterClientAsync(
        string clientName, string[] redirectUris, string authMethod, string? secretHash, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Anonymous registration must stay bounded across all replicas. Only the
        // short registration transaction holds this lock.
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1852004129, 1)", ct);
        var now = clock.GetUtcNow();
        var cutoff = now.AddDays(-1);
        await db.Set<McpClientRow>().Where(c => !c.Approved && c.CreatedAt <= cutoff).ExecuteDeleteAsync(ct);
        if (await db.Set<McpClientRow>().CountAsync(c => !c.Approved, ct) >= 2048)
        {
            return null;
        }

        var client = new McpClientRow
        {
            ClientId = "mcp_" + Guid.NewGuid().ToString("N"), ClientName = clientName,
            RedirectUris = redirectUris, AuthMethod = authMethod, SecretHash = secretHash, CreatedAt = now,
        };
        db.Add(client);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return client.Describe();
    }

    public async Task<McpRegisteredClient?> FindClientAsync(string clientId, CancellationToken ct)
    {
        var cutoff = clock.GetUtcNow().AddDays(-1);
        var row = await db.Set<McpClientRow>().AsNoTracking()
            .SingleOrDefaultAsync(c => c.ClientId == clientId && (c.Approved || c.CreatedAt > cutoff), ct);
        return row?.Describe();
    }

    public async Task<string> IssueCodeAsync(string clientId, string redirectUri, string resource,
        string challenge, string agentName, Permissions permissions, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var labelLength = Math.Min(75, agentName.Length);
        if (labelLength > 0 && char.IsHighSurrogate(agentName[labelLength - 1]))
        {
            labelLength--;
        }
        var label = agentName[..labelLength];
        // A client can connect from multiple devices, each independently revocable.
        var app = IsApi(resource);
        var kind = app ? "App" : "MCP";
        var (agent, _) = AgentAccess.Grant($"{kind} {label} ({Convert.ToHexString(RandomNumberGenerator.GetBytes(6))})", permissions, now);
        var grant = new McpGrantRow
        {
            AgentId = agent.Id, Agent = agent, ClientId = clientId, RedirectUri = redirectUri,
            Resource = resource, Challenge = challenge, ExpiresAt = now + (app ? _appIdle : GrantLifetime),
        };
        db.Add(grant);
        var code = NewCredential(agent.Id, CodePrefix, now.AddMinutes(5));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Set<McpGrantRow>().Where(g => g.ExpiresAt <= now).ExecuteDeleteAsync(ct);
        await db.Set<McpClientRow>().Where(c => c.ClientId == clientId && !c.Approved)
            .ExecuteUpdateAsync(set => set.SetProperty(c => c.Approved, true), ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return code;
    }

    /// <param name="resource">The resource the client named, or <c>null</c> for the one the grant has.</param>
    public Task<McpTokens?> ExchangeCodeAsync(
        string code, string clientId, string redirectUri, string? resource, string verifier, CancellationToken ct)
    {
        if (!IsToken(code, CodePrefix) || verifier.Length is < 43 or > 128 ||
            !verifier.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '~'))
        {
            return Task.FromResult<McpTokens?>(null);
        }
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return RedeemAsync(code, clientId, resource, redirectUri, challenge, ct);
    }

    /// <param name="resource">The resource the client named, or <c>null</c> for the one the grant has.</param>
    public Task<McpTokens?> RefreshAsync(string refreshToken, string clientId, string? resource, CancellationToken ct) =>
        IsToken(refreshToken, RefreshPrefix)
            ? RedeemAsync(refreshToken, clientId, resource, null, null, ct)
            : Task.FromResult<McpTokens?>(null);

    private async Task<McpTokens?> RedeemAsync(string secret, string clientId, string? resource,
        string? redirect, string? challenge, CancellationToken ct)
    {
        var digest = TokenSecret.HashOf(secret);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var grant = await LockGrantAsync(digest, ct);
        if (grant is null || grant.ClientId != clientId || (resource is not null && grant.Resource != resource) ||
            (redirect is not null && (grant.RedirectUri != redirect || grant.Challenge != challenge)))
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var credentials = db.Set<McpCredentialRow>();
        var credential = await credentials.AsNoTracking().SingleOrDefaultAsync(c => c.Digest == digest, ct);
        if (credential is null || grant.ExpiresAt <= now || credential.ExpiresAt <= now ||
            !await db.AgentAccess.AnyAsync(a => a.Id == grant.AgentId && a.RevokedAt == null, ct))
        {
            return null;
        }
        if (credential.Consumed)
        {
            // Possession of an already-used code (with its verifier) or refresh
            // token compromises the family, including tokens from later rotations.
            await InvalidateAsync(grant.AgentId, now, ct);
            await tx.CommitAsync(ct);
            return null;
        }

        await credentials.Where(c => c.Digest == digest).ExecuteUpdateAsync(
            update => update.SetProperty(c => c.Consumed, true), ct);
        // Only refresh-token history is needed until the grant expires.
        await credentials.Where(c => c.AgentId == grant.AgentId && c.ExpiresAt <= now).ExecuteDeleteAsync(ct);

        var ends = grant.ExpiresAt;
        if (IsApi(grant.Resource))
        {
            // Sliding: an app that keeps using its sign-in keeps it. Rotation and
            // reuse detection are unchanged; only the end of the family moves.
            ends = now + _appIdle;
            await db.Set<McpGrantRow>().Where(g => g.AgentId == grant.AgentId)
                .ExecuteUpdateAsync(set => set.SetProperty(g => g.ExpiresAt, ends), ct);
        }

        var expiry = now.AddSeconds(AccessLifetimeSeconds);
        if (expiry > ends)
        {
            expiry = ends;
        }
        var access = NewCredential(grant.AgentId, AccessPrefix, expiry);
        var refresh = NewCredential(grant.AgentId, RefreshPrefix, ends);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new McpTokens(access, refresh, (int)(expiry - now).TotalSeconds, grant.Resource);
    }

    public async Task<Caller?> AuthenticateAsync(string accessToken, string resource, CancellationToken ct)
    {
        if (!IsToken(accessToken, AccessPrefix))
        {
            return null;
        }
        var digest = TokenSecret.HashOf(accessToken);
        var now = clock.GetUtcNow();
        var agent = await db.Set<McpCredentialRow>().AsNoTracking()
            .Where(c => c.Digest == digest && c.ExpiresAt > now && c.Grant.ExpiresAt > now &&
                        c.Grant.Resource == resource && c.Grant.Agent.RevokedAt == null)
            .Select(c => c.Grant.Agent).SingleOrDefaultAsync(ct);
        if (agent is null)
        {
            return null;
        }
        if (agent.Used(now))
        {
            var cutoff = now - AgentAccess.UseInterval;
            await db.AgentAccess.Where(a => a.Id == agent.Id && a.RevokedAt == null &&
                    (a.LastUsedAt == null || a.LastUsedAt <= cutoff))
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.LastUsedAt, now), ct);
        }
        return Caller.Agent(agent);
    }

    public async Task RevokeAsync(string token, string clientId, CancellationToken ct)
    {
        if (!IsToken(token, AccessPrefix) && !IsToken(token, RefreshPrefix))
        {
            return;
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var grant = await LockGrantAsync(TokenSecret.HashOf(token), ct);
        if (grant?.ClientId == clientId)
        {
            await InvalidateAsync(grant.AgentId, clock.GetUtcNow(), ct);
        }
        await tx.CommitAsync(ct);
    }

    // Every mutation of an issued family first locks the same grant row.
    // The following statement then sees the winning transaction's commit,
    // including the consumed bit and any credentials it issued.
    private Task<McpGrantRow?> LockGrantAsync(byte[] digest, CancellationToken ct) =>
        db.Set<McpGrantRow>().FromSql($"""
            SELECT g.* FROM mcp_grants g JOIN mcp_credentials c ON c.agent_id = g.agent_id
            WHERE c.digest = {digest} FOR UPDATE OF g
            """).AsNoTracking().SingleOrDefaultAsync(ct);

    private async Task InvalidateAsync(Guid agentId, DateTimeOffset now, CancellationToken ct)
    {
        await db.Set<McpGrantRow>().Where(g => g.AgentId == agentId).ExecuteDeleteAsync(ct);
        await db.AgentAccess.Where(a => a.Id == agentId && a.RevokedAt == null).ExecuteUpdateAsync(
            set => set.SetProperty(a => a.RevokedAt, now).SetProperty(a => a.UpdatedAt, now), ct);
    }

    private string NewCredential(Guid agentId, string prefix, DateTimeOffset expiry)
    {
        var secret = prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        db.Add(new McpCredentialRow { AgentId = agentId, Digest = TokenSecret.HashOf(secret), ExpiresAt = expiry });
        return secret;
    }

    private static bool IsToken(string token, string prefix) =>
        token.Length == prefix.Length + 43 && token.StartsWith(prefix, StringComparison.Ordinal);
}
