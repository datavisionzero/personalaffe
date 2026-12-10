using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Personalaffe.Domain;
using Personalaffe.Domain.Chat;

namespace Personalaffe.Infrastructure.Persistence.Configurations;

/// <summary>
/// The owner's conversations. No <c>deleted_at</c>: a conversation is removed
/// for good, and it is never in the Trash (<c>docs/chat.md</c>).
/// </summary>
public sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> builder)
    {
        builder.ToTable("chat_conversations");
        builder.HasKey(conversation => conversation.Id).HasName("pk_chat_conversations");
        builder.Property(conversation => conversation.Id).HasColumnName("id");
        builder.Property(conversation => conversation.Title).HasColumnName("title")
            .HasMaxLength(Conversation.TitleMaxLength).IsRequired();
        builder.Property(conversation => conversation.Named).HasColumnName("named").IsRequired();
        builder.Property(conversation => conversation.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(conversation => conversation.UpdatedAt).HasColumnName("updated_at").IsRequired();

        // The list reads the most recently active first.
        builder.HasIndex(conversation => conversation.UpdatedAt)
            .HasDatabaseName("ix_chat_conversations_updated_at");
    }
}

/// <summary>
/// What was said in them, in order. Tool calls are one <c>jsonb</c> column on
/// the assistant's message rather than a table: they are only ever read with it,
/// and only ever sent back to the model whole.
/// </summary>
public sealed class ChatMessageConfiguration : IEntityTypeConfiguration<ChatMessage>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Configure(EntityTypeBuilder<ChatMessage> builder)
    {
        builder.ToTable("chat_messages", table =>
            table.HasCheckConstraint("ck_chat_messages_role", "role in ('user', 'assistant', 'tool')"));
        builder.HasKey(message => message.Id).HasName("pk_chat_messages");
        builder.Property(message => message.Id).HasColumnName("id");
        builder.Property(message => message.ConversationId).HasColumnName("conversation_id").IsRequired();
        builder.Property(message => message.Position).HasColumnName("position").IsRequired();
        builder.Property(message => message.Role).HasColumnName("role")
            .HasConversion(new SnakeCaseEnumConverter<ChatRole>()).IsRequired();
        builder.Property(message => message.Content).HasColumnName("content").HasColumnType("text");
        builder.Property(message => message.ToolCalls).HasColumnName("tool_calls").HasColumnType("jsonb")
            .HasConversion(
                calls => JsonSerializer.Serialize(calls, Json),
                text => JsonSerializer.Deserialize<List<ChatToolCall>>(text, Json) ?? new List<ChatToolCall>(),
                new ValueComparer<IReadOnlyList<ChatToolCall>>(
                    (left, right) => left!.SequenceEqual(right!),
                    calls => calls.Aggregate(0, (hash, call) => HashCode.Combine(hash, call.GetHashCode())),
                    calls => calls.ToList()))
            .IsRequired();
        builder.Property(message => message.ToolCallId).HasColumnName("tool_call_id").HasMaxLength(200);
        builder.Property(message => message.ToolName).HasColumnName("tool_name").HasMaxLength(200);
        builder.Property(message => message.Failed).HasColumnName("failed").IsRequired();
        builder.Property(message => message.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasOne<Conversation>().WithMany().HasForeignKey(message => message.ConversationId)
            .HasConstraintName("fk_chat_messages_conversation").OnDelete(DeleteBehavior.Cascade);

        // One place per position: two turns racing in one conversation fail
        // rather than interleave.
        builder.HasIndex(message => new { message.ConversationId, message.Position }).IsUnique()
            .HasDatabaseName("ux_chat_messages_position");
    }
}

/// <summary>Which agent access the assistant acts as: at most one row.</summary>
public sealed class ChatAssistantConfiguration : IEntityTypeConfiguration<ChatAssistant>
{
    public void Configure(EntityTypeBuilder<ChatAssistant> builder)
    {
        builder.ToTable("chat_assistant", table =>
            table.HasCheckConstraint("ck_chat_assistant_one", $"id = {ChatAssistant.TheOne}"));
        builder.HasKey(assistant => assistant.Id).HasName("pk_chat_assistant");
        builder.Property(assistant => assistant.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(assistant => assistant.AgentAccessId).HasColumnName("agent_access_id").IsRequired();
        builder.Property(assistant => assistant.ConnectedAt).HasColumnName("connected_at").IsRequired();

        builder.HasOne<AgentAccess>().WithMany().HasForeignKey(assistant => assistant.AgentAccessId)
            .HasConstraintName("fk_chat_assistant_agent_access").OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(assistant => assistant.AgentAccessId).HasDatabaseName("ix_chat_assistant_agent_access_id");
    }
}
