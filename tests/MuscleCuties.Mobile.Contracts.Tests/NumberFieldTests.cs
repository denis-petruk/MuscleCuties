using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MuscleCuties.UI.Services.Formatting;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Typing into a number field replaces the number: "40" typed over "0" is 40, never 400.</summary>
public sealed class NumberFieldTests
{
    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, "WorkingSet1Weight", true)]
    [InlineData(false, "WorkoutNote", false)]
    // A code is typed digit by digit, so a tap in it keeps what is there.
    [InlineData(true, "OtpEntry", false)]
    [InlineData(true, "RecoveryOtpEntry", false)]
    [InlineData(true, "FoodBarcodeEntry", false)]
    public void Every_number_field_is_replaced_and_no_code_is(bool numeric, string? automationId, bool replaced) =>
        Assert.Equal(replaced, NumberField.IsReplacedByTyping(numeric, automationId));

    /// <summary>The rule sits in the shared entry handler, so it needs the numeric keyboard and nothing else.</summary>
    [Theory]
    [InlineData("Pages/Workout/WorkoutSessionPage.xaml")]
    [InlineData("Pages/Workout/WorkoutHistoryPage.xaml")]
    [InlineData("Controls/Nutrition/FoodLogManualEditorView.xaml")]
    [InlineData("Controls/Nutrition/MealEditorModal.xaml")]
    public void Weight_reps_and_gram_fields_ask_for_the_number_keyboard(string file)
    {
        var fields = XDocument.Load(Path.Combine(Ui(), file)).Descendants().Where(item => item.Name.LocalName == "Entry")
            .Where(item => new[] { "Weight", "Reps", "Rir", "Grams" }
                .Any(word => ((string?)item.Attribute("Text"))?.Contains(word, StringComparison.Ordinal) == true)).ToList();
        Assert.NotEmpty(fields);
        Assert.All(fields, field => Assert.Equal("Numeric", (string?)field.Attribute("Keyboard")));
    }

    private static string Ui([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "MuscleCuties.UI"));
}
