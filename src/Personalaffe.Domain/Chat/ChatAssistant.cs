namespace Personalaffe.Domain.Chat;

/// <summary>
/// Which agent access the chat's assistant acts as (<c>CONTEXT.md</c>, Assistant).
/// </summary>
/// <remarks>
/// <para>
/// The assistant is an agent acting on the owner's behalf, so it is one: an
/// ordinary agent access, listed beside the others, with one answer per
/// application that the owner changes in the same place as everyone else's,
/// and revoked the same way. What this row adds is only which of them it is.
/// </para>
/// <para>
/// Its token is never shown to anybody and never used. The chat runs the
/// workspace tools inside the instance with the access itself as the caller,
/// so there is no secret to leak, and what the assistant did is attributed to
/// the access by name, in the Trash and wherever else an actor is recorded.
/// </para>
/// <para>
/// There is at most one row. Connecting again after the access was revoked
/// replaces it; the revoked access stays on the owner's list with the name it
/// acted under.
/// </para>
/// </remarks>
public sealed class ChatAssistant
{
    /// <summary>The key of the one row.</summary>
    public const short TheOne = 1;

    /// <summary>What the access is called when it is made.</summary>
    public const string DefaultName = "Chat assistant";

    /// <summary>
    /// What a newly connected assistant may do: read and write where the owner
    /// most often asks it to put something down, and only read the rest.
    /// </summary>
    public static Permissions DefaultPermissions { get; } = new(
        Scratchpad: Permission.ReadWrite,
        Knowledge: Permission.ReadWrite,
        Tasks: Permission.ReadWrite,
        Files: Permission.Read,
        Bookmarks: Permission.Read,
        LongTermMemory: Permission.ReadWrite);

    private ChatAssistant()
    {
        // EF Core materializes through this.
    }

    public short Id { get; private init; }

    public Guid AgentAccessId { get; private set; }

    public DateTimeOffset ConnectedAt { get; private set; }

    public static ChatAssistant Connect(Guid agentAccessId, DateTimeOffset at) =>
        new() { Id = TheOne, AgentAccessId = agentAccessId, ConnectedAt = at };

    public void Reconnect(Guid agentAccessId, DateTimeOffset at)
    {
        AgentAccessId = agentAccessId;
        ConnectedAt = at;
    }
}
