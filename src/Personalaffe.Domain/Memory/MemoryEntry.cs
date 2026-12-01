using System.Text;

namespace Personalaffe.Domain.Memory;

/// <summary>A durable account of one topic, including the sources that support it.</summary>
public sealed class MemoryEntry : IRecoverable
{
    private MemoryEntry() { }

    public Guid Id { get; private init; }
    public string Key { get; private init; } = "";
    public string Title { get; private set; } = "";
    public string Body { get; private set; } = "";

    // A newline cannot occur in a tag. This form is directly indexable by full-text search.
    public string TagText { get; private set; } = "";
    public string[] Tags => TagText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    public string[] Sources { get; private set; } = [];
    public DateTimeOffset CreatedAt { get; private init; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public Actor? DeletedBy { get; set; }

    public static MemoryEntry Create(string? key, string? title, string? body, string[]? tags,
        string[]? sources, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Contains('\0'))
            throw Refusal.Validation("body", "Supply the text of the memory without null characters.");
        const int maxBytes = 64 * 1024;
        if (Encoding.UTF8.GetByteCount(body) > maxBytes)
            throw Refusal.TooLarge("A memory body exceeds 64 KiB of UTF-8 text.", maxBytes);

        var at = ContentVersion.Of(now).UpdatedAt;
        return new MemoryEntry
        {
            Id = Guid.NewGuid(), Key = NormalizeKey(key), Title = NormalizeTitle(title), Body = body,
            TagText = string.Join('\n', NormalizeList(tags, "tags", 32, 64, lower: true)),
            Sources = NormalizeList(sources, "sources", 64, 512, lower: false),
            CreatedAt = at, UpdatedAt = at,
        };
    }

    public static string NormalizeKey(string? value)
    {
        var key = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key) || key.Length > 200 ||
            key.Split('/').Any(part => part.Length == 0 || !char.IsLetterOrDigit(part[0]) ||
                !part.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')))
            throw Refusal.Validation("key", "Use a topic key of up to 200 characters, such as infrastructure/backup-retention.");
        return key;
    }

    public static string NormalizeTitle(string? title) => Line(title, "title", 200);

    public static string NormalizeTag(string? tag) => Line(tag, "tag", 64).ToLowerInvariant();

    private static string Line(string? value, string field, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > maxLength || text.Any(char.IsControl))
            throw Refusal.Validation(field, $"Use one line of 1 to {maxLength} characters.");
        return text;
    }

    private static string[] NormalizeList(string[]? values, string field, int maxCount, int maxLength, bool lower)
    {
        if (values is null) return [];
        if (values.Length > maxCount)
            throw Refusal.Validation(field, $"Supply up to {maxCount} values.");
        var lines = values.Select(value => Line(value, field, maxLength));
        if (lower) lines = lines.Select(line => line.ToLowerInvariant());
        return [.. lines.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    public bool SameContent(MemoryEntry other) =>
        Key == other.Key && Title == other.Title && Body == other.Body && TagText == other.TagText &&
        Sources.SequenceEqual(other.Sources, StringComparer.Ordinal);

    public void Revise(MemoryEntry draft, DateTimeOffset now)
    {
        if (Key != draft.Key) throw Refusal.Validation("key", "Keep the original topic key when updating a memory.");
        if (SameContent(draft)) return;
        Title = draft.Title;
        Body = draft.Body;
        TagText = draft.TagText;
        Sources = draft.Sources;
        Touch(now);
    }

    public void RestoreAs(string? title, DateTimeOffset now)
    {
        if (title is not null) Title = NormalizeTitle(title);
        this.Restore();
        Touch(now);
    }

    public void Touch(DateTimeOffset now)
    {
        var at = ContentVersion.Of(now).UpdatedAt;
        UpdatedAt = at > UpdatedAt ? at : UpdatedAt.AddMicroseconds(1);
    }

    public void RequireVersion(ContentVersion held)
    {
        var current = ContentVersion.Of(UpdatedAt);
        if (!current.Matches(held)) throw Refusal.Stale("The memory has changed. Read it again before writing.", current);
    }
}
