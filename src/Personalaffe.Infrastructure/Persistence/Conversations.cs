using Microsoft.EntityFrameworkCore;
using Personalaffe.Application.Ports;
using Personalaffe.Domain.Chat;

namespace Personalaffe.Infrastructure.Persistence;

/// <summary>The owner's conversations (<see cref="IConversations"/>).</summary>
public sealed class Conversations(PersonalaffeDbContext context) : IConversations
{
    public async Task<IReadOnlyList<Conversation>> ListAsync(CancellationToken cancellationToken) =>
        await context.Conversations.AsNoTracking()
            .OrderByDescending(conversation => conversation.UpdatedAt)
            .ToListAsync(cancellationToken);

    public Task<Conversation?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.Conversations.FirstOrDefaultAsync(conversation => conversation.Id == id, cancellationToken);

    public async Task<IReadOnlyList<ChatMessage>> MessagesAsync(
        Guid conversationId, CancellationToken cancellationToken) =>
        await context.ChatMessages.AsNoTracking()
            .Where(message => message.ConversationId == conversationId)
            .OrderBy(message => message.Position)
            .ToListAsync(cancellationToken);

    public Task AddAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        context.Conversations.Add(conversation);
        return Task.CompletedTask;
    }

    public Task AppendAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken)
    {
        context.ChatMessages.AddRange(messages);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        // The messages go with it, by the cascade on their foreign key.
        context.Conversations.Remove(conversation);
        return Task.CompletedTask;
    }

    public Task SaveAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);

    public Task<ChatAssistant?> AssistantAsync(CancellationToken cancellationToken) =>
        context.ChatAssistant.FirstOrDefaultAsync(assistant => assistant.Id == ChatAssistant.TheOne, cancellationToken);

    public Task AddAsync(ChatAssistant assistant, CancellationToken cancellationToken)
    {
        context.ChatAssistant.Add(assistant);
        return Task.CompletedTask;
    }
}
