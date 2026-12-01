using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Personalaffe.Domain.Memory;

namespace Personalaffe.Infrastructure.Persistence.Configurations;

public sealed class MemoryConfiguration : IEntityTypeConfiguration<MemoryEntry>
{
    public void Configure(EntityTypeBuilder<MemoryEntry> builder)
    {
        builder.ToTable("memory_entries");
        builder.HasKey(e => e.Id).HasName("pk_memory_entries");
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.Key).HasColumnName("topic_key").HasMaxLength(200);
        // Keep the key reserved in Trash so restoring a memory always preserves its identity.
        builder.HasIndex(e => e.Key).IsUnique().HasDatabaseName("ux_memory_entries_key");
        builder.Property(e => e.Title).HasColumnName("title").HasMaxLength(200);
        builder.Property(e => e.Body).HasColumnName("body");
        builder.Property(e => e.TagText).HasColumnName("tag_text");
        builder.Ignore(e => e.Tags);
        builder.Property(e => e.Sources).HasColumnName("sources").HasColumnType("text[]");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsConcurrencyToken();
        builder.IsRecoverable();
        builder.IsSearchable("memory_entries", $"{SearchIndex.Called("topic_key")} || {SearchIndex.Called("title")} || {SearchIndex.Called("tag_text")} || {SearchIndex.Says("body")}");
    }
}
