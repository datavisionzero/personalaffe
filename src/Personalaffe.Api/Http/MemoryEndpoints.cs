using Personalaffe.Application.Acts.Memory;
using Personalaffe.Domain;

namespace Personalaffe.Api.Http;

public static class MemoryEndpoints
{
    private const string Collection = "/memory";
    private const string Entry = Collection + "/{id:guid}";

    public static IEndpointRouteBuilder MapMemory(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Collection, async (string? q, string? key, string? tag, int? limit, int? offset,
            MemoryActs act, CancellationToken token) =>
            Results.Ok(await act.SearchAsync(q, key, tag, limit, offset, token)))
            .WithName("SearchMemories")
            .WithSummary("Find Long Term Memory entries by words, exact topic key or tag. Read a hit by ID for its full text.")
            .MemoryAccess().Produces<MemoryResults>()
            .ProducesProblem(StatusCodes.Status400BadRequest);

        endpoints.MapGet(Collection + "/stats", async (MemoryActs act, CancellationToken token) =>
            Results.Ok(await act.StatsAsync(token)))
            .WithName("ReadMemoryStats")
            .WithSummary("Read Long Term Memory storage usage, active and deleted text sizes and the largest active entries.")
            .MemoryAccess().Produces<MemoryStats>();

        endpoints.MapGet(Entry, async (Guid id, HttpResponse response, MemoryActs act, CancellationToken token) =>
        {
            var entry = await act.ReadAsync(id, token);
            EntityTags.Write(response, ContentVersion.Of(entry.UpdatedAt));
            return Results.Ok(entry);
        }).WithName("ReadMemory")
            .WithSummary("Read a Long Term Memory entry including its body, tags, sources and version.")
            .MemoryAccess().Produces<MemoryRecord>().ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapPost(Collection, async (MemoryDraft body, HttpResponse response, MemoryActs act, CancellationToken token) =>
        {
            var (entry, created) = await act.CreateAsync(body, token);
            EntityTags.Write(response, ContentVersion.Of(entry.UpdatedAt));
            return created ? Results.Created($"{Routes.Api}{Collection}/{entry.Id}", entry) : Results.Ok(entry);
        }).WithName("CreateMemory")
            .WithSummary("Store a Long Term Memory entry under a stable key. Replaying the same record returns the existing entry.")
            .MemoryAccess().Produces<MemoryRecord>(StatusCodes.Status201Created).Produces<MemoryRecord>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        endpoints.MapPut(Entry, async (Guid id, MemoryDraft body, HttpRequest request, HttpResponse response,
            MemoryActs act, CancellationToken token) =>
        {
            var entry = await act.UpdateAsync(id, body, EntityTags.Required(request), token);
            EntityTags.Write(response, ContentVersion.Of(entry.UpdatedAt));
            return Results.Ok(entry);
        }).WithName("UpdateMemory")
            .WithSummary("Replace a Long Term Memory entry using the version read.")
            .MemoryAccess().Guarded().Produces<MemoryRecord>()
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status400BadRequest);

        endpoints.MapDelete(Entry, async (Guid id, HttpRequest request, MemoryActs act, CancellationToken token) =>
        {
            await act.DeleteAsync(id, EntityTags.Required(request), token);
            return Results.NoContent();
        }).WithName("DeleteMemory")
            .WithSummary("Move a Long Term Memory entry to Trash using the version read.")
            .MemoryAccess().Guarded().Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        return endpoints;
    }

    private static RouteHandlerBuilder MemoryAccess(this RouteHandlerBuilder route) => route
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict);
}
