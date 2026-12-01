using System.Data;
using Microsoft.EntityFrameworkCore;
using Personalaffe.Application.Acts.Memory;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Memory;
using Personalaffe.Domain.Search;

namespace Personalaffe.Infrastructure.Persistence;

public sealed class MemoryStore(PersonalaffeDbContext db) : IMemoryStore
{
    public Task<MemoryEntry?> ByIdAsync(Guid id, CancellationToken ct) =>
        db.Memories.IgnoreQueryFilters().SingleOrDefaultAsync(entry => entry.Id == id, ct);

    public async Task<(MemoryEntry Entry, bool Created)> CreateAsync(MemoryEntry draft, CancellationToken ct)
    {
        // The unique key arbitrates concurrent captures even on different server replicas.
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO memory_entries (id, topic_key, title, body, tag_text, sources, created_at, updated_at)
            VALUES ({draft.Id}, {draft.Key}, {draft.Title}, {draft.Body}, {draft.TagText}, {draft.Sources}, {draft.CreatedAt}, {draft.UpdatedAt})
            ON CONFLICT (topic_key) DO NOTHING
            """, ct);
        if (inserted == 1) return (draft, true);

        var existing = await db.Memories.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Key == draft.Key, ct);
        return (existing ?? throw Refusal.Conflict("The competing memory was purged. Retry the capture."), false);
    }

    public Task SaveAsync(CancellationToken ct) => GuardedSave.SaveAsync(db, "The memory", ct);

    public async Task<MemoryResults> SearchAsync(Needle? needle, string? key, string? tag, int limit, int offset,
        CancellationToken ct)
    {
        var query = needle is null ? "" : Search.Query(needle);
        var rows = await db.Database.SqlQuery<MemoryHit>($"""
            SELECT id AS "Id", topic_key AS "Key", title AS "Title", updated_at AS "UpdatedAt",
                CASE WHEN q IS NULL THEN left(body, 200) ELSE
                  left(ts_headline('simple', body, q, 'StartSel="",StopSel="",MaxFragments=1,MaxWords=24,MinWords=8'), 300)
                END AS "Snippet"
            FROM memory_entries CROSS JOIN to_tsquery('simple', NULLIF({query}, '')) AS q
            WHERE deleted_at IS NULL AND (q IS NULL OR search_vector @@ q)
              AND (NULLIF({key ?? ""}, '') IS NULL OR topic_key = {key ?? ""})
              AND (NULLIF({tag ?? ""}, '') IS NULL OR {tag ?? ""} = ANY(string_to_array(tag_text, chr(10))))
            ORDER BY ts_rank(search_vector, q) DESC NULLS LAST, updated_at DESC, id
            LIMIT {limit + 1} OFFSET {offset}
            """).ToListAsync(ct);
        return new MemoryResults([.. rows.Take(limit)], rows.Count > limit);
    }

    public async Task<MemoryStats> StatsAsync(CancellationToken ct)
    {
        // The two content queries see the same entries if a capture or deletion races the dashboard.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var totals = await db.Database.SqlQuery<MemoryTotals>($"""
            SELECT pg_total_relation_size('memory_entries') AS "AllocatedBytes",
                count(*) FILTER (WHERE deleted_at IS NULL) AS "ActiveCount",
                coalesce(sum(octet_length(title) + octet_length(body)) FILTER (WHERE deleted_at IS NULL), 0) AS "ActiveContentBytes",
                count(*) FILTER (WHERE deleted_at IS NOT NULL) AS "TrashCount",
                coalesce(sum(octet_length(title) + octet_length(body)) FILTER (WHERE deleted_at IS NOT NULL), 0) AS "TrashContentBytes"
            FROM memory_entries
            """).SingleAsync(ct);
        var largest = await db.Database.SqlQuery<MemorySize>($"""
            SELECT id AS "Id", title AS "Title", (octet_length(title) + octet_length(body))::bigint AS "ContentBytes"
            FROM memory_entries WHERE deleted_at IS NULL
            ORDER BY "ContentBytes" DESC, id LIMIT 5
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(totals.AllocatedBytes, totals.ActiveCount, totals.ActiveContentBytes, totals.TrashCount,
            totals.TrashContentBytes, largest);
    }

    private sealed record MemoryTotals(long AllocatedBytes, long ActiveCount, long ActiveContentBytes,
        long TrashCount, long TrashContentBytes);
}
