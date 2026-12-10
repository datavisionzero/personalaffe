using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Personalaffe.Api.Mcp;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Chat;

namespace Personalaffe.Api.Chat;

/// <summary>
/// The workspace tools the chat's assistant is offered, and the one way it
/// calls them (<c>docs/chat.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// <strong>They are the MCP tools, run the same way.</strong> Each is the
/// operation an MCP client would call, bound to the same endpoint and run
/// through the same act with the assistant's agent access as the caller. So
/// what the assistant may do is exactly what its access was granted, checked
/// where every agent's is, and the switch, the guarded write and the
/// maintenance pause apply to it as to anybody.
/// </para>
/// <para>
/// <strong>It is a shorter list, on purpose.</strong> A model chooses better
/// from thirty tools than from seventy, and some MCP tools have no place in a
/// conversation: nothing here deletes, empties, restores or imports, nothing
/// moves bytes, and private bookmarks stay private. The owner does those in the
/// workspace, where they can see what they are doing. A tool is offered only
/// where the access could use it at all, so a read-only grant offers no writes.
/// </para>
/// </remarks>
internal sealed class ChatToolbox(WorkspaceTools tools, ILogger<ChatToolbox> log)
{
    /// <summary>How much of one tool's answer the model is shown.</summary>
    internal const int AnswerLimit = 24_000;

    private const string PrivateBookmarks = "private_bookmarks";

    // Which application each tool reaches, and whether it writes there. Null is
    // the workspace as a whole: what the access reaches is filtered by the act.
    private static readonly (string Operation, WorkspaceApplication? Application, bool Writes)[] Offer =
    [
        ("Search", null, false),
        ("ReadApplications", null, false),
        ("ReadDashboard", null, false),
        ("ReadWeather", null, false),

        ("ReadScratchpad", WorkspaceApplication.Scratchpad, false),
        ("ReadEntry", WorkspaceApplication.Scratchpad, false),
        ("CaptureEntry", WorkspaceApplication.Scratchpad, true),
        ("RewriteEntry", WorkspaceApplication.Scratchpad, true),

        ("ReadTree", WorkspaceApplication.Knowledge, false),
        ("ReadPage", WorkspaceApplication.Knowledge, false),
        ("ReadPageBacklinks", WorkspaceApplication.Knowledge, false),
        ("ReadHistory", WorkspaceApplication.Knowledge, false),
        ("ReadOldVersion", WorkspaceApplication.Knowledge, false),
        ("WritePage", WorkspaceApplication.Knowledge, true),
        ("RewritePage", WorkspaceApplication.Knowledge, true),
        ("PinPage", WorkspaceApplication.Knowledge, true),

        ("ReadLists", WorkspaceApplication.Tasks, false),
        ("ReadTasks", WorkspaceApplication.Tasks, false),
        ("ReadTask", WorkspaceApplication.Tasks, false),
        ("MakeList", WorkspaceApplication.Tasks, true),
        ("RenameList", WorkspaceApplication.Tasks, true),
        ("CaptureTask", WorkspaceApplication.Tasks, true),
        ("ChangeTask", WorkspaceApplication.Tasks, true),

        ("ReadFolder", WorkspaceApplication.Files, false),
        ("ReadFile", WorkspaceApplication.Files, false),
        ("MakeFolder", WorkspaceApplication.Files, true),

        ("ListBookmarks", WorkspaceApplication.Bookmarks, false),
        ("ReadBookmark", WorkspaceApplication.Bookmarks, false),
        ("ListBookmarkFolders", WorkspaceApplication.Bookmarks, false),
        ("ListBookmarkTags", WorkspaceApplication.Bookmarks, false),
        ("CreateBookmark", WorkspaceApplication.Bookmarks, true),
        ("ChangeBookmark", WorkspaceApplication.Bookmarks, true),

        ("SearchMemories", WorkspaceApplication.LongTermMemory, false),
        ("ReadMemory", WorkspaceApplication.LongTermMemory, false),
        ("CreateMemory", WorkspaceApplication.LongTermMemory, true),
        ("UpdateMemory", WorkspaceApplication.LongTermMemory, true),
    ];

    private readonly IReadOnlyList<(ModelTool Tool, WorkspaceApplication? Application, bool Writes)> _offered =
        [.. Offer.Select(offer => (Describe(tools, offer.Operation), offer.Application, offer.Writes))];

    /// <summary>What an access with <paramref name="permissions"/> is offered.</summary>
    internal IReadOnlyList<ModelTool> Offered(Permissions permissions) =>
        [.. _offered
            .Where(offer => offer.Application is not { } application
                            || (offer.Writes ? permissions.MayWrite(application) : permissions.MayRead(application)))
            .Select(offer => offer.Tool)];

    /// <summary>
    /// Runs one call the model asked for, as <paramref name="assistant"/>, and
    /// says what the model is shown of the answer.
    /// </summary>
    internal async Task<(string Answer, bool Failed)> CallAsync(
        ChatToolCall call, Caller assistant, CancellationToken token)
    {
        if (!Offered(assistant.Permissions).Any(tool => tool.Name == call.Name))
        {
            return (Problem($"There is no tool called `{call.Name}` for this assistant."), true);
        }

        Dictionary<string, JsonElement> arguments;
        try
        {
            arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments) ?? [];
        }
        catch (JsonException)
        {
            return (Problem("The arguments were not a JSON object. Call the tool again with valid JSON."), true);
        }

        // Private bookmarks are revealed per request by the owner, never by a model.
        arguments.Remove(PrivateBookmarks);

        try
        {
            var result = await tools.CallAsync(
                new CallToolRequestParams { Name = call.Name, Arguments = arguments }, assistant, token);
            var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));
            return (Shorten(text), result.IsError == true);
        }
        catch (McpProtocolException refused)
        {
            return (Problem(refused.Message), true);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            log.LogError(failure, "The chat's tool {Tool} failed inside the instance.", call.Name);
            return (Problem("The tool failed inside the instance. Tell the owner rather than retrying."), true);
        }
    }

    /// <summary>The answer, cut to what a model is shown.</summary>
    internal static string Shorten(string answer, int limit = AnswerLimit) =>
        answer.Length <= limit
            ? answer
            : answer[..limit] + $"\n… [cut: the answer was {answer.Length} characters; ask for less, e.g. with a limit or a narrower search]";

    private static string Problem(string detail) => new JsonObject { ["error"] = detail }.ToJsonString();

    private static ModelTool Describe(WorkspaceTools tools, string operation)
    {
        var name = JsonNamingPolicy.SnakeCaseLower.ConvertName(operation);
        var tool = tools.Named(name)
                   ?? throw new InvalidOperationException($"The chat offers {operation}, which the workspace tools do not have.");

        var schema = JsonNode.Parse(tool.Description.InputSchema.GetRawText())!.AsObject();
        if (schema["properties"] is JsonObject properties && properties.Remove(PrivateBookmarks))
        {
            if (schema["required"] is JsonArray required)
            {
                foreach (var entry in required.Where(entry => (string?)entry == PrivateBookmarks).ToList())
                {
                    required.Remove(entry);
                }
            }
        }

        var description = tool.Description.Description ?? operation;
        if (schema["properties"]?["if_match"] is not null)
        {
            description += " Read the object first and pass its etag as if_match.";
        }

        return new ModelTool(name, description, JsonSerializer.SerializeToElement(schema));
    }
}
