namespace Personalaffe.Domain.Chat;

/// <summary>
/// One thread of the owner's private chat with the assistant
/// (<c>CONTEXT.md</c>, Conversation).
/// </summary>
/// <remarks>
/// <para>
/// A conversation is the owner's alone. The assistant answers in it and acts
/// in the workspace through its own agent access, but it never reads or lists
/// conversations itself, and no agent token reaches them.
/// </para>
/// <para>
/// It is not lasting content in the sense of PERSONAL-E3: deleting one removes
/// it and its messages at once, the way a Scratchpad entry goes, and nothing of
/// it is put in the Trash.
/// </para>
/// </remarks>
public sealed class Conversation
{
    public const int TitleMaxLength = 200;

    /// <summary>What a conversation is called until its first message names it.</summary>
    public const string Untitled = "New conversation";

    /// <summary>How much of the first message becomes the title.</summary>
    public const int DerivedTitleLength = 60;

    private Conversation()
    {
        // EF Core materializes through this; everything else goes through Start.
    }

    private Conversation(string title, bool named, DateTimeOffset at)
    {
        Id = Guid.CreateVersion7(at);
        Title = title;
        Named = named;
        CreatedAt = at;
        UpdatedAt = at;
    }

    public Guid Id { get; private init; }

    public string Title { get; private set; } = null!;

    /// <summary>
    /// Whether the owner gave the title. An unnamed conversation takes its title
    /// from its first message, and a name the owner chose is never overwritten.
    /// </summary>
    public bool Named { get; private set; }

    public DateTimeOffset CreatedAt { get; private init; }

    /// <summary>When something was last said in it, or it was renamed.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <exception cref="Refusal">The title is over its limit.</exception>
    public static Conversation Start(string? title, DateTimeOffset at)
    {
        var chosen = (title ?? string.Empty).Trim();

        return chosen.Length == 0
            ? new Conversation(Untitled, named: false, at)
            : new Conversation(Normalize(chosen), named: true, at);
    }

    /// <exception cref="Refusal">The title is missing or over its limit.</exception>
    public void Rename(string? title, DateTimeOffset at)
    {
        var chosen = (title ?? string.Empty).Trim();
        if (chosen.Length == 0)
        {
            throw Refusal.Validation("title", "A conversation needs a title.");
        }

        Title = Normalize(chosen);
        Named = true;
        UpdatedAt = at;
    }

    /// <summary>Something was said in it.</summary>
    public void Said(string firstWords, DateTimeOffset at)
    {
        if (!Named)
        {
            var line = string.Join(' ', (firstWords ?? string.Empty)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length > 0)
            {
                Title = line.Length <= DerivedTitleLength ? line : line[..(DerivedTitleLength - 1)].TrimEnd() + "…";
                Named = true;
            }
        }

        UpdatedAt = at;
    }

    private static string Normalize(string title) =>
        title.Length <= TitleMaxLength
            ? title
            : throw Refusal.Validation("title", $"A title is at most {TitleMaxLength} characters.");
}
