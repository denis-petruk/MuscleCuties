using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Session.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>One tap completes one set.</summary>
public sealed partial class WorkoutSessionWorkflowTests
{
    private static WorkoutExerciseDetailDto Strength(int id, string name, double weight = 40, int sets = 2,
        int warmups = 0, bool unilateral = false, string? equipment = null) =>
        new(id, id + 100, name, "STRENGTH", false, Enumerable.Range(1, warmups + sets)
            .Select(number => new WorkoutSetDetailDto(number, number <= warmups ? weight / 2 : weight, 8, null,
                number <= warmups, 90)).ToArray())
        {
            PlannedSets = sets, PlannedWarmUpSets = warmups, UsesWeight = true, IsUnilateral = unilateral,
            InspectionEquipment = equipment ?? "Machine", LoggedSetsText = sets.ToString(CultureInfo.InvariantCulture),
            LoggedRepsText = "8", LoggedWeightText = weight.ToString(CultureInfo.InvariantCulture)
        };

    private static async Task<(WorkoutSessionViewModel Page, SessionFake Session, SetClock Clock)> LiveAsync(
        params WorkoutExerciseDetailDto[] exercises)
    {
        var session = new SessionFake
        {
            Existing = Snapshot(), Detail = new WorkoutSessionDetailDto(7, "Synthetic", "", "", false, exercises, [])
        };
        var clock = new SetClock();
        var page = CreateViewModel(session, clock: clock);
        await page.LoadSession(7);
        await page.ResumeSessionCommand.ExecuteAsync(null);
        return (page, session, clock);
    }

    [Fact]
    public async Task The_what_to_do_now_line_names_the_reps_and_the_weight()
    {
        var (page, _, _) = await LiveAsync(Strength(1, "Leg press", weight: 40, sets: 2));
        using var _ = page;

        Assert.Equal("Workout_Live_DoNowWeightFormat:8,40", page.LiveDoNowText);
    }

    private static WorkoutExerciseLogDto OnlyLog(SessionFake session) => Assert.Single(Assert.Single(session.Saves).Exercises!);

    [Fact]
    public async Task Completing_a_middle_set_sends_nothing_rests_and_shows_the_next_set()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var _ = page;
        Assert.Equal("Workout_Bloom_LiveSetFormat:1,2", page.LiveSetHeading);
        Assert.Equal("Workout_Bloom_LiveCompleteSetFormat:1", page.LiveCompleteSetText);
        var exercise = page.CurrentExercise!;

        await page.TapAsync(clock);

        Assert.Empty(session.Saves);
        Assert.Same(exercise, page.CurrentExercise);
        Assert.False(exercise.IsLogged);
        Assert.Equal([true, false], exercise.Sets.Select(set => set.IsCompleted));
        Assert.Equal([0.5, 0], page.ExerciseProgress.Select(part => part.SetsDone));
        Assert.Equal([false, true], exercise.Sets.Select(set => set.IsActive));
        Assert.Same(exercise.Sets[1], page.ActiveSet);
        Assert.True(page.IsRestTimerRunning);
        Assert.Equal("Workout_Bloom_LiveSetFormat:2,2", page.LiveSetHeading);
        Assert.Equal("Workout_Bloom_LiveCompleteSetFormat:2", page.LiveCompleteSetText);

        await page.TapAsync(clock);

