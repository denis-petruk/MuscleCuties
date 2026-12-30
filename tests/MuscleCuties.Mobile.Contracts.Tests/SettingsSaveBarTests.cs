using MuscleCuties.Core.Domain.Profile;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Profile.Feedback;
using MuscleCuties.UseCases.Features.Profile.NutritionSettings;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A settings page opened to look shows no action. The action comes with the first change, goes when the change
/// is taken back, and stays while a save has something to say.</summary>
public sealed class SettingsSaveBarTests
{
    [Fact]
    public async Task Personal_details_offer_to_save_only_while_something_changed()
    {
        var vm = Personal();
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.False(vm.ShowsSaveBar);

        vm.Name = "Maya B";
        Assert.True(vm.HasEditsToSave);
        Assert.True(vm.ShowsSaveBar);

        vm.Name = "Maya";
        Assert.False(vm.ShowsSaveBar);

        vm.BirthDate = vm.BirthDate.AddDays(1);
        Assert.True(vm.ShowsSaveBar);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.HasEditsToSave);
    }

    [Fact]
    public async Task A_typed_password_has_its_own_button_and_still_asks_before_leaving()
    {
        var vm = Personal();
        await vm.LoadDataCommand.ExecuteAsync(null);

        vm.NewPassword = "New-Passw0rd!";

        Assert.False(vm.HasEditsToSave);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Units_offer_to_save_only_while_a_choice_differs_and_say_when_it_failed()
    {
        var store = new UnitsStore();
        var vm = new ProfileUnitsDisplayViewModel(new ProfileUnitsUseCase(store), () => Task.CompletedTask);
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.False(vm.ShowsSaveBar);

        vm.SelectWeightUnitCommand.Execute("imperial");
        Assert.True(vm.ShowsSaveBar);
        vm.SelectWeightUnitCommand.Execute("metric");
        Assert.False(vm.ShowsSaveBar);

        store.Refuses = true;
        vm.SelectWeightUnitCommand.Execute("imperial");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(vm.IsStatusError);
        Assert.True(vm.ShowsSaveBar);
        Assert.True(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task Leaving_an_untouched_target_field_changes_nothing()
    {
        var vm = Targets();
        await vm.LoadDataCommand.ExecuteAsync(null);
        var before = (vm.CaloriesGoal, vm.ProteinGoal, vm.CarbsGoal, vm.FatsGoal);

        vm.CommitCaloriesEdit();
        vm.CommitMacroEdit();

        Assert.Equal(before, (vm.CaloriesGoal, vm.ProteinGoal, vm.CarbsGoal, vm.FatsGoal));
        Assert.False(vm.ShowsSaveBar);

        vm.CaloriesGoal = "2000";
        vm.CommitCaloriesEdit();
        Assert.NotEqual(before.CarbsGoal, vm.CarbsGoal);
        Assert.True(vm.ShowsSaveBar);
    }

    [Fact]
    public async Task Saving_straight_from_a_macro_field_recalculates_calories()
    {
        var vm = Targets();
        await vm.LoadDataCommand.ExecuteAsync(null);
        var before = vm.CaloriesGoal;

        vm.ProteinGoal = "200";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.NotEqual(before, vm.CaloriesGoal);
    }

    [Theory]
    [InlineData("en-US", "1,850")]
    [InlineData("ru-RU", "1\u00A0850")]
    public async Task Daily_calories_are_grouped_like_everywhere_else(string culture, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            var vm = Targets();
            await vm.LoadDataCommand.ExecuteAsync(null);

            Assert.Equal(expected, vm.CaloriesGoalText.Replace('\u202F', '\u00A0'));
            Assert.Equal("1850", vm.CaloriesGoal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("en-US", "10 May 1994")]
    [InlineData("ru-RU", "10 мая 1994")]
    public void A_birthday_is_written_in_words(string culture, string expected)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try
        {
            Assert.Equal(expected, DisplayFormat.DateWithFullMonth(new DateTime(1994, 5, 10)));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Feedback_actions_come_with_the_draft()
    {
        var vm = new ProfileFeedbackViewModel(new ProfileFeedbackUseCase(new NoComposer()), () => Task.CompletedTask);
        Assert.False(vm.ShowsActions);
        Assert.True(vm.ShowSubmitHint);

        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.FeedbackText = "One more thing";

        Assert.True(vm.ShowsActions);
        Assert.Contains(nameof(vm.ShowsActions), raised);
    }

    [Fact]
    public async Task Availability_with_a_plan_offers_the_next_step_only_after_a_change()
    {
        var vm = Availability(Ready(ReadyWorkoutKind.Verified, Guid.NewGuid()));
        await vm.LoadDataCommand.ExecuteAsync(null);
        Assert.False(vm.ShowsSaveAction);
        Assert.False(vm.ShowsFooter);

        vm.ToggleWeekdayCommand.Execute(vm.AvailableWeekdays.First(day => !day.IsSelected));

        Assert.True(vm.ShowsSaveAction);
        Assert.True(vm.ShowsFooter);
    }

    [Fact]
    public async Task Availability_without_a_plan_always_keeps_the_way_on()
    {
        foreach (var state in new[] { null, Ready(ReadyWorkoutKind.NoFit, Guid.NewGuid()), Ready(ReadyWorkoutKind.FirstSetup, null) })
        {
            var vm = Availability(state);
            await vm.LoadDataCommand.ExecuteAsync(null);
            Assert.True(vm.ShowsSaveAction);
        }
    }

    [Theory]
    [InlineData(RollingPlanChangeStatus.Saved, false)]
    [InlineData(RollingPlanChangeStatus.Offline, true)]
    public async Task Availability_keeps_the_action_until_the_plan_has_the_answers(RollingPlanChangeStatus status, bool stays)
    {
        var vm = Availability(Ready(ReadyWorkoutKind.Verified, Guid.NewGuid()), status);
        await vm.LoadDataCommand.ExecuteAsync(null);
        vm.ToggleWeekdayCommand.Execute(vm.AvailableWeekdays.First(day => !day.IsSelected));

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(stays, vm.ShowsSaveAction);
        Assert.True(vm.ShowsFooter);
    }

    private static ProfilePersonalInfoViewModel Personal() =>
        new(new Account(), new NoRefresh(), new ProfileUnitsUseCase(new UnitsStore()), () => Task.CompletedTask);

    private static ProfileNutritionSettingsViewModel Targets() =>
        new(new ProfileNutritionSettingsUseCase(new TargetStore()), new NoRefresh(), () => Task.CompletedTask,
            () => Task.CompletedTask);

    private static ProfileWorkoutPreferencesViewModel Availability(ReadyWorkoutState? ready,
        RollingPlanChangeStatus status = RollingPlanChangeStatus.Saved) =>
        new(new Preferences(), new GetReviewedExerciseExclusionCatalogV020UseCase(new NoExclusions()),
            () => Task.CompletedTask, () => Task.CompletedTask,
            saveFuturePreferenceAsync: (_, _) =>
                Task.FromResult<RollingPlanChangeResult?>(new RollingPlanChangeResult(status, "Answer")),
            readyWorkout: () => ready);

    private static ReadyWorkoutState Ready(ReadyWorkoutKind kind, Guid? planId) =>
        new(kind, "", "", "", "", "", "", planId, null, 1, null, null, null, null, false, false, false, false, false, []);

    private sealed class Preferences : IProfileWorkoutPreferencesUseCase
    {
        public Task<WorkoutPreferencesDto?> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<WorkoutPreferencesDto?>(new WorkoutPreferencesDto([(int)WorkoutActivityDto.GeneralStrength],
                [1, 3, 5], new Dictionary<int, int> { [(int)WorkoutActivityDto.GeneralStrength] = 45 }, "FullGym"));

        public Task<WorkoutPreferencesSaveOutcome> SaveAsync(WorkoutPreferencesDto preferences,
            CancellationToken cancellationToken = default) => Task.FromResult(WorkoutPreferencesSaveOutcome.Saved);
    }

    private sealed class NoExclusions : IReviewedExerciseExclusionCatalogV020Store
    {
        public Task<IReadOnlyList<ReviewedExerciseExclusionOptionV020>> LoadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ReviewedExerciseExclusionOptionV020>>([]);
    }

    private sealed class Account : IProfilePersonalInfoUseCase
    {
        public Task<LoadPersonalInfoResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LoadPersonalInfoResult("maya@example.invalid", new PersonalInfoProfileDto("Maya",
                new DateTime(1994, 5, 10), 165f, 61.3f, (int)UserGoal.FatLoss, 2, 2, 31, 1, 3)));

        public Task<SavePersonalInfoResult> SaveAsync(SavePersonalInfoRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SavePersonalInfoResult(PersonalInfoSaveError.None));

        public Task<ChangeAccountPasswordResult> ChangePasswordAsync(ChangeAccountPasswordRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TargetStore : IProfileNutritionSettingsStore
    {
        public Task<NutritionSettingsProfileDto?> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<NutritionSettingsProfileDto?>(new NutritionSettingsProfileDto(new DateTime(1994, 5, 10), 165f,
                61f, TrainingExperienceLevel.Beginner, 3, UserGoal.MaintainHealth, WeightGoalPace.Steady, "",
                NutritionGoalsDto.Empty, CyclePhase.Unknown));

        public NutritionGoalsDto CalculateGoals(NutritionSettingsProfileDto profile,
            NutritionSettingsSelectionDto selection) => NutritionGoalsDto.Empty with
        {
            Calories = 1850f, Protein = 100f, Carbs = 200f, Fats = 60f, WaterLiters = 2f
        };

        public Task<bool> SaveAsync(NutritionSettingsSelectionDto selection, NutritionGoalsDto? goalOverrides,
            CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class UnitsStore : IProfileUnitsStore
    {
        public bool Refuses { get; set; }

        public Task<DisplayUnits?> LoadCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<DisplayUnits?>(new DisplayUnits(true, "kg", "g", "cm", "km", "kcal"));

        public Task<bool> SaveCurrentWithSnapshotAsync(DisplayUnits settings, string snapshotReason,
            CancellationToken cancellationToken = default) => Task.FromResult(!Refuses);
    }

    private sealed class NoComposer : IProfileFeedbackComposer
    {
        public Task OpenDraftAsync(string subject, string body, ProfileFeedbackAttachmentDto? attachment,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class NoRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }
}
