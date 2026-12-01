using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Memory;
using Personalaffe.Domain.Search;

namespace Personalaffe.Application.Acts.Memory;

public sealed record MemoryDraft(string? Key, string? Title, string? Body, string[]? Tags = null, string[]? Sources = null);

public sealed record MemoryRecord(Guid Id, string Key, string Title, string Body, string[] Tags, string[] Sources,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    internal static MemoryRecord Of(MemoryEntry entry) => new(entry.Id, entry.Key, entry.Title, entry.Body,
        entry.Tags, entry.Sources, entry.CreatedAt, entry.UpdatedAt);
}

public sealed record MemoryHit(Guid Id, string Key, string Title, string Snippet, DateTimeOffset UpdatedAt);
public sealed record MemoryResults(IReadOnlyList<MemoryHit> Items, bool HasMore);
public sealed record MemorySize(Guid Id, string Title, long ContentBytes);
public sealed record MemoryStats(long AllocatedBytes, long ActiveCount, long ActiveContentBytes,
    long TrashCount, long TrashContentBytes, IReadOnlyList<MemorySize> Largest);

public sealed class MemoryActs(ReachingAnApplication reaching, IMemoryStore store, RetentionSettings retention,
    TimeProvider clock)
{
    private const WorkspaceApplication App = WorkspaceApplication.LongTermMemory;

    public async Task<MemoryResults> SearchAsync(string? q, string? key, string? tag, int? limit, int? offset,
        CancellationToken ct)
    {
        await reaching.ToReadAsync(App, ct);
        if (limit is < 1 or > 100) throw Refusal.Validation("limit", "Use a limit between 1 and 100.");
        if (offset is < 0) throw Refusal.Validation("offset", "Use a nonnegative offset.");
        return await store.SearchAsync(q is null ? null : Needle.Of(q), key is null ? null : MemoryEntry.NormalizeKey(key),
            tag is null ? null : MemoryEntry.NormalizeTag(tag), limit ?? 20, offset ?? 0, ct);
    }

    public async Task<MemoryRecord> ReadAsync(Guid id, CancellationToken ct)
    {
        await reaching.ToReadAsync(App, ct);
        return MemoryRecord.Of(await LiveAsync(id, ct));
    }

    public async Task<(MemoryRecord Entry, bool Created)> CreateAsync(MemoryDraft draft, CancellationToken ct)
    {
        await reaching.ToWriteAsync(App, ct);
        var candidate = Materialize(draft);
        var (entry, created) = await store.CreateAsync(candidate, ct);
        if (entry.IsDeleted()) throw entry.Gone("The memory for this key", retention.Trash);
        if (!created && !entry.SameContent(candidate))
            throw Refusal.Conflict("This topic key already has different content. Read it before updating.");
        return (MemoryRecord.Of(entry), created);
    }

    public async Task<MemoryRecord> UpdateAsync(Guid id, MemoryDraft draft, ContentVersion held, CancellationToken ct)
    {
        await reaching.ToWriteAsync(App, ct);
        var entry = await LiveAsync(id, ct);
        entry.RequireVersion(held);
        entry.Revise(Materialize(draft), clock.GetUtcNow());
        await store.SaveAsync(ct);
        return MemoryRecord.Of(entry);
    }

    public async Task DeleteAsync(Guid id, ContentVersion held, CancellationToken ct)
    {
        var who = await reaching.ToWriteAsync(App, ct);
        var entry = await LiveAsync(id, ct);
        entry.RequireVersion(held);
        var now = clock.GetUtcNow();
        entry.Delete(who, now);
        entry.Touch(now);
        await store.SaveAsync(ct);
    }

    public async Task<MemoryStats> StatsAsync(CancellationToken ct)
    {
        await reaching.ToReadAsync(App, ct);
        return await store.StatsAsync(ct);
    }

    private MemoryEntry Materialize(MemoryDraft draft) => MemoryEntry.Create(draft.Key, draft.Title, draft.Body,
        draft.Tags, draft.Sources, clock.GetUtcNow());

    private async Task<MemoryEntry> LiveAsync(Guid id, CancellationToken ct)
    {
        var entry = await store.ByIdAsync(id, ct) ?? throw Refusal.NotFound("There is no memory with that ID.");
        return entry.IsDeleted() ? throw entry.Gone("The memory", retention.Trash) : entry;
    }
}