        Assert.Equal((1, 2, 8), (OnlyLog(session).WorkoutDayExerciseId, OnlyLog(session).CompletedSets, OnlyLog(session).CompletedReps));
        Assert.True(exercise.IsLogged);
        Assert.Equal("Row", page.CurrentExercise!.Name);
    }

    [Fact]
    public async Task The_next_set_starts_with_the_values_just_used_unless_it_has_its_own()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press", sets: 3), Strength(2, "Row"));
        using var _ = page;
        var sets = page.CurrentExercise!.Sets;
        sets[2].RepsInput = "5";
        sets[0].WeightInput = "42.5";
        sets[0].RepsInput = "10";

        await page.TapAsync(clock);
        Assert.Equal(("42.5", "10"), (sets[1].WeightInput, sets[1].RepsInput));
        await page.TapAsync(clock);
        Assert.Equal(("40", "5"), (sets[2].WeightInput, sets[2].RepsInput));
        await page.TapAsync(clock);

        Assert.Equal([new ObservedSetRecord(1, 10, 42.5m), new(2, 10, 42.5m), new(3, 5, 40m)],
            OnlyLog(session).ObservedSets!);
    }

    [Fact]
    public async Task Each_side_of_a_one_sided_set_is_carried_and_stepped()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Lunge", unilateral: true), Strength(2, "Row"));
        using var _ = page;
        await page.TapAsync(clock);
        Assert.Equal("Workout_Session_SideRepsRequired", page.InputValidationText);
        var sets = page.CurrentExercise!.Sets;
        Assert.False(sets[0].IsCompleted);

        (sets[0].LeftSideRepsInput, sets[0].RightSideRepsInput) = ("8", "7");
        page.StepRepsCommand.Execute("1");
        await page.TapAsync(clock);
        Assert.Equal(("9", "8"), (sets[1].LeftSideRepsInput, sets[1].RightSideRepsInput));
        await page.TapAsync(clock);

        Assert.All(OnlyLog(session).ObservedSets!, set => Assert.Equal((9, 8), (set.LeftSideReps, set.RightSideReps)));
    }

    [Fact]
    public async Task Warmups_are_completed_in_order_and_never_saved()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press", sets: 1, warmups: 2), Strength(2, "Row"));
        using var _ = page;
        Assert.Equal("Workout_Session_WarmupSetFormat:1", page.LiveSetHeading);
        Assert.Equal("Workout_Live_CompleteWarmupFormat:1", page.LiveCompleteSetText);
        Assert.Equal("Workout_Live_RestThenWarmupFormat:90,2", page.LiveRestAfterSetText);

        await page.TapAsync(clock);
        Assert.Equal("Workout_Live_CompleteWarmupFormat:2", page.LiveCompleteSetText);
        await page.StopRestTimerCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Live_RestThenSetFormat:90,1", page.LiveRestAfterSetText);
        await page.TapAsync(clock);
        Assert.Equal("40", page.ActiveSet!.WeightInput);
        Assert.Empty(session.Saves);
        await page.TapAsync(clock);

        Assert.Equal((1, (float?)40), (OnlyLog(session).CompletedSets, OnlyLog(session).WeightKg));
    }

    [Fact]
    public async Task The_line_under_the_button_names_what_really_follows()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var __ = page;
        // Started from the second movement: the first one still follows it.
        page.JumpToExerciseCommand.Execute(1);
        Assert.Equal("Workout_Live_RestThenSetFormat:90,2", page.LiveRestAfterSetText);
        await page.TapAsync(clock);
        await page.StopRestTimerCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Bloom_LiveRestThenFormat:90,Leg press", page.LiveRestAfterSetText);
        await page.TapAsync(clock);
        Assert.Equal("Leg press", page.CurrentExercise!.Name);
        await page.StopRestTimerCommand.ExecuteAsync(null);
        Assert.Equal("Workout_Live_RestThenSetFormat:90,2", page.LiveRestAfterSetText);
        await page.TapAsync(clock);
        await page.StopRestTimerCommand.ExecuteAsync(null);
        Assert.False(page.ShowsRestPromise);
        Assert.Empty(page.LiveRestAfterSetText);
        await page.TapAsync(clock);
        Assert.False(page.IsExerciseFlow);
        Assert.False(page.IsRestTimerVisible);
    }

    [Fact]
    public async Task Completed_sets_survive_a_jump_and_a_pause()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var _ = page;
        await page.TapAsync(clock);
        page.JumpToExerciseCommand.Execute(1);
        Assert.Equal("Workout_Bloom_LiveSetFormat:1,2", page.LiveSetHeading);
        page.JumpToExerciseCommand.Execute(0);
        await page.PauseWorkoutCommand.ExecuteAsync(null);
        await page.ResumeSessionCommand.ExecuteAsync(null);

        Assert.Equal("Leg press", page.CurrentExercise!.Name);
        Assert.Equal("Workout_Bloom_LiveSetFormat:2,2", page.LiveSetHeading);
        Assert.Empty(session.Saves);
    }

    [Fact]
    public async Task Skipping_saves_the_completed_sets_and_only_those()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press", sets: 3), Strength(2, "Row"));
        using var _ = page;
        await page.TapAsync(clock);
        await page.SkipExerciseCommand.ExecuteAsync(null);

        Assert.Equal(new ObservedSetRecord(1, 8, 40m), Assert.Single(OnlyLog(session).ObservedSets!));
        Assert.Equal("Row", page.CurrentExercise!.Name);

        // Nothing was done here, so nothing is saved.
        await page.SkipExerciseCommand.ExecuteAsync(null);
        Assert.Single(session.Saves);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stopping_early_saves_the_completed_sets_before_the_finish(bool pain)
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press", sets: 3), Strength(2, "Row"));
        using var _ = page;
        await page.TapAsync(clock);
        await page.TapAsync(clock);
        if (pain)
        {
            await page.ReportPainCommand.ExecuteAsync(null);
            Assert.Empty(session.Saves);
        }
        page.AbandonPlannedSession();
        Assert.Equal(("2", "1"), (page.StopSetsText, page.StopExercisesText));

        await page.StopAndSaveCommand.ExecuteAsync(null);

        Assert.Equal((1, 2), (OnlyLog(session).WorkoutDayExerciseId, OnlyLog(session).ObservedSets!.Count));
        Assert.Single(session.Finishes);
        Assert.Empty(session.Abandons);
    }

    [Fact]
    public async Task Sets_that_did_not_arrive_keep_the_workout_open_for_a_retry()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var _ = page;
        await page.TapAsync(clock);
        session.PendingLog = new();
        session.PendingLog.SetException(new HttpRequestException("offline"));
        await page.StopAndSaveCommand.ExecuteAsync(null);
        Assert.True(page.IsSaveFailed);
        Assert.Empty(session.Finishes);

        session.PendingLog = null;
        await page.CompleteSessionCommand.ExecuteAsync(null);

        Assert.Equal(2, session.Saves.Count);
        Assert.Single(Assert.Single(session.Saves[1].Exercises!).ObservedSets!);
        Assert.Single(session.Finishes);
    }

    [Fact]
    public async Task A_double_tap_completes_one_set_and_a_later_tap_the_next()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press", sets: 3), Strength(2, "Row"));
        using var _ = page;
        await page.TapAsync(clock);
        await page.NextExerciseCommand.ExecuteAsync(null);
        Assert.Equal(1, page.CurrentExercise!.Sets.Count(set => set.IsCompleted));

        clock.Pass(0.7);
        await page.NextExerciseCommand.ExecuteAsync(null);
        Assert.Equal(2, page.CurrentExercise.Sets.Count(set => set.IsCompleted));
        await page.TapAsync(clock);
        await page.NextExerciseCommand.ExecuteAsync(null);

        // The second half of the double tap never reaches the next movement.
        Assert.Equal("Row", page.CurrentExercise.Name);
        Assert.DoesNotContain(page.CurrentExercise.Sets, set => set.IsCompleted);
        Assert.Single(session.Saves);
    }

    [Fact]
    public async Task A_movement_without_a_loaded_kit_logs_a_zero_weight_at_once_without_a_question()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Lunges", weight: 0, equipment: "None"), Strength(2, "Row", equipment: "Machine"));
        using var _ = page;
        await page.TapAsync(clock);
        Assert.True(page.CurrentExercise!.Sets[0].IsCompleted);
        Assert.Empty(page.InputValidationText);
    }

    [Fact]
    public async Task The_weight_hint_lifts_for_top_reps_plus_reps_left_and_matches_the_one_instruction_line()
    {
        var (page, _, clock) = await LiveAsync(
            Strength(1, "Leg press", equipment: "Machine") with
            {
                MinRepetitions = 8, MaxRepetitions = 8, TargetRir = 4,
                RequiresInitialCalibration = true, LoggedWeightText = ""
            },
            Strength(2, "Row"));
        using var _ = page;
        Assert.Equal("Workout_Live_InstructionExactFormat:8,4", page.CurrentExercise!.InstructionText);
        Assert.Equal(12, page.CurrentExercise.RepsToFail);
        Assert.Equal("Workout_Live_PickWeightHintFormat:12", page.LiveWeightHintText);
        Assert.False(page.IsWeightHintAnswered);

        page.ActiveSet!.WeightFieldText = "40";
        Assert.True(page.IsWeightHintAnswered);
        page.ActiveSet!.WeightFieldText = "";
        Assert.False(page.IsWeightHintAnswered);

        var before = page.ActiveSet!.WeightKg;
        // Quick taps on "+" all count only if the button stays where it is, so the hint above it must stay too.
        page.StepWeightCommand.Execute("2.5");
        page.StepWeightCommand.Execute("2.5");
        Assert.Equal((before + 5).ToString("0.##"), page.ActiveSet!.WeightInput);
        Assert.Equal("Workout_Live_PickWeightHintFormat:12", page.LiveWeightHintText);
        Assert.True(page.IsWeightHintAnswered);
    }

    [Fact]
    public async Task Zero_weight_is_asked_about_once_and_the_second_tap_accepts_it()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press", weight: 0, equipment: "Machine"), Strength(2, "Row"));
        using var _ = page;
        var sets = page.CurrentExercise!.Sets;
        await page.TapAsync(clock);
        Assert.False(sets[0].IsCompleted);
        Assert.Equal("Workout_Live_AddWeightFirst", page.InputValidationText);
        Assert.False(page.IsRestTimerVisible);

        await page.TapAsync(clock);
        Assert.True(sets[0].IsCompleted);
        Assert.Empty(page.InputValidationText);
        await page.TapAsync(clock);

        Assert.Equal((2, (float?)0), (OnlyLog(session).CompletedSets, OnlyLog(session).WeightKg));
    }

    [Fact]
    public async Task A_weight_answers_the_question_and_a_new_zero_is_asked_about_again()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Leg press", weight: 0, equipment: "Machine"), Strength(2, "Row"));
        using var __ = page;
        var set = page.CurrentExercise!.Sets[0];
        await page.TapAsync(clock);
        page.StepWeightCommand.Execute("2.5");
        Assert.Empty(page.InputValidationText);
        page.StepWeightCommand.Execute("-2.5");
        await page.TapAsync(clock);
        Assert.False(set.IsCompleted);
        set.WeightInput = "20";
        await page.TapAsync(clock);
        Assert.True(set.IsCompleted);
        Assert.Equal("20", page.ActiveSet!.WeightInput);
    }

    [Fact]
    public async Task An_empty_weight_accepted_as_zero_is_saved_as_zero()
    {
        var (page, session, clock) = await LiveAsync(
            Strength(1, "Leg press", equipment: "Machine") with { RequiresInitialCalibration = true, LoggedWeightText = "" }, Strength(2, "Row"));
        using var _ = page;
        Assert.Empty(page.CurrentExercise!.Sets[0].WeightInput);
        page.CurrentExercise.Sets[1].WeightInput = "30";
        await page.TapAsync(clock);
        Assert.Equal("Workout_Live_AddWeightFirst", page.InputValidationText);
        await page.TapAsync(clock);
        await page.SkipExerciseCommand.ExecuteAsync(null);
        Assert.Equal(0m, Assert.Single(OnlyLog(session).ObservedSets!).LoadKg);
    }

    [Fact]
    public async Task A_bodyweight_movement_is_never_asked_for_a_weight()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Push-up", weight: 0, equipment: "Bodyweight"), Strength(2, "Row"));
        using var __ = page;
        Assert.True(page.CurrentExercise!.IsBodyweight);
        await page.TapAsync(clock);
        Assert.True(page.CurrentExercise.Sets[0].IsCompleted);
        Assert.Equal("Workout_Session_Reps:8", page.CurrentExercise.Sets[0].ValueText);
    }

    [Fact]
    public async Task A_completed_set_can_be_taken_back_before_and_after_the_save()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var _ = page;
        var exercise = page.CurrentExercise!;
        await page.TapAsync(clock);
        page.ReopenSetCommand.Execute(exercise.Sets[0]);
        Assert.Same(exercise.Sets[0], page.ActiveSet);
        Assert.False(page.IsRestTimerVisible);

        await page.CompleteExerciseAsync(clock);
        page.JumpToExerciseCommand.Execute(0);
        Assert.Equal("Workout_Live_SetsDoneFormat:2,2", page.LiveSetHeading);
        Assert.Equal("Workout_Live_SaveSets", page.LiveCompleteSetText);
        page.ReopenSetCommand.Execute(exercise.Sets[1]);
        Assert.False(exercise.IsLogged);
        Assert.Same(exercise.Sets[1], page.ActiveSet);
        Assert.Equal("Workout_Bloom_LiveSetFormat:2,2", page.LiveSetHeading);

        // The server cannot hold a saved movement without a set, so the last one stays and the page says why.
        page.ReopenSetCommand.Execute(exercise.Sets[0]);
        Assert.True(exercise.Sets[0].IsCompleted);
        Assert.Equal("Workout_Live_KeepOneSavedSet", page.InputValidationText);

        await page.StopAndSaveCommand.ExecuteAsync(null);
        Assert.Single(Assert.Single(session.Saves[^1].Exercises!).ObservedSets!);
    }

    [Fact]
    public async Task An_added_set_opens_a_saved_movement_again()
    {
        var (page, session, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var _ = page;
        await page.CompleteExerciseAsync(clock);
        page.JumpToExerciseCommand.Execute(0);
        page.CurrentExercise!.AddSetCommand.Execute(null);
        Assert.Equal("Workout_Bloom_LiveSetFormat:3,3", page.LiveSetHeading);
        await page.TapAsync(clock);
        Assert.Equal(3, Assert.Single(session.Saves[^1].Exercises!).CompletedSets);
    }

    [Fact]
    public async Task The_short_list_gives_way_to_the_full_table_and_a_single_set_has_none()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row", sets: 1));
        using var __ = page;
        Assert.Equal((true, false, "Workout_Live_EditSets"), (page.ShowsSetList, page.ShowsSetTable, page.SetTableButtonText));
        Assert.Equal("Workout_Bloom_ReviewSetValueFormat:40,8", page.CurrentExercise!.Sets[0].ValueText);
        page.ToggleSetTableCommand.Execute(null);
        Assert.Equal((false, true, "Workout_Live_HideSetTable"), (page.ShowsSetList, page.ShowsSetTable, page.SetTableButtonText));
        await page.CompleteExerciseAsync(clock);
        Assert.Equal((false, false), (page.ShowsSetList, page.ShowsSetTable));
        Assert.True(page.HasLiveStrengthCards);
    }

    [Fact]
    public async Task A_weight_nobody_entered_is_not_shown_as_a_fact()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Leg press", weight: 0, equipment: "Machine"), Strength(2, "Row"));
        using var __ = page;
        var sets = page.CurrentExercise!.Sets;
        Assert.All(sets, set => Assert.Equal("Workout_Session_Reps:8", set.ValueText));
        // The card shows its placeholder, not a number.
        Assert.Empty(sets[0].WeightFieldText);

        sets[1].WeightFieldText = "30";
        Assert.Equal(("30", 30m), (sets[1].WeightInput, sets[1].EnteredWeightKg));
        Assert.Equal("Workout_Bloom_ReviewSetValueFormat:30,8", sets[1].ValueText);

        await page.TapAsync(clock);
        await page.TapAsync(clock);
        Assert.Equal("Workout_Bloom_ReviewSetValueFormat:0,8", sets[0].ValueText);
        Assert.Equal("0", sets[0].WeightFieldText);
    }

    [Fact]
    public async Task A_typed_zero_is_a_weight()
    {
        var (page, _, _) = await LiveAsync(Strength(1, "Leg press", weight: 0, equipment: "Machine"), Strength(2, "Row"));
        using var __ = page;
        var set = page.CurrentExercise!.Sets[0];
        set.WeightFieldText = "0";
        Assert.Equal(("0", "Workout_Bloom_ReviewSetValueFormat:0,8"), (set.WeightFieldText, set.ValueText));
        Assert.True(set.WasEdited);
    }

    [Fact]
    public async Task A_weight_above_the_existing_limit_is_refused()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Leg press"), Strength(2, "Row"));
        using var __ = page;
        var set = page.CurrentExercise!.Sets[0];
        set.WeightFieldText = "1001";
        await page.TapAsync(clock);
        Assert.False(set.IsCompleted);
        Assert.Equal("Ui_Workout_Error_Weight", page.InputValidationText);
        set.WeightFieldText = "1000";
        await page.TapAsync(clock);
        Assert.True(set.IsCompleted);
    }

    [Theory]
    [InlineData("Workout_Recommendation_StartingWeight", false)]
    [InlineData("Workout_Recommendation_Hold", true)]
    public async Task Advice_for_choosing_the_first_weight_leaves_after_the_first_set(string code, bool stays)
    {
        var (page, _, clock) = await LiveAsync(
            Strength(1, "Leg press", warmups: 1) with { RecommendationCode = code, RecommendationText = "Advice" }, Strength(2, "Row"));
        using var __ = page;
        Assert.True(page.ShowsRecommendation);
        await page.TapAsync(clock);
        Assert.True(page.ShowsRecommendation);
        await page.TapAsync(clock);
        Assert.Equal(stays, page.ShowsRecommendation);
        page.ReopenSetCommand.Execute(page.CurrentExercise!.Sets[1]);
        Assert.True(page.ShowsRecommendation);
    }

    [Fact]
    public async Task The_calibration_prompt_leaves_after_the_first_set_too()
    {
        var (page, _, clock) = await LiveAsync(Strength(1, "Leg press", equipment: "Machine") with { RequiresInitialCalibration = true }, Strength(2, "Row"));
        using var __ = page;
        page.CurrentExercise!.Sets[0].WeightFieldText = "20";
        Assert.True(page.ShowsCalibrationPrompt);
        await page.TapAsync(clock);
        Assert.False(page.ShowsCalibrationPrompt);
    }
}
