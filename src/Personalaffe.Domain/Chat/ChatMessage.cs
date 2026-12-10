namespace Personalaffe.Domain.Chat;

/// <summary>Who said a message in a conversation.</summary>
public enum ChatRole
{
    /// <summary>The owner.</summary>
    User,

    /// <summary>The assistant: an answer, a request to use tools, or both.</summary>
    Assistant,

    /// <summary>What one tool call answered, as the assistant was shown it.</summary>
    Tool,
}

/// <summary>One tool call the assistant asked for, as the model spelled it.</summary>
/// <param name="Id">The model's id for the call, which the answer refers back to.</param>
/// <param name="Name">The workspace tool, in the MCP spelling.</param>
/// <param name="Arguments">The arguments as the JSON text the model wrote.</param>
public sealed record ChatToolCall(string Id, string Name, string Arguments);

/// <summary>
/// One message in a conversation, in the order it was said.
/// </summary>
/// <remarks>
/// Tool calls and their answers are kept with the rest, because the next turn
/// is only understood by the model with them: an assistant that read a page
/// three messages ago needs to have read it in what it is shown now.
/// </remarks>
public sealed class ChatMessage
{
    /// <summary>The most one message from the owner may say.</summary>
    public const int ContentMaxLength = 32_000;

    private ChatMessage()
    {
        // EF Core materializes through this.
    }

    private ChatMessage(Guid conversationId, int position, ChatRole role, DateTimeOffset at)
    {
        Id = Guid.CreateVersion7(at);
        ConversationId = conversationId;
        Position = position;
        Role = role;
        CreatedAt = at;
    }

    public Guid Id { get; private init; }

    public Guid ConversationId { get; private init; }

    /// <summary>Its place in the conversation, from zero, without gaps.</summary>
    public int Position { get; private init; }

    public ChatRole Role { get; private init; }

    /// <summary>What was said. Null for an assistant message that only calls tools.</summary>
    public string? Content { get; private init; }

    /// <summary>The tools an assistant message asked for, in the order asked.</summary>
    public IReadOnlyList<ChatToolCall> ToolCalls { get; private init; } = [];

    /// <summary>On a tool message: which call it answers.</summary>
    public string? ToolCallId { get; private init; }

    /// <summary>On a tool message: which tool answered.</summary>
    public string? ToolName { get; private init; }

    /// <summary>On a tool message: whether the workspace refused or failed the call.</summary>
    public bool Failed { get; private init; }

    public DateTimeOffset CreatedAt { get; private init; }

    /// <exception cref="Refusal">The message is empty or over its limit.</exception>
    public static ChatMessage FromOwner(Guid conversationId, int position, string? content, DateTimeOffset at)
    {
        var said = (content ?? string.Empty).Trim();
        if (said.Length == 0)
        {
            throw Refusal.Validation("content", "Say something.");
        }

        if (said.Length > ContentMaxLength)
        {
            throw Refusal.Validation("content", $"A message is at most {ContentMaxLength} characters.");
        }

        return new ChatMessage(conversationId, position, ChatRole.User, at) { Content = said };
    }

    public static ChatMessage FromAssistant(
        Guid conversationId, int position, string? content, IReadOnlyList<ChatToolCall> toolCalls, DateTimeOffset at) =>
        new(conversationId, position, ChatRole.Assistant, at)
        {
            Content = string.IsNullOrEmpty(content) ? null : content,
            ToolCalls = toolCalls ?? [],
        };

    public static ChatMessage FromTool(
        Guid conversationId, int position, ChatToolCall call, string answer, bool failed, DateTimeOffset at) =>
        new(conversationId, position, ChatRole.Tool, at)
        {
            Content = answer,
            ToolCallId = (call ?? throw new ArgumentNullException(nameof(call))).Id,
            ToolName = call.Name,
            Failed = failed,
        };
}
