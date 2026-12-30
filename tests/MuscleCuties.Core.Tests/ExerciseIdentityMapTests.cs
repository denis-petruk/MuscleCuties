using MuscleCuties.Core.Domain.Workout.Planning;
using Xunit;

namespace MuscleCuties.Core.Tests;

// Rows copied from the catalog: public ids 16, 18, 33, 48 and definition ids 18, 20, 38, 48, 55 (ids overlap).
public sealed class ExerciseIdentityMapTests
{
    private static readonly PublicExerciseIdentity[] PublicRows =
    [
        new(16, "ENGINE_121", "Back Squat"),
        new(18, "ENGINE_123", "Leg Press"),
        new(33, "ENGINE_143", "Chest Supported Row"),
        new(48, "ENGINE_163", "Overhead Cable Extension"),
        new(71, "DUMBBELL_ROW", "Dumbbell Row")
    ];

    private static readonly ExerciseDefinitionIdentity[] DefinitionRows =
    [
        new(18, "Back Squat", 121),
        new(20, "Leg Press", 123),
        new(38, "Chest-Supported Row", 143),
        new(48, "Push-Up", 155),
        new(55, "Overhead Cable Extension", 163)
    ];

    private static readonly ExerciseIdentityMap Map = ExerciseIdentityMap.Create(PublicRows, DefinitionRows);

    [Fact]
    public void Legacy_leg_press_set_with_its_recorded_name_credits_leg_press_not_back_squat()
    {
        Assert.Equal(20, Map.DefinitionIdForRecordedPublic(18, "Leg Press"));
    }

    [Fact]
    public void Legacy_set_whose_recorded_name_names_another_exercise_is_not_translated()
    {
        Assert.Null(Map.DefinitionIdForRecordedPublic(18, "Back Squat"));
    }

    [Fact]
    public void Legacy_set_without_a_recorded_name_cannot_be_proven()
    {
        Assert.Null(Map.DefinitionIdForRecordedPublic(18, null));
        Assert.Null(Map.DefinitionIdForRecordedPublic(18, "   "));
    }

    [Fact]
    public void Same_number_in_both_spaces_means_different_exercises_and_is_never_read_as_identity()
    {
        // Public 18 is Leg Press; definition 18 is Back Squat. Neither id may stand for the other.
        Assert.Equal(16, Map.PublicIdForDefinition(18));
        Assert.Equal(20, Map.DefinitionIdForPublic(18));
        Assert.NotEqual(18, Map.DefinitionIdForPublic(18));
    }

    [Fact]
    public void Definition_id_maps_back_to_its_public_id_by_engine_code_not_by_number()
    {
        Assert.Equal(48, Map.PublicIdForDefinition(55));
        Assert.Equal(16, Map.PublicIdForDefinition(18));
        Assert.Null(Map.PublicIdForDefinition(48));
    }

    [Fact]
    public void Chest_Supported_Row_matches_its_definition_despite_the_hyphen()
    {
        Assert.Equal(38, Map.DefinitionIdForPublic(33));
        Assert.Equal(33, Map.PublicIdForDefinition(38));
        Assert.Equal(38, Map.DefinitionIdForRecordedPublic(33, "Chest Supported Row"));
        Assert.Equal(38, Map.DefinitionIdForRecordedPublic(33, "Chest-Supported Row"));
    }

    [Fact]
    public void Public_exercise_without_an_engine_definition_stays_unlinked()
    {
        Assert.Null(Map.DefinitionIdForPublic(71));
        Assert.Null(Map.DefinitionIdForRecordedPublic(71, "Dumbbell Row"));
    }

    [Fact]
    public void Name_disagreement_between_code_partners_leaves_both_unlinked()
    {
        var map = ExerciseIdentityMap.Create(
            [new PublicExerciseIdentity(5, "ENGINE_200", "Cable Curl")],
            [new ExerciseDefinitionIdentity(9, "Hammer Curl", 200)]);
        Assert.Null(map.DefinitionIdForPublic(5));
        Assert.Null(map.PublicIdForDefinition(9));
    }

    [Fact]
    public void Two_definitions_for_one_engine_number_fail_closed()
    {
        var map = ExerciseIdentityMap.Create(
            [new PublicExerciseIdentity(5, "ENGINE_200", "Cable Curl")],
            [new ExerciseDefinitionIdentity(9, "Cable Curl", 200), new ExerciseDefinitionIdentity(10, "Cable Curl", 200)]);
        Assert.Null(map.DefinitionIdForPublic(5));
    }

    [Fact]
    public void Stored_public_id_whose_recorded_name_is_its_public_name_reads_as_public()
    {
        Assert.Equal(18, Map.PublicIdForRecordedStoredId(18, "Leg Press", "Back Squat"));
    }

    [Fact]
    public void Stored_definition_id_whose_recorded_name_is_its_definition_name_reads_as_its_public_mirror()
    {
        // Definition 20 is Leg Press and links to public 18. Public 20 does not exist, so the set can only be a definition row.
        Assert.Equal(18, Map.PublicIdForRecordedStoredId(20, "Leg Press", "Leg Press"));
    }

    [Fact]
    public void Stored_id_whose_recorded_name_matches_no_reading_is_not_credited()
    {
        Assert.Null(Map.PublicIdForRecordedStoredId(18, "Push-Up", "Back Squat"));
    }

    [Fact]
    public void Recorded_name_of_a_definition_reads_as_that_definition_mirror_not_as_the_public_with_the_same_number()
    {
        // Public 18 is Leg Press, but the recorded name Back Squat is definition 18's, whose public mirror is 16.
        Assert.Equal(16, Map.PublicIdForRecordedStoredId(18, "Back Squat", "Back Squat"));
    }

    [Fact]
    public void Both_readings_matching_but_pointing_at_different_public_ids_are_ambiguous_and_not_credited()
    {
        // The recorded name matches public 18 (Leg Press) and the definition name given (Leg Press), but the
        // definition id 18 mirrors public 16, so the two readings point at different exercises.
        Assert.Null(Map.PublicIdForRecordedStoredId(18, "Leg Press", "Leg Press"));
    }

    [Fact]
    public void Empty_map_translates_nothing()
    {
        Assert.Null(ExerciseIdentityMap.Empty.DefinitionIdForPublic(18));
        Assert.Null(ExerciseIdentityMap.Empty.PublicIdForDefinition(20));
    }
}
