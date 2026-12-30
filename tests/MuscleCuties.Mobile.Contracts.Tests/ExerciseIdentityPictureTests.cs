using MuscleCuties.UI.Models.UI.Workout;
using MuscleCuties.UI.Services.Exercise;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

// Definition 48 is Push-Up (engine 155), whose public catalog id is 42. Public 48 is Overhead Cable Extension,
// which is definition 55. A planner id used as a public id therefore shows the wrong picture.
public sealed class ExerciseIdentityPictureTests
{
    private const int PushUpDefinitionId = 48;
    private const int PushUpPublicId = 42;
    private const int OverheadCablePublicId = 48;

    [Fact]
    public void Both_compared_exercises_have_their_own_pictures_so_the_checks_below_are_not_vacuous()
    {
        Assert.NotNull(ExerciseAssetMap.Find(PushUpPublicId));
        Assert.NotNull(ExerciseAssetMap.Find(OverheadCablePublicId));
        Assert.NotEqual(ExerciseTileArt.ForExercise(PushUpPublicId), ExerciseTileArt.ForExercise(OverheadCablePublicId));
    }

    [Fact]
    public void Preview_slot_draws_the_picture_of_its_public_id_not_of_its_definition_id()
    {
        var slot = Slot(PushUpDefinitionId, PushUpPublicId);
        var row = Assert.Single(StrengthPlanSessionDisplay.From(Session(slot)).Slots);

        Assert.Equal(ExerciseTileArt.ForExercise(PushUpPublicId), row.Picture);
        Assert.NotEqual(ExerciseTileArt.ForExercise(PushUpDefinitionId), row.Picture);
    }

    [Fact]
    public void Preview_slot_without_a_public_id_shows_no_neighbouring_picture()
    {
        var slot = Slot(PushUpDefinitionId, publicExerciseId: null);
        var row = Assert.Single(StrengthPlanSessionDisplay.From(Session(slot)).Slots);

        Assert.Null(row.Picture);
    }

    [Fact]
    public void Exclusion_option_draws_its_public_picture_and_an_unlinked_one_shows_the_plain_figure()
    {
        Assert.Equal(ExerciseTileArt.ForExercise(PushUpPublicId),
            new WorkoutExerciseExclusionOptionItem(PushUpDefinitionId, PushUpPublicId, "Push-Up").Picture);
        Assert.Equal(ExerciseTileArt.ForExercise(0),
            new WorkoutExerciseExclusionOptionItem(PushUpDefinitionId, null, "Push-Up").Picture);
        Assert.NotEqual(ExerciseTileArt.ForExercise(PushUpDefinitionId),
            new WorkoutExerciseExclusionOptionItem(PushUpDefinitionId, null, "Push-Up").Picture);
    }

    [Fact]
    public void Swap_option_draws_its_public_picture_and_keeps_the_definition_id_for_the_swap()
    {
        var option = new ExerciseSwapOption { ExerciseId = PushUpDefinitionId, PublicExerciseId = PushUpPublicId };

        Assert.Equal(PushUpDefinitionId, option.ExerciseId);
        Assert.Equal(ExerciseTileArt.ForExercise(PushUpPublicId), option.Picture);
    }

    private static StrengthPlanSlotOutputV020 Slot(int definitionId, int? publicExerciseId) =>
        new("v2-push-0", 2, true, 0, false, definitionId, "Push-Up", null, "v", 3, 8, 12, 2, 90, [])
        {
            PublicExerciseId = publicExerciseId
        };

    private static StrengthPlanPreviewSessionV020 Session(StrengthPlanSlotOutputV020 slot) =>
        new("MC-V2", "v", 0, 30m, [slot], [], new Dictionary<string, string>(), DayOfWeek.Monday);
}
