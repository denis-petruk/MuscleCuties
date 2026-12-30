using System.Globalization;
using MuscleCuties.UI.Services.Formatting;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>"Member since" names the month in the app's language, not a fixed one.</summary>
public sealed class SinceMonthTests
{
    [Theory]
    [InlineData("en-US", 12, "Dec 2026")]
    [InlineData("ru-RU", 12, "декабря 2026")]
    [InlineData("ru-RU", 3, "марта 2026")]
    [InlineData("ru-RU", 5, "мая 2026")]
    public void Month_follows_the_app_culture(string culture, int month, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(expected, DisplayFormat.SinceMonth(new DateTime(2026, month, 1)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("en-US", "T")]
    [InlineData("ru-RU", "Вт")]
    public void WeekStripDayNamesCanBeToldApart(string culture, string expected)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            Assert.Equal(expected, DisplayFormat.DayOfWeekInitial(new DateTime(2026, 12, 22)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }
}
