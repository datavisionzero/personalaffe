using Personalaffe.Domain.Scratchpad;

namespace Personalaffe.Application.Ports;

/// <summary>
/// Where Scratchpad entries are kept (<see cref="ScratchpadEntry"/>).
/// </summary>
/// <remarks>
/// <para>
/// One port for one store, and no Trash beside it. This is the application that
/// destroys what it deletes, so there is no <c>RestoreAsync</c> to leave
/// unimplemented and no <c>ITrash</c> to register — the absence is the design
/// and is asserted by a test.
/// </para>
/// <para>
/// Nothing here takes a caller. Permission and the application switch are
/// settled by the acts, once, through <c>ReachingAnApplication</c>, so that a
/// store cannot come to its own conclusion about what read access means.
/// </para>
/// </remarks>
public interface IScratchpadEntries
{
    /// <summary>
    /// The entries, newest capture first, at most <paramref name="limit"/> of
    /// them.
    /// </summary>
    Task<IReadOnlyList<ScratchpadEntry>> ListAsync(int limit, CancellationToken cancellationToken);

    /// <summary>One of them, or nothing at that id.</summary>
    Task<ScratchpadEntry?> FindAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Puts a new one down.</summary>
    Task AddAsync(ScratchpadEntry entry, CancellationToken cancellationToken);

    /// <summary>
    /// Stores the change an act has already made to a tracked entry, refusing as
    /// <c>stale</c> if the row moved underneath it.
    /// </summary>
    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>Destroys one for good. There is no way back from this.</summary>
    Task RemoveAsync(ScratchpadEntry entry, CancellationToken cancellationToken);

    /// <summary>
    /// How many unpinned entries were last changed at or before
    /// <paramref name="changedBefore"/> — what a Cleanup up to that moment would
    /// destroy.
    /// </summary>
    Task<int> CountUnchangedSinceAsync(DateTimeOffset changedBefore, CancellationToken cancellationToken);

    /// <summary>
    /// Destroys every unpinned entry last changed at or before
    /// <paramref name="changedBefore"/>, and says how many. There is no way back
    /// from this.
    /// </summary>
    /// <remarks>
    /// Nothing calls this on its own: the instance never destroys an entry
    /// unless somebody asked it to (<c>CleanUpTheScratchpad</c>).
    /// </remarks>
    Task<int> RemoveUnchangedSinceAsync(DateTimeOffset changedBefore, CancellationToken cancellationToken);
}
