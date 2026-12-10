using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Chat;

namespace Personalaffe.Application.Acts.Chat;

/// <summary>Whether this instance has a chat, and as which agent access its assistant acts.</summary>
/// <param name="Available">Whether the operator configured a language model.</param>
/// <param name="Model">The model it talks to, when it does.</param>
/// <param name="Assistant">The assistant's agent access, revoked ones included, or nothing yet.</param>
public sealed record ChatStatus(bool Available, string? Model, GrantedAccess? Assistant);

public sealed record ConversationDraft(string? Title);

public sealed record ConversationSummary(Guid Id, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal static ConversationSummary Of(Conversation conversation) =>
        new(conversation.Id, conversation.Title, conversation.CreatedAt, conversation.UpdatedAt);
}

public sealed record ChatMessageRecord(
    Guid Id,
    ChatRole Role,
    string? Content,
    IReadOnlyList<ChatToolCall> ToolCalls,
    string? ToolCallId,
    string? ToolName,
    bool Failed,
    DateTimeOffset CreatedAt)
{
    public static ChatMessageRecord Of(ChatMessage message) => new(
        message.Id, message.Role, message.Content, message.ToolCalls, message.ToolCallId, message.ToolName,
        message.Failed, message.CreatedAt);
}

public sealed record ConversationRecord(
    Guid Id,
    string Title,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<ChatMessageRecord> Messages);

/// <summary>What the owner says next.</summary>
/// <param name="Content">The message.</param>
/// <param name="TimeZone">
/// The owner's IANA time zone, such as <c>Europe/Berlin</c>, so that "tomorrow"
/// means the owner's tomorrow. Unknown or absent is UTC.
/// </param>
public sealed record TurnDraft(string? Content, string? TimeZone = null);

/// <summary>
/// A turn that has begun: the owner's message is stored, and what follows is
/// the assistant's to answer.
/// </summary>
public sealed class Turn
{
    internal Turn(Conversation conversation, List<ChatMessage> messages, Caller assistant)
    {
        Conversation = conversation;
        Messages = messages;
        Assistant = assistant;
    }

    public Conversation Conversation { get; }

    /// <summary>Everything said so far, the owner's new message last.</summary>
    public List<ChatMessage> Messages { get; }

    /// <summary>The assistant's agent access, as a caller, with exactly what it was granted.</summary>
    public Caller Assistant { get; }

    public int NextPosition => Messages.Count;
}

