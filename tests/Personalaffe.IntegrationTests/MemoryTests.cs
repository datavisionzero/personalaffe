using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Personalaffe.Application.Acts.Memory;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class MemoryTests(PostgresFixture postgres)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Replayed_captures_share_an_entry_and_only_the_current_version_can_change_it()
    {
        await using var workspace = await AWorkspace.StartedAsync(postgres, Token);
        var owner = workspace.Owner;
        var draft = new MemoryDraft("ops/backups", "Backup-Frist", "Nächtliche Sicherungen 30 Tage behalten.",
            ["retention"], ["Sitzung vom 1. Dezember"]);
        var captures = await Task.WhenAll(owner.PostAsJsonAsync("/api/memory", draft, Token),
            owner.PostAsJsonAsync("/api/memory", draft, Token));

        using var created = Assert.Single(captures, capture => capture.StatusCode == HttpStatusCode.Created);
        using var replayed = Assert.Single(captures, capture => capture.StatusCode == HttpStatusCode.OK);
        var entry = (await created.Content.ReadFromJsonAsync<JsonNode>(Token))!;
        var id = entry["id"]!.GetValue<Guid>();
        Assert.Equal(created.Headers.ETag, replayed.Headers.ETag);
        Assert.True(JsonNode.DeepEquals(entry, await replayed.Content.ReadFromJsonAsync<JsonNode>(Token)));

        using var conflict = await owner.PostAsJsonAsync("/api/memory", draft with { Body = "New policy" }, Token);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var search = await owner.GetFromJsonAsync<JsonNode>("/api/memory?q=Sicher&tag=retention", Token);
        var hit = Assert.Single(search!["items"]!.AsArray());
        Assert.Equal(id, hit!["id"]!.GetValue<Guid>());
        Assert.False(hit.AsObject().ContainsKey("body"));
        Assert.Empty((await owner.GetFromJsonAsync<JsonNode>("/api/memory?key=some-other-key", Token))!["items"]!.AsArray());

        var stats = await owner.GetFromJsonAsync<JsonNode>("/api/memory/stats", Token);
        var bytes = Encoding.UTF8.GetByteCount(draft.Title! + draft.Body);
        Assert.Equal(bytes, stats!["active_content_bytes"]!.GetValue<long>());
        Assert.Equal(id, Assert.Single(stats["largest"]!.AsArray())!["id"]!.GetValue<Guid>());
        Assert.True(stats["allocated_bytes"]!.GetValue<long>() >= bytes);
        Assert.True(JsonNode.DeepEquals(stats, (await workspace.DashboardAsync(Token))["long_term_memory"]));

        var address = $"/api/memory/{id}";
        var version = created.Headers.ETag!.ToString();
        using var changed = await Send(owner, HttpMethod.Put, address, version, draft with { Body = "Keep for 60 days." });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var stale = await Send(owner, HttpMethod.Delete, address, version);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var removed = await Send(owner, HttpMethod.Delete, address, changed.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        var trashed = await owner.GetFromJsonAsync<JsonNode>("/api/memory/stats", Token);
        Assert.Equal(0, trashed!["active_count"]!.GetValue<long>());
        Assert.Equal(1, trashed["trash_count"]!.GetValue<long>());
        Assert.Equal(0, trashed["active_content_bytes"]!.GetValue<long>());
        Assert.Equal(Encoding.UTF8.GetByteCount(draft.Title! + "Keep for 60 days."), trashed["trash_content_bytes"]!.GetValue<long>());

        var trash = await owner.GetFromJsonAsync<JsonNode>("/api/trash?application=long_term_memory", Token);
        var deleted = Assert.Single(trash!["items"]!.AsArray());
        using var restored = await Send(owner, HttpMethod.Post, $"/api/trash/long_term_memory/{id}/restore",
            $"\"{deleted!["updated_at"]!.GetValue<string>()}\"");
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        Assert.Equal("Keep for 60 days.", (await owner.GetFromJsonAsync<JsonNode>(address, Token))!["body"]!.GetValue<string>());
    }

    [Fact]
    public async Task Switching_memory_off_hides_stats_and_preserves_its_contents()
    {
        await using var workspace = await AWorkspace.StartedAsync(postgres, Token);
        var owner = workspace.Owner;
        using var created = await owner.PostAsJsonAsync("/api/memory", new
        {
            key = "workspace/language", title = "Manuals", body = "Write manuals in German."
        }, Token);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var apps = await owner.GetFromJsonAsync<JsonNode>("/api/applications", Token);
        var app = Assert.Single(apps!["items"]!.AsArray(), row => row!["application"]!.GetValue<string>() == "long_term_memory");
        const string address = "/api/applications/long_term_memory";
        using var off = await Send(owner, HttpMethod.Put, address, $"\"{app!["updated_at"]!.GetValue<string>()}\"", new { enabled = false });
        off.EnsureSuccessStatusCode();

        using var refused = await owner.GetAsync("/api/memory/stats", Token);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Null((await workspace.DashboardAsync(Token))["long_term_memory"]);

        var disabled = await off.Content.ReadFromJsonAsync<JsonNode>(Token);
        using var on = await Send(owner, HttpMethod.Put, address, $"\"{disabled!["updated_at"]!.GetValue<string>()}\"", new { enabled = true });
        on.EnsureSuccessStatusCode();
        var stats = await owner.GetFromJsonAsync<JsonNode>("/api/memory/stats", Token);
        Assert.Equal(1, stats!["active_count"]!.GetValue<long>());
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string address,
        string version, object? draft = null)
    {
        using var request = new HttpRequestMessage(method, address);
        request.Headers.TryAddWithoutValidation("If-Match", version);
        if (draft is not null)
        {
            request.Content = JsonContent.Create(draft);
        }

        return await client.SendAsync(request, Token);
    }
}
