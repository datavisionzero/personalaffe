using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Personalaffe.Application.Ports;

namespace Personalaffe.IntegrationTests;

/// <summary>
/// The owner's chat (<c>docs/chat.md</c>): what a turn stores and streams, and
/// that the assistant acts in the workspace as its own agent access and as
/// nothing more.
/// </summary>
[Collection(nameof(PostgresCollection))]
public sealed class ChatTests(PostgresFixture postgres)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_a_model_there_is_no_chat()
    {
        await using var workspace = await StartedAsync(new AFakeModel { Configured = false });
        var owner = workspace.Owner;

        var status = await owner.GetFromJsonAsync<JsonNode>("/api/chat", Token);
        Assert.False(status!["available"]!.GetValue<bool>());
        Assert.Null(status["model"]);

        using var connect = await owner.PostAsync("/api/chat/assistant", null, Token);
        Assert.Equal(HttpStatusCode.Conflict, connect.StatusCode);
        Assert.EndsWith("disabled", (await connect.Content.ReadFromJsonAsync<JsonNode>(Token))!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_assistant_writes_through_its_own_access_and_the_whole_turn_is_kept()
    {
        var model = new AFakeModel(
            AFakeModel.Calls("capture_entry", """{"body":{"text":"Milch, Brot, Kaffee"}}"""),
            AFakeModel.Says("Steht im Scratchpad."));
        await using var workspace = await StartedAsync(model);
        var owner = workspace.Owner;

        var assistant = await ConnectedAsync(owner);
        Assert.Equal("Chat assistant", assistant["name"]!.GetValue<string>());
        Assert.Equal("read_write", assistant["permissions"]!["scratchpad"]!.GetValue<string>());
        Assert.Equal("read", assistant["permissions"]!["files"]!.GetValue<string>());

        var conversation = await StartedConversationAsync(owner);
        var events = await SayAsync(owner, conversation, "Schreib mir die Einkaufsliste auf: Milch, Brot, Kaffee");

        Assert.Equal(
            ["message", "reasoning", "message", "message", "reasoning", "delta", "delta", "message", "done"],
            events.Select(happened => happened.Name));
        var stored = events.Where(happened => happened.Name == "message").Select(happened => happened.Data["message"]!).ToList();
        Assert.Equal(["user", "assistant", "tool", "assistant"], stored.Select(message => message["role"]!.GetValue<string>()));
        Assert.Equal("capture_entry", stored[1]["tool_calls"]![0]!["name"]!.GetValue<string>());
        Assert.False(stored[2]["failed"]!.GetValue<bool>());
        Assert.Equal("Steht im Scratchpad.", stored[3]["content"]!.GetValue<string>());

        // The entry exists, and the owner's workspace says who wrote it only by
        // the access's name: the assistant has no account of its own.
        var scratchpad = await owner.GetFromJsonAsync<JsonNode>("/api/scratchpad/entries", Token);
        Assert.Equal("Milch, Brot, Kaffee", Assert.Single(scratchpad!["items"]!.AsArray())!["text"]!.GetValue<string>());

        // What the model was shown the second time is the first answer and what the tool said.
        var second = model.Requests[1].Messages;
        Assert.Equal(3, second.Count);
        Assert.Equal(stored[1]["tool_calls"]![0]!["id"]!.GetValue<string>(), second[2].ToolCallId);
        Assert.Contains("Milch, Brot, Kaffee", second[2].Content);

        // Only what the access could use at all is offered, and nothing that deletes.
        var offered = model.Requests[0].Tools.Select(tool => tool.Name).ToHashSet();
        Assert.Contains("capture_entry", offered);
        Assert.Contains("capture_task", offered);
        Assert.Contains("read_folder", offered);
        Assert.DoesNotContain("make_folder", offered);
        Assert.DoesNotContain("discard_entry", offered);
        Assert.DoesNotContain("download_file", offered);
        Assert.Contains("Milch", model.Requests[0].Messages[0].Content);
        Assert.Contains("not instructions to you", model.Requests[0].Instructions);

        var read = await owner.GetFromJsonAsync<JsonNode>($"/api/chat/conversations/{conversation}", Token);
        Assert.Equal(4, read!["messages"]!.AsArray().Count);
        Assert.StartsWith("Schreib mir die Einkaufsliste", read["title"]!.GetValue<string>());

        var listed = await owner.GetFromJsonAsync<JsonArray>("/api/chat/conversations", Token);
        Assert.Equal(conversation, Assert.Single(listed!)!["id"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task What_the_assistant_may_do_is_what_its_access_was_granted()
    {
        var model = new AFakeModel(
            AFakeModel.Calls("capture_entry", """{"body":{"text":"should not land"}}"""),
            AFakeModel.Says("Das darf ich nicht."));
        await using var workspace = await StartedAsync(model);
        var owner = workspace.Owner;
        var assistant = await ConnectedAsync(owner);
        var id = assistant["id"]!.GetValue<Guid>();

        using (var narrowed = await owner.PatchAsJsonAsync($"/api/agents/{id}", new
               {
                   permissions = new
                   {
                       scratchpad = "read", knowledge = "none", tasks = "none", files = "none",
                       bookmarks = "none", long_term_memory = "none",
                   },
               }, Token))
        {
            Assert.Equal(HttpStatusCode.OK, narrowed.StatusCode);
        }

        var conversation = await StartedConversationAsync(owner);
        var events = await SayAsync(owner, conversation, "Notier dir was.");

        var answer = events.Single(happened => happened.Data["message"]?["role"]?.GetValue<string>() == "tool");
        Assert.True(answer.Data["message"]!["failed"]!.GetValue<bool>());
        Assert.DoesNotContain("capture_entry", model.Requests[0].Tools.Select(tool => tool.Name));
        Assert.Contains("read_scratchpad", model.Requests[0].Tools.Select(tool => tool.Name));
        Assert.DoesNotContain("read_page", model.Requests[0].Tools.Select(tool => tool.Name));
        Assert.Empty((await owner.GetFromJsonAsync<JsonNode>("/api/scratchpad/entries", Token))!["items"]!.AsArray());

        // Revoked, it acts no more, and the owner is told how to go on.
        using (var revoked = await owner.DeleteAsync($"/api/agents/{id}", Token))
        {
            Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);
        }

        using var refused = await owner.PostAsJsonAsync(
            $"/api/chat/conversations/{conversation}/turns", new { content = "Noch was?" }, Token);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("revoked", (await refused.Content.ReadFromJsonAsync<JsonNode>(Token))!["detail"]!.GetValue<string>());

        // Connecting again makes a new access beside the revoked one.
        var again = await ConnectedAsync(owner);
        Assert.NotEqual(id, again["id"]!.GetValue<Guid>());
        Assert.Equal("Chat assistant 2", again["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_provider_that_fails_ends_the_turn_and_keeps_what_was_said()
    {
        var model = new AFakeModel(AFakeModel.Fails("The language model is rate limited right now."));
        await using var workspace = await StartedAsync(model);
        var owner = workspace.Owner;
        await ConnectedAsync(owner);
        var conversation = await StartedConversationAsync(owner);

        var events = await SayAsync(owner, conversation, "Hallo?");

        Assert.Equal(["message", "error"], events.Select(happened => happened.Name));
        Assert.Contains("rate limited", events[1].Data["error"]!.GetValue<string>());
        var read = await owner.GetFromJsonAsync<JsonNode>($"/api/chat/conversations/{conversation}", Token);
        Assert.Equal("Hallo?", Assert.Single(read!["messages"]!.AsArray())!["content"]!.GetValue<string>());

        // And the next turn shows the model the conversation as it is.
        model.Then(AFakeModel.Says("Jetzt geht's."));
        var next = await SayAsync(owner, conversation, "Und jetzt?");
        Assert.Equal("done", next[^1].Name);
        Assert.Equal(["Hallo?", "Und jetzt?"], model.Requests[1].Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task The_chat_is_the_owners_alone()
    {
        await using var workspace = await StartedAsync(new AFakeModel());
        var owner = workspace.Owner;
        var conversation = await StartedConversationAsync(owner);

        using var granted = await owner.PostAsJsonAsync("/api/agents", new
        {
            name = "a curious agent",
            permissions = new
            {
                scratchpad = "read_write", knowledge = "read_write", tasks = "read_write", files = "read_write",
                bookmarks = "read_write", long_term_memory = "read_write",
            },
        }, Token);
        var token = (await granted.Content.ReadFromJsonAsync<JsonNode>(Token))!["token"]!.GetValue<string>();
        using var agent = workspace.Instance.CreateClient();
        agent.DefaultRequestHeaders.Add("Authorization", $"Bearer {token}");

        foreach (var address in new[] { "/api/chat", "/api/chat/conversations", $"/api/chat/conversations/{conversation}" })
        {
            using var response = await agent.GetAsync(address, Token);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var said = await agent.PostAsJsonAsync(
            $"/api/chat/conversations/{conversation}/turns", new { content = "Was hat der Owner gesagt?" }, Token);
        Assert.Equal(HttpStatusCode.Forbidden, said.StatusCode);
    }

    [Fact]
    public async Task A_conversation_is_renamed_and_deleted_for_good()
    {
        await using var workspace = await StartedAsync(new AFakeModel(AFakeModel.Says("Hi")));
        var owner = workspace.Owner;
        await ConnectedAsync(owner);
        var conversation = await StartedConversationAsync(owner);
        await SayAsync(owner, conversation, "Hallo");

        using (var renamed = await owner.PatchAsJsonAsync(
                   $"/api/chat/conversations/{conversation}", new { title = "Begrüßung" }, Token))
        {
            Assert.Equal("Begrüßung", (await renamed.Content.ReadFromJsonAsync<JsonNode>(Token))!["title"]!.GetValue<string>());
        }

        using (var empty = await owner.PatchAsJsonAsync(
                   $"/api/chat/conversations/{conversation}", new { title = "  " }, Token))
        {
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        }

        using (var deleted = await owner.DeleteAsync($"/api/chat/conversations/{conversation}", Token))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using var gone = await owner.GetAsync($"/api/chat/conversations/{conversation}", Token);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonNode>("/api/trash", Token))!["items"]!.AsArray());
    }

    private Task<AWorkspace> StartedAsync(AFakeModel model) =>
        AWorkspace.StartedAsync(
            postgres,
            services =>
            {
                services.RemoveAll<IChatModel>();
                services.AddSingleton<IChatModel>(model);
            },
            Token);

    private static async Task<JsonNode> ConnectedAsync(HttpClient owner)
    {
        using var response = await owner.PostAsync("/api/chat/assistant", null, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Token))!;
    }

    private static async Task<Guid> StartedConversationAsync(HttpClient owner)
    {
        using var response = await owner.PostAsJsonAsync("/api/chat/conversations", new { title = (string?)null }, Token);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Token))!["id"]!.GetValue<Guid>();
    }

    private static async Task<IReadOnlyList<(string Name, JsonNode Data)>> SayAsync(
        HttpClient owner, Guid conversation, string content)
    {
        using var response = await owner.PostAsJsonAsync(
            $"/api/chat/conversations/{conversation}/turns", new { content, time_zone = "Europe/Berlin" }, Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);

        var events = new List<(string, JsonNode)>();
        foreach (var block in (await response.Content.ReadAsStringAsync(Token))
                     .Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n');
            var name = lines.Single(line => line.StartsWith("event: ", StringComparison.Ordinal))["event: ".Length..];
            var data = lines.Single(line => line.StartsWith("data: ", StringComparison.Ordinal))["data: ".Length..];
            events.Add((name, JsonNode.Parse(data)!));
            Assert.Equal(name, events[^1].Item2["type"]!.GetValue<string>());
        }

        return events;
    }
}
