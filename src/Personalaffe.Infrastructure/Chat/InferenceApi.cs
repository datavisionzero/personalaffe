using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Personalaffe.Application.Ports;
using Personalaffe.Domain.Chat;

namespace Personalaffe.Infrastructure.Chat;

/// <summary>
/// The chat's language model, over the OpenAI chat completions protocol
/// (<see cref="IChatModel"/>). By default that is Hetzner's Inference API.
/// </summary>
/// <remarks>
/// <para>
/// <strong>What it sends is the conversation.</strong> The instructions, what
/// the owner wrote, what the assistant answered and what the tools it called
/// returned — that is what a model needs to answer, and it is also everything
/// the owner should know leaves the instance (<c>docs/chat.md</c>). Nothing of
/// it is logged here: a failure is logged with its status, never its body.
/// </para>
/// <para>
/// <strong>It streams.</strong> An answer that reasons first can take most of a
/// minute, and the owner should see it arrive rather than wait for all of it.
/// Tool calls arrive in pieces keyed by index, and are put together here so that
/// nothing above this class knows the wire format.
/// </para>
/// </remarks>
public sealed class InferenceApi : IChatModel, IDisposable
{
    /// <summary>Hetzner ends a request after five minutes, streaming included.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    private const int ErrorBodyLimit = 2048;

    private readonly ChatSettings _settings;
    private readonly ILogger<InferenceApi> _log;
    private readonly HttpClient _http;

