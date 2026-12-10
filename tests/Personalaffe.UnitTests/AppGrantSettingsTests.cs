using Personalaffe.Application.Ports;

namespace Personalaffe.UnitTests;

public sealed class AppGrantSettingsTests
{
    [Theory]
    [InlineData(null, 90)]
    [InlineData("", 90)]
    [InlineData(" 30 ", 30)]
    [InlineData("1", 1)]
    [InlineData("3650", 3650)]
    public void Unset_is_ninety_days_and_a_whole_number_is_taken(string? value, int days) =>
        Assert.Equal(TimeSpan.FromDays(days), AppGrantSettings.FromVariables(value).Idle);

    [Theory]
    [InlineData("0", "is between 1 and 3650 days.")]
    [InlineData("3651", "is between 1 and 3650 days.")]
    [InlineData("-5", "is a whole number of days.")]
    [InlineData("90d", "is a whole number of days.")]
    public void Anything_else_stops_the_start_naming_the_variable(string value, string said)
    {
        var refusal = Assert.Throws<ArgumentException>(() => AppGrantSettings.FromVariables(value));
        Assert.Equal($"{AppGrantSettings.Variable} {said}", refusal.Message);
    }
}
