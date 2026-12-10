using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Personalaffe.Application.Ports;
using Personalaffe.Domain.Chat;

namespace Personalaffe.IntegrationTests;

/// <summary>
/// A language model that says what the test scripted, one answer per request,
/// and remembers every request it was sent.
/// </summary>
/// <remarks>
/// What these tests are about is the instance around the model — what it
/// stores, which tools it offers, as whom they run — and not a provider's
/// wire format, which <c>InferenceApiTests</c> has to itself.
/// </remarks>
internal sealed class AFakeModel(params AFakeModel.Answer[] script) : IChatModel
{
    private readonly ConcurrentQueue<Answer> _script = new(script);

    public sealed record Answer(string? Text, params ChatToolCall[] Calls)
    {
        public Exception? Failure { get; init; }
    }

    public List<ModelRequest> Requests { get; } = [];

    public bool Configured { get; init; } = true;

    public string? Model => Configured ? "a-fake-model" : null;

    public static Answer Says(string text) => new(text);

    public static Answer Calls(string name, string arguments) =>
        new(null, new ChatToolCall($"call_{Guid.NewGuid():n}", name, arguments));

    public static Answer Fails(string message) => new(null) { Failure = new ModelUnavailable(message) };

    public void Then(params Answer[] answers)
    {
        foreach (var answer in answers)
        {
            _script.Enqueue(answer);
        }
    }

    public async IAsyncEnumerable<ModelEvent> StreamAsync(
        ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }

        if (!_script.TryDequeue(out var answer))
        {
            throw new InvalidOperationException("The fake model was asked more often than the test scripted.");
        }

        if (answer.Failure is not null)
        {
            throw answer.Failure;
        }

        await Task.Yield();
        yield return new ModelReasoning("thinking");

        if (answer.Text is { } text)
        {
            // In two pieces, the way a stream delivers it.
            var half = text.Length / 2;
            yield return new ModelText(text[..half]);
            yield return new ModelText(text[half..]);
        }

        yield return new ModelFinished(answer.Text, answer.Calls);
    }
}
