using Personalaffe.Application.Ports;
using Personalaffe.Domain;

namespace Personalaffe.Application.Acts.Scratchpad;

/// <summary>
/// What a Cleanup would destroy if it were confirmed now: every unpinned entry
/// last changed at or before <see cref="ChangedBefore"/>, and how many there are.
/// </summary>
/// <remarks>
/// The moment travels back with the confirmation, so the Cleanup removes what
/// the owner was shown and nothing that only became old enough while the
/// dialog was open.
/// </remarks>
public sealed record TheCleanup(DateTimeOffset ChangedBefore, int Count);

/// <summary>
/// Tells the owner what a Cleanup would destroy, before they confirm it.
/// </summary>
/// <remarks>
/// The owner's alone, as the Cleanup itself is: an agent that cannot clean up
/// has no reason to ask how many a Cleanup would take.
/// </remarks>
public sealed class ReadTheCleanup(
    ICallerIdentity caller,
    ReachingAnApplication reaching,
    IScratchpadEntries entries,
    TimeProvider clock)
{
    public async Task<TheCleanup> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Caller.RequireOwner("clean up the Scratchpad");
        await reaching.ToWriteAsync(WorkspaceApplication.Scratchpad, cancellationToken);

        var changedBefore = clock.GetUtcNow() - CleanUpTheScratchpad.Age;

        return new TheCleanup(
            changedBefore, await entries.CountUnchangedSinceAsync(changedBefore, cancellationToken));
    }
}

/// <summary>
/// Destroys every unpinned entry that nobody has changed for
/// <see cref="Age"/>, and says how many.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Nothing in the Scratchpad goes unless somebody asks.</strong> There
/// is no sweep and no retention: an entry stays until it is deleted or a
/// Cleanup takes it, and a pinned entry stays through every Cleanup.
/// </para>
/// <para>
/// <strong>The owner's alone</strong>, as emptying the Trash is. One entry can
/// be deleted with write access; everything old at once cannot.
/// </para>
/// <para>
/// <strong>It takes the moment the owner was shown</strong>
/// (<see cref="ReadTheCleanup"/>) rather than working one out, so the count in
/// the confirmation is the most it can remove. A moment younger than
/// <see cref="Age"/> is refused: the Cleanup reaches what is old and never
/// anything newer.
/// </para>
/// </remarks>
public sealed class CleanUpTheScratchpad(
    ICallerIdentity caller,
    ReachingAnApplication reaching,
    IScratchpadEntries entries,
    TimeProvider clock)
{
    /// <summary>How long an entry has to have gone unchanged for a Cleanup to take it.</summary>
    public static readonly TimeSpan Age = TimeSpan.FromDays(30);

    public async Task<int> ExecuteAsync(DateTimeOffset? changedBefore, CancellationToken cancellationToken)
    {
        // Who may ask is decided before what was asked is looked at, so a
        // caller who may not clean up learns nothing from a malformed request.
        caller.Caller.RequireOwner("clean up the Scratchpad");
        await reaching.ToWriteAsync(WorkspaceApplication.Scratchpad, cancellationToken);

        if (changedBefore is null)
        {
            throw Refusal.Validation(
                "changed_before", "A Cleanup is confirmed with the changed_before its preview answered.");
        }

        if (changedBefore > clock.GetUtcNow() - Age)
        {
            throw Refusal.Validation(
                "changed_before",
                $"A Cleanup takes entries nobody has changed for {Age.TotalDays:0} days, and this "
                + "moment is more recent than that. Ask for the Cleanup again and confirm what it says.");
        }

        return await entries.RemoveUnchangedSinceAsync(changedBefore.Value, cancellationToken);
    }
}
