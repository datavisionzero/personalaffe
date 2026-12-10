using System.Text.Json;
using Personalaffe.Domain.Chat;

namespace Personalaffe.Application.Ports;

/// <summary>
/// The language model the chat talks to (<c>docs/chat.md</c>): one request,
/// answered as a stream of what the model is writing.
/// </summary>
public interface IChatModel
{
    /// <summary>Whether the operator configured one. Without one there is no chat.</summary>
    bool Configured { get; }

    /// <summary>The model's name, as the operator configured it.</summary>
    string? Model { get; }

    /// <summary>
    /// Sends the conversation so far and streams the answer. The last event is
    /// always one <see cref="ModelFinished"/>.
    /// </summary>
    /// <exception cref="ModelUnavailable">The provider refused or did not answer.</exception>
    IAsyncEnumerable<ModelEvent> StreamAsync(ModelRequest request, CancellationToken cancellationToken);
}

/// <summary>What one request to the model says.</summary>
public sealed record ModelRequest(
    string Instructions,
    IReadOnlyList<ModelMessage> Messages,
    IReadOnlyList<ModelTool> Tools);

/// <summary>One message as the model is shown it.</summary>
public sealed record ModelMessage(
    ChatRole Role,
    string? Content,
    IReadOnlyList<ChatToolCall>? ToolCalls = null,
    string? ToolCallId = null);

/// <summary>A tool the model may call: its name, what it does and its JSON Schema.</summary>
public sealed record ModelTool(string Name, string Description, JsonElement Parameters);

/// <summary>Something the model said while answering.</summary>
public abstract record ModelEvent;

/// <summary>More of the answer's text.</summary>
public sealed record ModelText(string Text) : ModelEvent;

/// <summary>More of what the model reasoned before answering, where it says.</summary>
public sealed record ModelReasoning(string Text) : ModelEvent;

/// <summary>The whole answer: its text and the tools it asked for.</summary>
public sealed record ModelFinished(string? Content, IReadOnlyList<ChatToolCall> ToolCalls) : ModelEvent;

/// <summary>
/// The provider refused the request or did not answer it. The message is
/// written for the owner and carries nothing from the conversation.
/// </summary>
public sealed class ModelUnavailable(string message, Exception? inner = null) : Exception(message, inner);
