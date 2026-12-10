using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Personalaffe.Api.Chat;
using Personalaffe.Application.Acts.Chat;
using Personalaffe.Domain;

namespace Personalaffe.Api.Http;

/// <summary>Whether this instance has a chat, and as which agent access its assistant acts.</summary>
public sealed record ChatStatusResponse(bool Available, string? Model, AgentResponse? Assistant)
{
    public static ChatStatusResponse Of(ChatStatus status) => new(
        status.Available, status.Model, status.Assistant is null ? null : AgentResponse.Of(status.Assistant));
}

/// <summary>
/// The owner's private chat with the assistant (<c>docs/chat.md</c>,
/// <c>docs/api.md</c>, The chat).
/// </summary>
/// <remarks>
/// <para>
/// Every operation here is the owner's alone: behind the owner policy, so that
/// no agent token reaches it and none of it can ever be bound as an MCP tool.
/// </para>
/// <para>
/// A turn answers as a stream of server-sent events rather than one document:
/// the owner's message is stored and echoed first, then the assistant's answer
/// arrives as it is written, with every message it stores — its own and the
/// answers of the tools it called — as one event each. A refusal before the
/// stream starts is an ordinary problem document.
/// </para>
/// </remarks>
public static class ChatEndpoints
{
    private const string Chat = "/chat";
    private const string Conversations = Chat + "/conversations";
    private const string Conversation = Conversations + "/{id:guid}";

    public static IEndpointRouteBuilder MapChat(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(Chat, async (ChatActs act, CancellationToken token) =>
                Results.Ok(ChatStatusResponse.Of(await act.StatusAsync(token))))
            .Owners()
            .WithName("ReadChat")
            .WithSummary("Whether this instance has a chat, which model it talks to, and the assistant's agent access.")
            .Produces<ChatStatusResponse>();

        endpoints.MapPost(Chat + "/assistant", async (ChatActs act, CancellationToken token) =>
                Results.Created($"{Routes.Api}{Chat}", AgentResponse.Of(await act.ConnectAsync(token))))
            .Owners()
            .WithName("ConnectAssistant")
            .WithSummary("Give the assistant an agent access of its own, with the default permissions.")
            .Produces<AgentResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status409Conflict);

        endpoints.MapGet(Conversations, async (ChatActs act, CancellationToken token) =>
                Results.Ok(await act.ListAsync(token)))
            .Owners()
            .WithName("ListConversations")
            .WithSummary("The conversations, the most recently active first.")
            .Produces<IReadOnlyList<ConversationSummary>>();

        endpoints.MapPost(Conversations, async (ConversationDraft? body, ChatActs act, CancellationToken token) =>
            {
                var started = await act.StartAsync(body, token);
                return Results.Created($"{Routes.Api}{Conversations}/{started.Id}", started);
            })
            .Owners()
            .WithName("StartConversation")
            .WithSummary("Start a conversation. Without a title it takes one from its first message.")
            .Produces<ConversationSummary>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        endpoints.MapGet(Conversation, async (Guid id, ChatActs act, CancellationToken token) =>
                Results.Ok(await act.ReadAsync(id, token)))
            .Owners()
            .WithName("ReadConversation")
            .WithSummary("One conversation and everything said in it, tool calls and their answers included.")
            .Produces<ConversationRecord>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapPatch(Conversation, async (Guid id, ConversationDraft body, ChatActs act, CancellationToken token) =>
                Results.Ok(await act.RenameAsync(id, body, token)))
            .Owners()
            .WithName("RenameConversation")
            .WithSummary("Rename a conversation.")
            .Produces<ConversationSummary>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapDelete(Conversation, async (Guid id, ChatActs act, CancellationToken token) =>
            {
                await act.DeleteAsync(id, token);
                return Results.NoContent();
            })
            .Owners()
            .WithName("DeleteConversation")
            .WithSummary("Delete a conversation and its messages for good. Nothing of it goes to the Trash.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapPost(Conversation + "/turns", SayAsync)
            .WithTags("personalaffe")
            .Owners()
            .WithName("Say")
            .WithSummary("Say something in a conversation. The answer streams as server-sent events, one ChatEvent each.")
            .Produces<ChatEvent>(StatusCodes.Status200OK, "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static async Task<IResult> SayAsync(
        Guid id,
        TurnDraft body,
        HttpContext http,
        ChatActs act,
        Assistant assistant,
        IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions> json,
        ILogger<Assistant> log,
        CancellationToken token)
    {
        using var claim = assistant.Claim(id);

        // Everything that can be refused is refused here, before the stream
        // starts, as the problem document every other operation answers with.
        var turn = await act.BeginAsync(id, body, token);

        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var options = json.Value.SerializerOptions;
        async Task Emit(ChatEvent happened)
        {
            var name = JsonNamingPolicy.SnakeCaseLower.ConvertName(happened.Type.ToString());
            await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(happened, options)}\n\n", token);
            await response.Body.FlushAsync(token);
        }

        try
        {
            await Emit(new ChatEvent(ChatEventType.Message, Message: ChatMessageRecord.Of(turn.Messages[^1])));
            await assistant.AnswerAsync(turn, act, Zone(body.TimeZone), Emit, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The owner went away. What was stored stays.
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            log.LogError(failure, "A chat turn failed after its stream had started.");
            try
            {
                await Emit(new ChatEvent(ChatEventType.Error,
                    Error: "The instance failed while answering. What was said so far is kept."));
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                // Nobody is listening any more.
            }
        }

        return Results.Empty;
    }

    private static TimeZoneInfo? Zone(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 100
                                         && TimeZoneInfo.TryFindSystemTimeZoneById(name.Trim(), out var zone)
            ? zone
            : null;

    private static RouteHandlerBuilder Owners(this RouteHandlerBuilder route) => route
        .RequireAuthorization(Authentication.OwnerPolicy)
        .ProducesProblem(StatusCodes.Status403Forbidden);
}
