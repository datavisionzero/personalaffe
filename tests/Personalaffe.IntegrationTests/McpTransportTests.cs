using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using Personalaffe.Domain;

namespace Personalaffe.IntegrationTests;

[Collection(nameof(PostgresCollection))]
public sealed class McpTransportTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-11-25")]
    public async Task Remote_clients_discover_tools_and_write_and_read_the_workspace(string revision)
    {
        var ct = TestContext.Current.CancellationToken;
        using var issuer = await McpTestIssuer.CreateAsync(postgres, Permissions.None with { Scratchpad = Permission.ReadWrite }, ct);
        using var http = issuer.Client();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http);
        await using var mcp = await McpClient.CreateAsync(transport,
            new McpClientOptions { ProtocolVersion = revision }, cancellationToken: ct);

        Assert.Equal(revision, mcp.NegotiatedProtocolVersion);
        Assert.Equal("personalaffe", mcp.ServerInfo?.Name);
        var tools = await mcp.ListToolsAsync(cancellationToken: ct);
        Assert.Contains(tools, tool => tool.Name == "capture_entry");
        Assert.DoesNotContain(tools, tool => tool.Name is "read_scratchpad_cleanup" or "clean_up_scratchpad");

        var capture = await mcp.CallToolAsync("capture_entry",
            new Dictionary<string, object?> { ["body"] = new { text = "written over MCP", pinned = false } },
            cancellationToken: ct);
        Assert.NotEqual(true, capture.IsError);
        var list = await mcp.CallToolAsync("read_scratchpad", cancellationToken: ct);
        Assert.Contains(list.Content.OfType<TextContentBlock>(), block => block.Text.Contains("written over MCP", StringComparison.Ordinal));

        var row = capture.StructuredContent!.Value.GetProperty("data");
        var update = new Dictionary<string, object?>
        {
            ["id"] = row.GetProperty("id").GetString(),
            ["if_match"] = row.GetProperty("updated_at").GetString(),
            ["body"] = new { text = "updated over MCP" },
        };
        var changed = await mcp.CallToolAsync("rewrite_entry", update, cancellationToken: ct);
        Assert.NotEqual(true, changed.IsError);
        var stale = await mcp.CallToolAsync("rewrite_entry", update, cancellationToken: ct);
        Assert.Equal(true, stale.IsError);
        Assert.Equal("/problems/stale", stale.StructuredContent!.Value.GetProperty("data").GetProperty("type").GetString());

        var memoryDenied = await mcp.CallToolAsync("read_memory_stats", cancellationToken: ct);
        Assert.Equal(true, memoryDenied.IsError);
        Assert.Equal("/problems/forbidden", memoryDenied.StructuredContent!.Value.GetProperty("data").GetProperty("type").GetString());
        var dashboard = await mcp.CallToolAsync("read_dashboard", cancellationToken: ct);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, dashboard.StructuredContent!.Value.GetProperty("data").GetProperty("long_term_memory").ValueKind);

        var denied = await mcp.CallToolAsync("read_lists", cancellationToken: ct);
        Assert.Equal(true, denied.IsError);
        Assert.Equal("/problems/forbidden", denied.StructuredContent!.Value.GetProperty("data").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Memory_captured_over_MCP_is_searchable_over_HTTP_with_only_a_memory_grant()
    {
        var ct = TestContext.Current.CancellationToken;
        using var issuer = await McpTestIssuer.CreateAsync(postgres,
            Permissions.None with { LongTermMemory = Permission.ReadWrite }, ct);
        using var http = issuer.Client();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri(http.BaseAddress!, "/mcp"),
            TransportMode = HttpTransportMode.StreamableHttp,
        }, http);
        await using var mcp = await McpClient.CreateAsync(transport, cancellationToken: ct);
#pragma warning disable MCPEXP005 // Exercise the same Skills extension a remote client discovers.
        Assert.True(mcp.ServerCapabilities.SupportsSkills());
        var listed = Assert.Single(await mcp.ListSkillsAsync(cancellationToken: ct));
        Assert.Equal("skill://personalaffe-long-term-memory/SKILL.md", listed.Uri);
        var skill = await mcp.GetSkillAsync(listed.Uri, cancellationToken: ct);
        var contents = await mcp.ReadSkillResourceAsync(skill, skill.Uri, cancellationToken: ct);
        var instructions = Assert.IsType<TextResourceContents>(Assert.Single(contents.Contents));
        Assert.Contains("name: personalaffe-long-term-memory", instructions.Text);
        Assert.Contains("search_memories", instructions.Text);
#pragma warning restore MCPEXP005

        var capture = await mcp.CallToolAsync("create_memory", new Dictionary<string, object?>
        {
            ["body"] = new { key = "workspace/language", title = "Language", body = "Write manuals in German.",
                tags = new[] { "docs" }, sources = new[] { "session 2026-12-01" } },
        }, cancellationToken: ct);
        Assert.NotEqual(true, capture.IsError);
        var id = capture.StructuredContent!.Value.GetProperty("data").GetProperty("id").GetGuid();

        using var api = issuer.Instance.CreateClient();
        api.DefaultRequestHeaders.Authorization = new("Bearer", issuer.AgentSecret);
        var results = await api.GetFromJsonAsync<JsonNode>("/api/memory?q=manual&tag=docs", ct);
        var hit = Assert.Single(results!["items"]!.AsArray());
        Assert.Equal(id, hit!["id"]!.GetValue<Guid>());

        var stats = await mcp.CallToolAsync("read_memory_stats", cancellationToken: ct);
        Assert.NotEqual(true, stats.IsError);
        Assert.Equal(1, stats.StructuredContent!.Value.GetProperty("data").GetProperty("active_count").GetInt64());
    }

    [Fact]
    public async Task The_transport_rejects_foreign_browser_origins_and_plain_http()
    {
        var ct = TestContext.Current.CancellationToken;
        using var issuer = await McpTestIssuer.CreateAsync(postgres, Permissions.None, ct);
        using var http = issuer.Client();
        using var insecure = await http.PostAsync("http://workspace.example/mcp", null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, insecure.StatusCode);
        http.DefaultRequestHeaders.Add("Origin", "https://foreign.example");
        using var foreign = await http.PostAsync("/mcp/", null, ct);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
    }

    [Fact]
    public async Task An_unconfigured_workspace_has_no_remote_MCP_endpoint()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var instance = await AnInstance.StartedAsync(postgres);
        using var http = instance.CreateClient();
        using var endpoint = await http.PostAsync("/mcp", null, ct);
        using var metadata = await http.GetAsync("/.well-known/oauth-protected-resource/mcp", ct);
        Assert.Equal(HttpStatusCode.NotFound, endpoint.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, metadata.StatusCode);
    }
}
