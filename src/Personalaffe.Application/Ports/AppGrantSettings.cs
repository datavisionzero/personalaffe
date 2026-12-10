using System.Globalization;

namespace Personalaffe.Application.Ports;

/// <summary>
/// How long an app signed in through the built-in issuer stays signed in without
/// being used (<c>docs/operations.md</c>, "Connecting the Android app").
/// </summary>
/// <remarks>
/// <para>
/// A sliding period, unlike the fixed thirty days an MCP grant has: every
/// refresh moves the end to this far after it. A phone that is used keeps its
/// sign-in; one that sits in a drawer for longer than this has to ask the owner
/// again. Revoking it under Settings → Agent access ends it at once either way.
/// </para>
/// <para>
/// Whole days, like the Trash's period, and for the same reason: an hour-scale
/// value would sign the app out during a weekend, and nobody needs a sign-in
/// measured in years.
/// </para>
/// </remarks>
public sealed record AppGrantSettings(TimeSpan Idle)
{
    public const string Variable = "PERSONALAFFE_APP_SIGN_IN_DAYS";

    public const int DefaultDays = 90;

    public const int MinimumDays = 1;

    public const int MaximumDays = 3650;

    public static AppGrantSettings Default { get; } = new(TimeSpan.FromDays(DefaultDays));

    public static AppGrantSettings FromVariables(string? days)
    {
        var chosen = (days ?? string.Empty).Trim();

        if (chosen.Length == 0)
        {
            return Default;
        }

        if (!int.TryParse(chosen, NumberStyles.None, CultureInfo.InvariantCulture, out var whole))
        {
            throw new ArgumentException($"{Variable} is a whole number of days.");
        }

        if (whole is < MinimumDays or > MaximumDays)
        {
            throw new ArgumentException($"{Variable} is between {MinimumDays} and {MaximumDays} days.");
        }

        return new AppGrantSettings(TimeSpan.FromDays(whole));
    }
}
