using System.Runtime.CompilerServices;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.ViewModels.Workout;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class BlockedActivityLabelTests
{
    [Theory]
    [InlineData("RockClimbing", "Workout_Generation_Activity_RockClimbing")]
    [InlineData("Hiit", "Workout_Generation_Activity_Hiit")]
    [InlineData("Cycling", "Workout_Generation_Activity_Cycling")]
    public void Injury_restricted_activity_names_resolve_to_localized_labels(string enumName, string key)
    {
        Assert.Equal(UiTextCatalog.Get(key), StrengthPlanGenerationDisplayMapper.BlockedActivityLabel(enumName));
    }

    [Fact]
    public void Every_restricted_activity_type_resolves_to_a_label_and_never_its_raw_enum_name()
    {
        foreach (var activity in Enum.GetNames<WorkoutActivityType>())
        {
            var label = StrengthPlanGenerationDisplayMapper.BlockedActivityLabel(activity);
            Assert.NotEqual(activity, label);
        }
    }

    [Fact]
    public void Unknown_names_are_returned_unchanged()
    {
        Assert.Equal("Unknown", StrengthPlanGenerationDisplayMapper.BlockedActivityLabel("Unknown"));
    }

    [Fact]
    public void Injury_activity_labels_exist_in_english_and_russian_sources()
    {
        var english = ReadSource("../../src/MuscleCuties.UI/Services/Localization/UiTextCatalog.WorkoutGeneration.cs");
        var russian = ReadSource("../../src/MuscleCuties.UI/Services/Localization/RussianUiText.WorkoutGeneration.cs");
        foreach (var key in new[] { "RockClimbing", "Hiit", "Cycling", "Running", "Swimming", "Yoga", "Walking", "Rowing", "Elliptical", "Mobility", "GentleRecovery" })
        {
            Assert.Contains($"\"Workout_Generation_Activity_{key}\"", english);
            Assert.Contains($"\"Workout_Generation_Activity_{key}\"", russian);
        }
    }

    private static string ReadSource(string relativePath, [CallerFilePath] string callerPath = "")
    {
        var directory = Path.GetDirectoryName(callerPath)!;
        return File.ReadAllText(Path.GetFullPath(Path.Combine(directory, relativePath)));
    }
}
