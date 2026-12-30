using MuscleCuties.Core.Domain.Workout;
using MuscleCuties.Core.Models.Enums.Workout;
using Xunit;

namespace MuscleCuties.Core.Tests;

public sealed class ExerciseLoadedAreasTests
{
    [Fact]
    public void The_table_on_the_phone_is_the_reviewed_catalog()
    {
        foreach (var row in CatalogAuditFixture.Definitions.Values)
            Assert.Equal((InjuryFlag)row.Contraindications, ExerciseLoadedAreas.Reviewed[row.Name]);
        Assert.Equal(CatalogAuditFixture.Definitions.Count, ExerciseLoadedAreas.Reviewed.Count);
    }

    [Theory]
    [InlineData("Goblet Squat", InjuryFlag.Knee, true)]
    [InlineData("Seated Leg Curl", InjuryFlag.Knee, true)]
    [InlineData("Lying Leg Curl", InjuryFlag.Knee, true)]
    [InlineData("Dead Bug", InjuryFlag.Knee, false)]
    [InlineData("Chest Supported Row", InjuryFlag.LowBack, false)]
    [InlineData("Dumbbell Row", InjuryFlag.LowBack, true)]
    [InlineData("Something new", InjuryFlag.Hip, true)]
    [InlineData("Something new", InjuryFlag.None, false)]
    public void Only_exercises_that_load_the_area_match_and_an_unknown_one_is_left_out(string name, InjuryFlag area, bool loads) =>
        Assert.Equal(loads, ExerciseLoadedAreas.Loads(name, area));
}
