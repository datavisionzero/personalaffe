namespace Personalaffe.Application.Ports;

/// <summary>
/// What the operator decides about the chat (<c>docs/chat.md</c>): which
/// language model it talks to, where, and with which key.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Off unless a token is set.</strong> The chat sends what the owner
/// writes, and what the assistant reads in the workspace to answer it, to the
/// provider. An instance that is not supposed to talk to anybody but its owner
/// is the default, and a key in the environment is the operator saying
/// otherwise.
/// </para>
/// <para>
/// <strong>The provider is an address, not a choice from a list.</strong> The
/// default is Hetzner's Inference API, which speaks the OpenAI chat completions
/// protocol; any endpoint that speaks it too — a model on the owner's own
/// machine included — is the same three variables with other values.
/// </para>
/// <para>
/// The token is never printed. <see cref="Described"/> is what may be.
/// </para>
/// </remarks>
public sealed record ChatSettings(Uri Endpoint, string? Token, string Model, string? Reasoning)
{
    public const string TokenVariable = "PERSONALAFFE_CHAT_TOKEN";

    public const string UrlVariable = "PERSONALAFFE_CHAT_URL";

    public const string ModelVariable = "PERSONALAFFE_CHAT_MODEL";

    public const string ReasoningVariable = "PERSONALAFFE_CHAT_REASONING";

    /// <summary>Hetzner's Inference API, OpenAI-compatible.</summary>
    public const string DefaultUrl = "https://inference.hetzner.com/v1";

    /// <summary>A model that the default provider serves and that calls tools.</summary>
    public const string DefaultModel = "zai-org/GLM-5.3";

    private static readonly string[] ReasoningLevels =
        ["none", "minimal", "low", "medium", "high", "xhigh", "max"];

    public static ChatSettings Off { get; } = new(new Uri(DefaultUrl), null, DefaultModel, null);

    /// <summary>Whether there is a chat at all.</summary>
    public bool Enabled => Token is not null;

    public static ChatSettings FromVariables(
        string? token, string? url = null, string? model = null, string? reasoning = null)
    {
        var key = (token ?? string.Empty).Trim();
        var named = (model ?? string.Empty).Trim();
        var effort = (reasoning ?? string.Empty).Trim().ToLowerInvariant();

        if (effort.Length > 0 && !ReasoningLevels.Contains(effort))
        {
            throw new ArgumentException(
                $"{ReasoningVariable} is one of {string.Join(", ", ReasoningLevels)}, or unset for the model's own default.");
        }

        return new ChatSettings(
            Address(url),
            key.Length == 0 ? null : key,
            named.Length == 0 ? DefaultModel : named,
            effort.Length == 0 ? null : effort);
    }

    /// <summary>How this reads in a log line and to an operator.</summary>
    public string Described() => Enabled ? $"{Model} at {Endpoint}" : "switched off";

    /// <summary>Never the token: a record would otherwise print every member.</summary>
    public override string ToString() => Described();

    private static Uri Address(string? url)
    {
        var chosen = (url ?? string.Empty).Trim().TrimEnd('/');
        if (chosen.Length == 0)
        {
            chosen = DefaultUrl;
        }

        // Plain HTTP only to this machine: the token and everything the owner
        // says travel on this connection.
        if (!Uri.TryCreate(chosen + "/", UriKind.Absolute, out var endpoint)
            || !(endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback))
            || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment)
            || !string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new ArgumentException(
                $"{UrlVariable} is the https address of an OpenAI-compatible API, such as {DefaultUrl}.");
        }

        return endpoint;
    }
}