/// <summary>
/// The owner's private chat with the assistant (<c>docs/chat.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// <strong>Every act here is the owner's.</strong> A conversation is where the
/// owner tells an agent what to do; an agent reading the owner's instructions to
/// other agents, or starting conversations of its own, is not something any
/// permission could sensibly grant, so none does.
/// </para>
/// <para>
/// What the assistant may do in the workspace is the other half, and it is not
/// decided here: the assistant is an agent access, and its permissions are
/// checked by every tool it calls, by the same acts that check any agent's.
/// </para>
/// </remarks>
public sealed class ChatActs(
    ICallerIdentity caller,
    IConversations conversations,
    IAgentAccessStore agents,
    IChatModel model,
    TimeProvider clock)
{
    private const string Act = "talk to the assistant";

    public async Task<ChatStatus> StatusAsync(CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        var access = await AssistantAccessAsync(ct);
        return new ChatStatus(
            model.Configured,
            model.Configured ? model.Model : null,
            access is null ? null : ListAgentAccess.Described(access));
    }

    /// <summary>
    /// Gives the assistant an agent access of its own, with
    /// <see cref="ChatAssistant.DefaultPermissions"/>.
    /// </summary>
    /// <exception cref="Refusal">
    /// <c>disabled</c>: there is no chat on this instance. <c>conflict</c>: the
    /// assistant is already connected and its access has not been revoked.
    /// </exception>
    public async Task<GrantedAccess> ConnectAsync(CancellationToken ct)
    {
        caller.Caller.RequireOwner("connect the assistant");
        RequireModel();

        var link = await conversations.AssistantAsync(ct);
        if (link is not null && await agents.FindAsync(link.AgentAccessId, ct) is { Revoked: false })
        {
            throw Refusal.Conflict(
                "The assistant is already connected. Change what it may do in Settings, under agent access.");
        }

        var name = ChatAssistant.DefaultName;
        for (var suffix = 2; await agents.NameIsTakenAsync(name, except: null, ct); suffix++)
        {
            name = $"{ChatAssistant.DefaultName} {suffix}";
        }

        // The secret is dropped here, on purpose: the assistant acts inside the
        // instance, and a token nobody holds is one nobody can lose.
        var now = clock.GetUtcNow();
        var (access, _) = AgentAccess.Grant(name, ChatAssistant.DefaultPermissions, now);
        await agents.AddAsync(access, ct);

        if (link is null)
        {
            await conversations.AddAsync(ChatAssistant.Connect(access.Id, now), ct);
        }
        else
        {
            link.Reconnect(access.Id, now);
        }

        await conversations.SaveAsync(ct);
        return ListAgentAccess.Described(access);
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        return [.. (await conversations.ListAsync(ct)).Select(ConversationSummary.Of)];
    }

    public async Task<ConversationSummary> StartAsync(ConversationDraft? draft, CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        var conversation = Conversation.Start(draft?.Title, clock.GetUtcNow());
        await conversations.AddAsync(conversation, ct);
        await conversations.SaveAsync(ct);
        return ConversationSummary.Of(conversation);
    }

    public async Task<ConversationRecord> ReadAsync(Guid id, CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        var conversation = await FindAsync(id, ct);
        var messages = await conversations.MessagesAsync(id, ct);
        return new ConversationRecord(
            conversation.Id, conversation.Title, conversation.CreatedAt, conversation.UpdatedAt,
            [.. messages.Select(ChatMessageRecord.Of)]);
    }

    public async Task<ConversationSummary> RenameAsync(Guid id, ConversationDraft? draft, CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        var conversation = await FindAsync(id, ct);
        conversation.Rename(draft?.Title, clock.GetUtcNow());
        await conversations.SaveAsync(ct);
        return ConversationSummary.Of(conversation);
    }

    /// <summary>Removes a conversation for good. Nothing of it goes to the Trash.</summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        await conversations.RemoveAsync(await FindAsync(id, ct), ct);
        await conversations.SaveAsync(ct);
    }

    /// <summary>
    /// Stores what the owner said and hands back everything the assistant needs
    /// to answer it.
    /// </summary>
    /// <exception cref="Refusal">
    /// <c>disabled</c>: no chat here. <c>not_found</c>: no such conversation.
    /// <c>conflict</c>: the assistant is not connected, or its access was revoked.
    /// <c>validation</c>: the message is empty or too long.
    /// </exception>
    public async Task<Turn> BeginAsync(Guid id, TurnDraft? draft, CancellationToken ct)
    {
        caller.Caller.RequireOwner(Act);
        RequireModel();
        var conversation = await FindAsync(id, ct);

        var access = await AssistantAccessAsync(ct);
        if (access is null || access.Revoked)
        {
            throw Refusal.Conflict(access is null
                ? "The assistant is not connected yet. Connect it before the first message."
                : $"The assistant's agent access `{access.Name}` was revoked. Connect the assistant again to continue.");
        }

        var messages = (await conversations.MessagesAsync(id, ct)).ToList();
        var now = clock.GetUtcNow();
        var said = ChatMessage.FromOwner(id, messages.Count, draft?.Content, now);
        conversation.Said(said.Content!, now);
        messages.Add(said);
        await conversations.AppendAsync([said], ct);
        await conversations.SaveAsync(ct);

        return new Turn(conversation, messages, Caller.Agent(access));
    }

    /// <summary>Stores what the assistant, or a tool it called, said in a turn.</summary>
    public async Task RecordAsync(Turn turn, ChatMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(turn);
        turn.Messages.Add(message);
        turn.Conversation.Said(string.Empty, message.CreatedAt);
        await conversations.AppendAsync([message], ct);
        await conversations.SaveAsync(ct);
    }

    private void RequireModel()
    {
        if (!model.Configured)
        {
            throw new Refusal(
                RefusalCode.Disabled,
                "This instance has no chat. The operator enables it by setting "
                + $"{ChatSettings.TokenVariable} (docs/chat.md).");
        }
    }

    private async Task<Conversation> FindAsync(Guid id, CancellationToken ct) =>
        await conversations.FindAsync(id, ct) ?? throw Refusal.NotFound("There is no conversation at that address.");

    private async Task<AgentAccess?> AssistantAccessAsync(CancellationToken ct) =>
        await conversations.AssistantAsync(ct) is { } link ? await agents.FindAsync(link.AgentAccessId, ct) : null;
}
