using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Personalaffe.Api.Chat;
using Personalaffe.Application.Ports;
using Personalaffe.Domain;
using Personalaffe.Domain.Chat;
using Personalaffe.Infrastructure.Chat;

namespace Personalaffe.UnitTests;

/// <summary>The operator's decisions about the chat (<c>docs/chat.md</c>).</summary>
public sealed class ChatSettingsTests
{
    [Fact]
    public void Without_a_token_there_is_no_chat_and_the_default_is_hetzner()
    {
        var settings = ChatSettings.FromVariables(null);

        Assert.False(settings.Enabled);
        Assert.Equal(new Uri("https://inference.hetzner.com/v1/"), settings.Endpoint);
        Assert.Equal(ChatSettings.DefaultModel, settings.Model);
        Assert.Equal("switched off", settings.Described());
    }

    [Fact]
    public void The_token_is_never_printed()
    {
        var settings = ChatSettings.FromVariables(" a-secret ", "https://llm.example.com/v1/", "some/model", "LOW");

        Assert.True(settings.Enabled);
        Assert.Equal("a-secret", settings.Token);
        Assert.Equal("low", settings.Reasoning);
        Assert.DoesNotContain("a-secret", settings.ToString(), StringComparison.Ordinal);
        Assert.Equal("some/model at https://llm.example.com/v1/", settings.Described());
    }

    [Theory]
    [InlineData("http://llm.example.com/v1")]
    [InlineData("ftp://llm.example.com")]
    [InlineData("https://user:pass@llm.example.com/v1")]
    [InlineData("https://llm.example.com/v1?key=1")]
    [InlineData("not a url")]
    public void The_address_is_https_unless_it_is_this_machine(string url)
    {
        var refusal = Assert.Throws<ArgumentException>(() => ChatSettings.FromVariables("t", url));
        Assert.Contains(ChatSettings.UrlVariable, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_on_this_machine_may_be_plain_http()
    {
        Assert.Equal(
            new Uri("http://localhost:11434/v1/"),
            ChatSettings.FromVariables("t", "http://localhost:11434/v1").Endpoint);
    }

    [Fact]
    public void A_reasoning_level_is_one_the_protocol_knows()
    {
        Assert.Throws<ArgumentException>(() => ChatSettings.FromVariables("t", reasoning: "lots"));
    }
}

/// <summary>A conversation's title (<c>CONTEXT.md</c>, Conversation).</summary>
public sealed class ConversationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_unnamed_conversation_is_named_by_its_first_message_and_only_by_it()
    {
        var conversation = Conversation.Start("  ", Now);
        Assert.Equal(Conversation.Untitled, conversation.Title);

        conversation.Said("  Wie   plane ich\n die Steuererklärung?  ", Now.AddMinutes(1));
        Assert.Equal("Wie plane ich die Steuererklärung?", conversation.Title);

        conversation.Said("Und was noch?", Now.AddMinutes(2));
        Assert.Equal("Wie plane ich die Steuererklärung?", conversation.Title);
        Assert.Equal(Now.AddMinutes(2), conversation.UpdatedAt);
    }

    [Fact]
    public void A_long_first_message_is_cut_and_a_given_name_is_kept()
    {
        var unnamed = Conversation.Start(null, Now);
        unnamed.Said(new string('x', 500), Now);
        Assert.Equal(Conversation.DerivedTitleLength, unnamed.Title.Length);
        Assert.EndsWith("…", unnamed.Title, StringComparison.Ordinal);

        var named = Conversation.Start("Urlaub", Now);
        named.Said("Wohin im Mai?", Now);
        Assert.Equal("Urlaub", named.Title);
    }

    [Fact]
    public void A_message_from_the_owner_says_something_within_its_limit()
    {
        Assert.Equal(RefusalCode.Validation,
            Assert.Throws<Refusal>(() => ChatMessage.FromOwner(Guid.NewGuid(), 0, " \n ", Now)).Code);
        Assert.Equal(RefusalCode.Validation, Assert.Throws<Refusal>(() =>
            ChatMessage.FromOwner(Guid.NewGuid(), 0, new string('a', ChatMessage.ContentMaxLength + 1), Now)).Code);
    }
}

/// <summary>The stored conversation as the model is sent it.</summary>
public sealed class WhatTheModelIsShownTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Conversation = Guid.NewGuid();

    [Fact]
    public void A_call_that_never_ran_is_answered_as_interrupted()
    {
        var first = new ChatToolCall("a", "read_lists", "{}");
        var second = new ChatToolCall("b", "read_scratchpad", "{}");
        var shown = WhatTheModelIsShown.Of(
        [
            ChatMessage.FromOwner(Conversation, 0, "Was steht an?", Now),
            ChatMessage.FromAssistant(Conversation, 1, null, [first, second], Now),
            ChatMessage.FromTool(Conversation, 2, first, """{"data":[]}""", false, Now),
        ]);

        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.Tool, ChatRole.Tool], shown.Select(message => message.Role));
        Assert.Equal(["a", "b"], shown.Skip(2).Select(message => message.ToolCallId));
        Assert.Contains("interrupted", shown[3].Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Answers_from_earlier_turns_are_shortened_and_this_turns_are_whole()
    {
        var call = new ChatToolCall("a", "read_page", "{}");
        var later = new ChatToolCall("b", "read_page", "{}");
        var big = new string('x', WhatTheModelIsShown.EarlierAnswerLimit * 3);
        var shown = WhatTheModelIsShown.Of(
        [
            ChatMessage.FromOwner(Conversation, 0, "Lies die Seite", Now),
            ChatMessage.FromAssistant(Conversation, 1, null, [call], Now),
            ChatMessage.FromTool(Conversation, 2, call, big, false, Now),
            ChatMessage.FromAssistant(Conversation, 3, "Gelesen.", [], Now),
            ChatMessage.FromOwner(Conversation, 4, "Nochmal", Now),
            ChatMessage.FromAssistant(Conversation, 5, null, [later], Now),
            ChatMessage.FromTool(Conversation, 6, later, big, false, Now),
        ]);

        Assert.True(shown[2].Content!.Length < big.Length);
        Assert.Equal(big, shown[6].Content);
    }
}