    public InferenceApi(ChatSettings settings, ILogger<InferenceApi> log)
        : this(settings, log, new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
    {
    }

    /// <summary>The same, over a handler a test provides.</summary>
    public InferenceApi(ChatSettings settings, ILogger<InferenceApi> log, HttpMessageHandler handler)
    {
        _settings = settings;
        _log = log;
        _http = new HttpClient(handler) { BaseAddress = settings.Endpoint, Timeout = Patience };
    }

    public bool Configured => _settings.Enabled;

    public string? Model => _settings.Enabled ? _settings.Model : null;

    public async IAsyncEnumerable<ModelEvent> StreamAsync(
        ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_settings.Enabled)
        {
            throw new ModelUnavailable("This instance has no language model configured.");
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(Body(request).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Token);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException
                                        && !cancellationToken.IsCancellationRequested)
        {
            _log.LogWarning("The language model at {Endpoint} did not answer: {Reason}", _settings.Endpoint, failure.Message);
            throw new ModelUnavailable("The language model did not answer. Try again in a moment.", failure);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw await RefusedAsync(response, cancellationToken);
            }

            var answer = new Answer();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var streamed = response.Content.Headers.ContentType?.MediaType == "text/event-stream";

            if (!streamed)
            {
                // A server that ignored `stream` answers with one document.
                var whole = await reader.ReadToEndAsync(cancellationToken);
                foreach (var happened in answer.Read(JsonNode.Parse(whole), whole: true))
                {
                    yield return happened;
                }
            }
            else
            {
                while (await ReadLineAsync(reader, cancellationToken) is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var data = line[5..].Trim();
                    if (data == "[DONE]")
                    {
                        break;
                    }

                    if (data.Length == 0)
                    {
                        continue;
                    }

                    JsonNode? chunk;
                    try
                    {
                        chunk = JsonNode.Parse(data);
                    }
                    catch (JsonException failure)
                    {
                        throw new ModelUnavailable("The language model answered with something that is not JSON.", failure);
                    }

                    if (chunk?["error"] is { } error)
                    {
                        _log.LogWarning("The language model at {Endpoint} failed mid-answer.", _settings.Endpoint);
                        throw new ModelUnavailable(
                            "The language model stopped with an error: " + Shorten((string?)error["message"] ?? "unknown"));
                    }

                    foreach (var happened in answer.Read(chunk, whole: false))
                    {
                        yield return happened;
                    }
                }
            }

            yield return answer.Finished();
        }
    }

    public void Dispose() => _http.Dispose();

    private static async Task<string?> ReadLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        try
        {
            return await reader.ReadLineAsync(cancellationToken);
        }
        catch (IOException failure)
        {
            throw new ModelUnavailable("The connection to the language model broke off.", failure);
        }
    }

    private JsonObject Body(ModelRequest request)
    {
        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = request.Instructions } };
        foreach (var said in request.Messages)
        {
            var message = new JsonObject
            {
                ["role"] = said.Role switch
                {
                    ChatRole.User => "user",
                    ChatRole.Assistant => "assistant",
                    ChatRole.Tool => "tool",
                    _ => throw new ArgumentOutOfRangeException(nameof(request), said.Role, "A role the protocol has no word for."),
                },
                ["content"] = said.Content,
            };

            if (said.ToolCalls is { Count: > 0 } calls)
            {
                message["tool_calls"] = new JsonArray([.. calls.Select(call => (JsonNode)new JsonObject
                {
                    ["id"] = call.Id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = call.Name, ["arguments"] = call.Arguments },
                })]);
            }

            if (said.ToolCallId is not null)
            {
                message["tool_call_id"] = said.ToolCallId;
            }

            messages.Add(message);
        }

        var body = new JsonObject
        {
            ["model"] = _settings.Model,
            ["messages"] = messages,
            ["stream"] = true,
        };

        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray([.. request.Tools.Select(tool => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = JsonNode.Parse(tool.Parameters.GetRawText()),
                },
            })]);
        }

        if (_settings.Reasoning is { } effort)
        {
            body["reasoning_effort"] = effort;
        }

        return body;
    }

    private async Task<ModelUnavailable> RefusedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        string said;
        try
        {
            var buffer = new char[ErrorBodyLimit];
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
            said = new string(buffer, 0, await reader.ReadBlockAsync(buffer, cancellationToken));
        }
        catch (Exception failure) when (failure is IOException or HttpRequestException)
        {
            said = string.Empty;
        }

        _log.LogWarning("The language model at {Endpoint} refused a request with {Status}.", _settings.Endpoint, status);

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new ModelUnavailable(
                $"The language model refused the token or the model name `{_settings.Model}` ({status}). "
                + $"The operator checks {ChatSettings.TokenVariable} and {ChatSettings.ModelVariable}."),
            HttpStatusCode.TooManyRequests when said.Contains("token limit", StringComparison.OrdinalIgnoreCase) =>
                new ModelUnavailable(
                    "The inference token has reached its monthly spending cap. It can be raised in the provider's console."),
            HttpStatusCode.TooManyRequests => new ModelUnavailable(
                "The language model is rate limited right now. Try again in a minute."),
            HttpStatusCode.NotFound => new ModelUnavailable(
                $"The language model's address does not answer chat completions ({status}). "
                + $"The operator checks {ChatSettings.UrlVariable}."),
            HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest => new ModelUnavailable(
                $"The language model refused the request ({status}): {Shorten(said)} "
                + "A very long conversation may no longer fit; start a new one."),
            _ => new ModelUnavailable($"The language model failed ({status}). Try again in a moment."),
        };
    }

    private static string Shorten(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= 300 ? line : line[..299] + "…";
    }

    /// <summary>One answer, put together from its pieces.</summary>
    private sealed class Answer
    {
        private readonly StringBuilder _content = new();
        private readonly SortedDictionary<int, (StringBuilder Id, StringBuilder Name, StringBuilder Arguments)> _calls = [];

        public IEnumerable<ModelEvent> Read(JsonNode? chunk, bool whole)
        {
            if (chunk?["choices"] is not JsonArray { Count: > 0 } choices || choices[0] is not JsonObject choice)
            {
                yield break;
            }

            var part = whole ? choice["message"] : choice["delta"];
            if (part is null)
            {
                yield break;
            }

            if ((Text(part["reasoning"]) ?? Text(part["reasoning_content"])) is { Length: > 0 } reasoning)
            {
                yield return new ModelReasoning(reasoning);
            }

            if (Text(part["content"]) is { Length: > 0 } text)
            {
                _content.Append(text);
                yield return new ModelText(text);
            }

            if (part["tool_calls"] is JsonArray calls)
            {
                for (var position = 0; position < calls.Count; position++)
                {
                    if (calls[position] is not JsonObject call)
                    {
                        continue;
                    }

                    var index = call["index"] is JsonValue at && at.TryGetValue<int>(out var given) ? given : position;
                    if (!_calls.TryGetValue(index, out var built))
                    {
                        built = (new StringBuilder(), new StringBuilder(), new StringBuilder());
                        _calls.Add(index, built);
                    }

                    built.Id.Append(Text(call["id"]));
                    built.Name.Append(Text(call["function"]?["name"]));
                    var arguments = call["function"]?["arguments"];
                    built.Arguments.Append(arguments is JsonValue value && value.TryGetValue<string>(out var piece)
                        ? piece
                        : arguments?.ToJsonString());
                }
            }
        }

        public ModelFinished Finished() => new(
            _content.Length == 0 ? null : _content.ToString(),
            [.. _calls.Select(pair => new ChatToolCall(
                pair.Value.Id.Length > 0 ? pair.Value.Id.ToString() : $"call_{pair.Key}",
                pair.Value.Name.ToString(),
                pair.Value.Arguments.Length > 0 ? pair.Value.Arguments.ToString() : "{}"))]);

        private static string? Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }
}
