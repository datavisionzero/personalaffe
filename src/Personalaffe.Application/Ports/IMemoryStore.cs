using Personalaffe.Application.Acts.Memory;
using Personalaffe.Domain.Memory;
using Personalaffe.Domain.Search;

namespace Personalaffe.Application.Ports;

public interface IMemoryStore
{
    Task<MemoryEntry?> ByIdAsync(Guid id, CancellationToken ct);
    Task<(MemoryEntry Entry, bool Created)> CreateAsync(MemoryEntry draft, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
    Task<MemoryResults> SearchAsync(Needle? needle, string? key, string? tag, int limit, int offset, CancellationToken ct);
    Task<MemoryStats> StatsAsync(CancellationToken ct);
}
