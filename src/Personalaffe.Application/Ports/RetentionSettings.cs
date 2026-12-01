using System.Globalization;

namespace Personalaffe.Application.Ports;

/// <summary>
/// How long this instance keeps deleted lasting content recoverable
/// (<c>docs/operations.md</c>).
/// </summary>
/// <remarks>
/// <para>
/// <strong>The Scratchpad has no period here.</strong> Nothing in it expires:
/// an entry stays until it is deleted or the owner runs a Cleanup
/// (<c>CleanUpTheScratchpad</c>), so there is no number for an operator to set.
/// </para>
/// <para>
/// The operator's to change for their instance and not a setting in the
/// workspace: an owner who wants something gone sooner deletes it, which is a
/// verb they already have. One more screen for a number almost nobody changes
/// is one more thing to get wrong.
/// </para>
/// <para>
/// Days and not a duration spelling. A retention measured in hours is a Trash
/// that empties while somebody is at lunch, and one measured in years is a
/// backup by another name.
/// </para>
/// </remarks>
public sealed record RetentionSettings(TimeSpan Trash)
{
    public const string Variable = "PERSONALAFFE_TRASH_RETENTION";

    public const int DefaultDays = 30;

    public const int MinimumDays = 1;

    public const int MaximumDays = 3650;

    public static RetentionSettings Default { get; } = new(TimeSpan.FromDays(DefaultDays));

    public static RetentionSettings FromVariables(string? days) => new(Period(Variable, days, DefaultDays));

    /// <summary>How the Trash's period reads in a log line and to an operator.</summary>
    public string Described() =>
        $"{Trash.TotalDays.ToString("0", CultureInfo.InvariantCulture)} days";

    private static TimeSpan Period(string variable, string? days, int fallback)
    {
        var chosen = (days ?? string.Empty).Trim();

        if (chosen.Length == 0)
        {
            return TimeSpan.FromDays(fallback);
        }

        if (!int.TryParse(chosen, NumberStyles.None, CultureInfo.InvariantCulture, out var whole))
        {
            throw new ArgumentException($"{variable} is a whole number of days.");
        }

        if (whole is < MinimumDays or > MaximumDays)
        {
            throw new ArgumentException(
                $"{variable} is between {MinimumDays} and {MaximumDays} days.");
        }

        return TimeSpan.FromDays(whole);
    }
}
