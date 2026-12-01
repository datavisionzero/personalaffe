using Personalaffe.Application.Acts.Scratchpad;

namespace Personalaffe.Api.Http;

/// <summary>One Scratchpad entry.</summary>
public sealed record ScratchpadEntryResponse(
    Guid Id,
    string Text,
    bool Pinned,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public static ScratchpadEntryResponse Of(TheEntry entry) => new(
        entry.Id, entry.Text, entry.Pinned, entry.CreatedAt, entry.UpdatedAt);
}

/// <summary>
/// What a Cleanup would destroy if it were confirmed now.
/// </summary>
/// <param name="ChangedBefore">
/// Every unpinned entry last changed at or before this moment is in it. Send it
/// back unchanged to confirm.
/// </param>
/// <param name="Count">How many entries that is.</param>
public sealed record ScratchpadCleanupResponse(DateTimeOffset ChangedBefore, int Count);

/// <summary>A confirmed Cleanup: the moment the owner was shown.</summary>
public sealed record CleanUpScratchpadRequest(DateTimeOffset? ChangedBefore);

/// <summary>How many entries a Cleanup destroyed.</summary>
public sealed record ScratchpadCleanedUpResponse(int Removed);

/// <summary>What is in the Scratchpad, and whether the limit cut it short.</summary>
public sealed record ScratchpadResponse(IReadOnlyList<ScratchpadEntryResponse> Items, bool HasMore);

/// <summary>Text to capture and whether to protect it from Cleanup.</summary>
public sealed record CaptureEntryRequest(string? Text, bool Pinned = false);

/// <summary>
/// What an entry is being changed to — the text and the pin together.
/// </summary>
/// <remarks>
/// One shape for both, because a pin is a change to the entry and not an event
/// of its own. A second address carrying one boolean would be a second place the
/// guard has to be got right.
/// </remarks>
public sealed record RewriteEntryRequest(string? Text, bool Pinned = false);

/// <summary>
/// The Scratchpad (<c>docs/api.md</c>, The Scratchpad): temporary plain text,
/// captured in seconds and read on another device.
/// </summary>
/// <remarks>
/// <para>
/// Seven endpoints, and every act behind them opens with
/// <c>ReachingAnApplication</c>: access first, then the switch. Nothing in this
/// module decides either for itself, and how it reads here is how the three
/// applications after it are written.
/// </para>
/// <para>
/// <strong>The delete means it.</strong> The row is destroyed, so a second
/// delete is <c>not-found</c>, <c>GET /api/trash</c> never carries a Scratchpad
/// entry however many have been deleted, and <c>deleted</c> is a code this
/// application never answers.
/// </para>
/// </remarks>
public static class ScratchpadEndpoints
{
    private const string Entries = "/scratchpad/entries";

    private const string Cleanup = "/scratchpad/cleanup";

    public static IEndpointRouteBuilder MapScratchpad(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Entries, async (
                int? limit,
                ReadTheEntries act,
                CancellationToken cancellationToken) =>
            {
                var scratchpad = await act.ExecuteAsync(limit, cancellationToken);

                return Results.Ok(new ScratchpadResponse(
                    [.. scratchpad.Items.Select(ScratchpadEntryResponse.Of)], scratchpad.HasMore));
            })
            .WithName("ReadScratchpad")
            .WithSummary("What is in the Scratchpad, newest capture first.")
            .Produces<ScratchpadResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        endpoints.MapPost(Entries, async (
                CaptureEntryRequest body,
                HttpResponse response,
                CaptureAnEntry act,
                CancellationToken cancellationToken) =>
            {
                var entry = await act.ExecuteAsync(body.Text, body.Pinned, cancellationToken);

                // The version the capture produced, so that pinning or deleting
                // what was just written needs no read in between.
                EntityTags.Write(response, entry.Version);

                return Results.Created(
                    $"{Routes.Api}{Entries}/{entry.Id}", ScratchpadEntryResponse.Of(entry));
            })
            .WithName("CaptureEntry")
            .WithSummary("Put a piece of text down.")
            .Produces<ScratchpadEntryResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        endpoints.MapGet($"{Entries}/{{id:guid}}", async (
                Guid id,
                HttpResponse response,
                ReadAnEntry act,
                CancellationToken cancellationToken) =>
            {
                var entry = await act.ExecuteAsync(id, cancellationToken);

                EntityTags.Write(response, entry.Version);

                return Results.Ok(ScratchpadEntryResponse.Of(entry));
            })
            .WithName("ReadEntry")
            .WithSummary("One entry, and the version a write on it replaces.")
            .Produces<ScratchpadEntryResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        endpoints.MapPut($"{Entries}/{{id:guid}}", async (
                Guid id,
                RewriteEntryRequest body,
                HttpRequest request,
                HttpResponse response,
                RewriteAnEntry act,
                CancellationToken cancellationToken) =>
            {
                var entry = await act.ExecuteAsync(
                    id, body.Text, body.Pinned, EntityTags.Required(request), cancellationToken);

                EntityTags.Write(response, entry.Version);

                return Results.Ok(ScratchpadEntryResponse.Of(entry));
            })
            .WithName("RewriteEntry")
            .WithSummary("Change an entry's text, its pin, or both.")
            .Produces<ScratchpadEntryResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Guarded();

        endpoints.MapDelete($"{Entries}/{{id:guid}}", async (
                Guid id,
                HttpRequest request,
                DiscardAnEntry act,
                CancellationToken cancellationToken) =>
            {
                await act.ExecuteAsync(id, EntityTags.Required(request), cancellationToken);

                return Results.NoContent();
            })
            .WithName("DiscardEntry")
            .WithSummary("Destroy one entry. There is no way back from this.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .Guarded();

        endpoints.MapGet(Cleanup, async (
                ReadTheCleanup act,
                CancellationToken cancellationToken) =>
            {
                var cleanup = await act.ExecuteAsync(cancellationToken);

                return Results.Ok(new ScratchpadCleanupResponse(cleanup.ChangedBefore, cleanup.Count));
            })
            .WithName("ReadScratchpadCleanup")
            .WithSummary("How many unpinned entries a Cleanup would destroy now. The owner's alone.")
            .Produces<ScratchpadCleanupResponse>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        endpoints.MapPost(Cleanup, async (
                CleanUpScratchpadRequest body,
                CleanUpTheScratchpad act,
                CancellationToken cancellationToken) =>
            {
                var removed = await act.ExecuteAsync(body.ChangedBefore, cancellationToken);

                return Results.Ok(new ScratchpadCleanedUpResponse(removed));
            })
            .WithName("CleanUpScratchpad")
            .WithSummary(
                "Destroy every unpinned entry last changed at or before the moment a preview answered. "
                + "There is no way back from this. The owner's alone.")
            .Produces<ScratchpadCleanedUpResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }
}
