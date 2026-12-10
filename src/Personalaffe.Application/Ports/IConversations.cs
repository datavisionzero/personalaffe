using Personalaffe.Domain.Chat;

namespace Personalaffe.Application.Ports;

/// <summary>The owner's conversations with the assistant, and what was said in them.</summary>
public interface IConversations
{
    /// <summary>All of them, the most recently active first.</summary>
    Task<IReadOnlyList<Conversation>> ListAsync(CancellationToken cancellationToken);

    Task<Conversation?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Everything said in one, in order.</summary>
    Task<IReadOnlyList<ChatMessage>> MessagesAsync(Guid conversationId, CancellationToken cancellationToken);

    Task AddAsync(Conversation conversation, CancellationToken cancellationToken);

    /// <summary>Messages that follow the ones already stored, saved with everything else pending.</summary>
    Task AppendAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken);

    /// <summary>Removes it and its messages, for good.</summary>
    Task RemoveAsync(Conversation conversation, CancellationToken cancellationToken);

    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>Which agent access the assistant acts as, if it was ever connected.</summary>
    Task<ChatAssistant?> AssistantAsync(CancellationToken cancellationToken);

    Task AddAsync(ChatAssistant assistant, CancellationToken cancellationToken);
}
