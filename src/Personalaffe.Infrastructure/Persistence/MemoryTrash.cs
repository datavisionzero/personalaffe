using Microsoft.EntityFrameworkCore;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Memory;

namespace Personalaffe.Infrastructure.Persistence;

public sealed class MemoryTrash(PersonalaffeDbContext db, RetentionSettings retention, TimeProvider clock) : ITrash
{
    public WorkspaceApplication Application => WorkspaceApplication.LongTermMemory;

    private IQueryable<MemoryEntry> Deleted => db.Memories.IgnoreQueryFilters().Where(e => e.DeletedAt != null);

    public async Task<IReadOnlyList<TrashEntry>> ListAsync(int limit, CancellationToken ct)
    {
        var rows = await Deleted.AsNoTracking().OrderByDescending(e => e.DeletedAt).ThenBy(e => e.Id).Take(limit)
            .Select(e => new { e.Id, e.Title, e.DeletedAt, e.DeletedBy, e.UpdatedAt }).ToListAsync(ct);
        return [.. rows.Select(e => new TrashEntry(Application, e.Id, e.Title, null, e.DeletedAt!.Value,
            e.DeletedBy!, e.DeletedAt.Value + retention.Trash, e.UpdatedAt))];
    }

    public async Task<RestoredTo?> RestoreAsync(Guid id, ContentVersion held, string? restoreAs, CancellationToken ct)
    {
        var entry = await Deleted.SingleOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null) return null;
        entry.RequireVersion(held);
        entry.RestoreAs(restoreAs, clock.GetUtcNow());
        await GuardedSave.SaveAsync(db, "The memory", ct);
        return new RestoredTo(Application, id, entry.Title, null, false);
    }

    public async Task<bool> RemoveAsync(Guid id, ContentVersion held, CancellationToken ct)
    {
        var entry = await Deleted.SingleOrDefaultAsync(e => e.Id == id, ct);
        if (entry is null) return false;
        entry.RequireVersion(held);
        db.Memories.Remove(entry);
        await GuardedSave.SaveAsync(db, "The memory", ct);
        return true;
    }

    public Task<int> EmptyAsync(CancellationToken ct) => Deleted.ExecuteDeleteAsync(ct);

    public Task<int> PurgeAsync(DateTimeOffset expiredBefore, CancellationToken ct) =>
        Deleted.Where(e => e.DeletedAt <= expiredBefore).ExecuteDeleteAsync(ct);
}