/// <summary>The OpenAI-compatible stream, as Hetzner's Inference API sends it.</summary>
public sealed class InferenceApiTests
{
    private static readonly ChatSettings Settings =
        ChatSettings.FromVariables("the-token", "https://inference.example.com/v1", "zai-org/GLM-5.3", "low");

    private static readonly ModelRequest Request = new(
        "Be brief.",
        [new ModelMessage(ChatRole.User, "Hallo")],
        [new ModelTool("read_lists", "The lists.", JsonSerializer.SerializeToElement(new { type = "object" }))]);

    [Fact]
    public async Task Text_reasoning_and_tool_calls_in_pieces_are_put_back_together()
    {
        var handler = new AnAnswer(HttpStatusCode.OK, "text/event-stream", Stream(
            """{"choices":[{"delta":{"reasoning":"Hmm"}}]}""",
            """{"choices":[{"delta":{"content":"Ich "}}]}""",
            """{"choices":[{"delta":{"content":"schaue."}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"read_","arguments":""}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"lists","arguments":"{\"a\":"}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"1}"}}]}}]}""",
            """{"choices":[{"delta":{},"finish_reason":"tool_calls"}],"usage":{"total_tokens":12}}""",
            "[DONE]"));
        using var model = new InferenceApi(Settings, NullLogger<InferenceApi>.Instance, handler);

        var events = await ReadAsync(model);

        Assert.Equal(new ModelReasoning("Hmm"), events[0]);
        Assert.Equal([new ModelText("Ich "), new ModelText("schaue.")], events.OfType<ModelText>());
        var finished = Assert.IsType<ModelFinished>(events[^1]);
        Assert.Equal("Ich schaue.", finished.Content);
        Assert.Equal(new ChatToolCall("call_1", "read_lists", """{"a":1}"""), Assert.Single(finished.ToolCalls));

        Assert.Equal(new Uri("https://inference.example.com/v1/chat/completions"), handler.Sent!.RequestUri);
        Assert.Equal("Bearer the-token", handler.Sent.Headers.Authorization!.ToString());
        var body = JsonNode.Parse(handler.Body!)!;
        Assert.Equal("zai-org/GLM-5.3", body["model"]!.GetValue<string>());
        Assert.True(body["stream"]!.GetValue<bool>());
        Assert.Equal("low", body["reasoning_effort"]!.GetValue<string>());
        Assert.Equal("system", body["messages"]![0]!["role"]!.GetValue<string>());
        Assert.Equal("read_lists", body["tools"]![0]!["function"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_server_that_does_not_stream_is_read_whole()
    {
        var handler = new AnAnswer(HttpStatusCode.OK, "application/json",
            """{"choices":[{"message":{"role":"assistant","content":"Fertig.","tool_calls":[]}}]}""");
        using var model = new InferenceApi(Settings, NullLogger<InferenceApi>.Instance, handler);

        var finished = Assert.IsType<ModelFinished>((await ReadAsync(model))[^1]);
        Assert.Equal("Fertig.", finished.Content);
        Assert.Empty(finished.ToolCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "unauthorized", "PERSONALAFFE_CHAT_TOKEN")]
    [InlineData(HttpStatusCode.TooManyRequests, "ResourceExhausted - rate limit exceeded", "rate limited")]
    [InlineData(HttpStatusCode.TooManyRequests, "ResourceExhausted - token limit exceeded", "spending cap")]
    [InlineData(HttpStatusCode.NotFound, "route not found", "PERSONALAFFE_CHAT_URL")]
    [InlineData(HttpStatusCode.BadGateway, "upstream", "Try again")]
    public async Task A_refusal_says_what_to_do_about_it(HttpStatusCode status, string said, string advice)
    {
        using var model = new InferenceApi(Settings, NullLogger<InferenceApi>.Instance,
            new AnAnswer(status, "text/plain", said));

        var refusal = await Assert.ThrowsAsync<ModelUnavailable>(() => ReadAsync(model));
        Assert.Contains(advice, refusal.Message, StringComparison.Ordinal);
    }

    private static async Task<List<ModelEvent>> ReadAsync(InferenceApi model)
    {
        var events = new List<ModelEvent>();
        await foreach (var happened in model.StreamAsync(Request, TestContext.Current.CancellationToken))
        {
            events.Add(happened);
        }

        return events;
    }

    private static string Stream(params string[] data) =>
        string.Concat(data.Select(line => $"data: {line}\n\n"));

    private sealed class AnAnswer(HttpStatusCode status, string mediaType, string content) : HttpMessageHandler
    {
        public HttpRequestMessage? Sent { get; private set; }

        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent = request;
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, mediaType) };
        }
    }
}
