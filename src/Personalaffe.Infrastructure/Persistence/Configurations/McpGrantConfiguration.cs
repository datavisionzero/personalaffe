using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Personalaffe.Domain;

namespace Personalaffe.Infrastructure.Persistence;

internal sealed class McpGrantRow
{
    public Guid AgentId { get; set; }
    public AgentAccess Agent { get; set; } = null!;
    public required string ClientId { get; set; }
    public required string RedirectUri { get; set; }
    public required string Resource { get; set; }
    public required string Challenge { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class McpCredentialRow
{
    public required byte[] Digest { get; set; }
    public Guid AgentId { get; set; }
    public McpGrantRow Grant { get; set; } = null!;
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Consumed { get; set; }
}

internal sealed class McpClientRow
{
    public required string ClientId { get; set; }
    public required string ClientName { get; set; }
    public required string[] RedirectUris { get; set; }
    public required string AuthMethod { get; set; }
    public string? SecretHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public bool Approved { get; set; }

    internal McpRegisteredClient Describe() => new(ClientId, ClientName, RedirectUris, AuthMethod, SecretHash);
}

internal sealed class McpGrantConfiguration : IEntityTypeConfiguration<McpGrantRow>,
    IEntityTypeConfiguration<McpCredentialRow>, IEntityTypeConfiguration<McpClientRow>
{
    public void Configure(EntityTypeBuilder<McpGrantRow> b)
    {
        b.ToTable("mcp_grants");
        b.HasKey(g => g.AgentId);
        b.Property(g => g.AgentId).HasColumnName("agent_id").ValueGeneratedNever();
        b.HasOne(g => g.Agent).WithOne().HasForeignKey<McpGrantRow>(g => g.AgentId);
        b.Property(g => g.ClientId).HasColumnName("client_id");
        b.Property(g => g.RedirectUri).HasColumnName("redirect_uri");
        b.Property(g => g.Resource).HasColumnName("resource");
        b.Property(g => g.Challenge).HasColumnName("challenge");
        b.Property(g => g.ExpiresAt).HasColumnName("expires_at");
        b.HasIndex(g => g.ExpiresAt);
    }

    public void Configure(EntityTypeBuilder<McpCredentialRow> b)
    {
        b.ToTable("mcp_credentials");
        b.HasKey(c => c.Digest);
        b.Property(c => c.Digest).HasColumnName("digest");
        b.Property(c => c.AgentId).HasColumnName("agent_id");
        b.HasOne(c => c.Grant).WithMany().HasForeignKey(c => c.AgentId);
        b.Property(c => c.ExpiresAt).HasColumnName("expires_at");
        b.Property(c => c.Consumed).HasColumnName("consumed");
    }

    public void Configure(EntityTypeBuilder<McpClientRow> b)
    {
        b.ToTable("mcp_clients");
        b.HasKey(c => c.ClientId);
        b.Property(c => c.ClientId).HasColumnName("client_id");
        b.Property(c => c.ClientName).HasColumnName("client_name");
        b.Property(c => c.RedirectUris).HasColumnName("redirect_uris");
        b.Property(c => c.AuthMethod).HasColumnName("auth_method");
        b.Property(c => c.SecretHash).HasColumnName("secret_hash");
        b.Property(c => c.CreatedAt).HasColumnName("created_at");
        b.Property(c => c.Approved).HasColumnName("approved");
        b.HasIndex(c => c.CreatedAt).HasFilter("NOT approved");
    }
}
