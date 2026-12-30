using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Models.Enums.Quiz;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Onboarding.ProfileSetup;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>P14 combined profile and preferences form (B06 + B07): one final submission and the optional cycle preference with Skip.</summary>
public sealed class ProfileSetupWorkflowTests
{
    [Fact]
    public async Task Combined_form_saves_and_navigates_once_when_submitted_twice()
    {
        var useCase = new GatedSetupUseCase();
        var navigations = 0;
        var viewModel = new ProfileSetupViewModel(useCase, () => { navigations++; return Task.CompletedTask; });
        FillValidForm(viewModel);

        var first = viewModel.ContinueCommand.ExecuteAsync(null);
        var second = viewModel.ContinueCommand.ExecuteAsync(null);
        await Task.Delay(25);

        Assert.Equal(1, useCase.Starts);
        Assert.Equal(0, navigations);

        useCase.Gate.SetResult(new ProfileSetupResult(ProfileSetupError.None));
        await Task.WhenAll(first, second);

        Assert.Equal(1, useCase.Starts);
        Assert.Equal(1, navigations);
        Assert.NotNull(useCase.LastDraft);
        Assert.Equal("Maya", useCase.LastDraft!.Name);
        Assert.True(viewModel.ContinueCommand.CanExecute(null));
    }

    [Fact]
    public async Task Missing_answers_are_named_in_one_line_that_shrinks_as_they_are_filled()
    {
        var useCase = new GatedSetupUseCase();
        var viewModel = new ProfileSetupViewModel(useCase, () => Task.CompletedTask);

        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(0, useCase.Starts);
        Assert.Equal("Ui_Onboarding_Error_NameRequired", viewModel.NameError);
        Assert.Equal(
            "Bloom_ProfileSetup_MissingMoreFormat:Bloom_ProfileSetup_Missing_Name, Bloom_ProfileSetup_Missing_BirthDate,2",
            viewModel.ErrorMessage);

        viewModel.Name = "Maya";
        viewModel.BirthDateConfirmed = true;
        Assert.Equal(string.Empty, viewModel.BirthDateError);
        Assert.Equal(
            "Bloom_ProfileSetup_MissingFormat:Bloom_ProfileSetup_Missing_Height, Bloom_ProfileSetup_Missing_Weight",
            viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Birth_date_is_unanswered_until_picked_even_when_the_picker_writes_its_start_date_back()
    {
        var useCase = new GatedSetupUseCase();
        var viewModel = new ProfileSetupViewModel(useCase, () => Task.CompletedTask);
        FillValidForm(viewModel);
        viewModel.BirthDateConfirmed = false;
        viewModel.BirthDate = DateTime.Today.AddYears(-30);

        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(0, useCase.Starts);
        Assert.Equal("Ui_Onboarding_Error_BirthDateRequired", viewModel.BirthDateError);
    }

    [Fact]
    public async Task Birth_date_under_18_can_be_picked_and_is_refused_with_the_age_message()
    {
        var useCase = new GatedSetupUseCase();
        var viewModel = new ProfileSetupViewModel(useCase, () => Task.CompletedTask);
        FillValidForm(viewModel);
        var tooYoung = DateTime.Today.AddYears(-18).AddDays(1);
        Assert.True(viewModel.MaxBirthDate >= tooYoung);
        viewModel.BirthDate = tooYoung;

        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(0, useCase.Starts);
        Assert.Equal("Ui_Onboarding_Error_Age", viewModel.BirthDateError);
        Assert.Equal("Bloom_ProfileSetup_MissingFormat:Bloom_ProfileSetup_Missing_AdultBirthDate", viewModel.ErrorMessage);

        viewModel.BirthDate = DateTime.Today.AddYears(-18);
        Assert.Equal(string.Empty, viewModel.BirthDateError);
        Assert.Equal(string.Empty, viewModel.ErrorMessage);
    }

    [Fact]
    public void First_date_needs_all_three_parts_and_drops_a_day_the_month_does_not_have()
    {
        var draft = new DatePartsDraft();
        draft.Pick(DatePart.Day, 31);
        draft.Pick(DatePart.Year, 2001);
        Assert.Null(draft.Date);

        draft.Pick(DatePart.Month, 2);
        Assert.Null(draft.Day);
        Assert.Null(draft.Date);
        Assert.Equal(28, draft.DaysInMonth);

        draft.Pick(DatePart.Day, 14);
        Assert.Equal(new DateTime(2001, 2, 14), draft.Date);
    }

    [Theory]
    [InlineData(100, 121, 165)]
    [InlineData(30, 171, 62)]
    [InlineData(66, 375, 137)]
    [InlineData(4, 4, 5)]
    public void Value_column_opens_with_the_wanted_row_on_screen_and_builds_only_a_few_rows(int first, int count, int wanted)
    {
        var index = OptionColumnMath.NearestIndex(Enumerable.Range(first, count).ToList(), wanted);
        Assert.Equal(wanted - first, index);

        var offset = OptionColumnMath.CentredOffset(index, count);
        var top = index * OptionColumnMath.RowHeight - offset;
        Assert.InRange(top, 0, OptionColumnMath.ViewportHeight - OptionColumnMath.RowHeight);
        Assert.InRange(OptionColumnMath.PoolSize, 6, 12);

        // The pool covers the viewport at every offset, the last one included.
        var last = Math.Max(0, count * OptionColumnMath.RowHeight - OptionColumnMath.ViewportHeight);
        for (var y = 0d; y <= last; y += 11)
        {
            var firstRow = OptionColumnMath.FirstRow(y, count);
            Assert.True(firstRow * OptionColumnMath.RowHeight <= y);
            Assert.True(Math.Min(count, firstRow + OptionColumnMath.PoolSize) * OptionColumnMath.RowHeight
                        >= Math.Min(count * OptionColumnMath.RowHeight, y + OptionColumnMath.ViewportHeight));
        }
    }

    [Fact]
    public void Strength_styles_have_distinct_short_names_and_a_hint_each()
    {
        var viewModel = new ProfileSetupViewModel(new GatedSetupUseCase(), () => Task.CompletedTask);
        var strength = viewModel.GroupedWorkoutActivityOptions[0].Items;

        Assert.Equal(["High volume", "Heavy lifts", "General strength"], strength.Select(item => item.Title));
        Assert.All(viewModel.WorkoutActivityOptions, item => Assert.InRange(item.Subtitle.Length, 1, 34));
    }

    [Fact]
    public void Cycle_preference_is_optional_and_not_sure_is_the_way_back()
    {
        var viewModel = new ProfileSetupViewModel(new GatedSetupUseCase(), () => Task.CompletedTask);

        Assert.True(viewModel.IsNotSureSelected);
        Assert.False(viewModel.HasChosenCyclePhase);

        viewModel.SelectCyclePhaseCommand.Execute("Menstrual");
        Assert.True(viewModel.IsMenstrualSelected);
        Assert.False(viewModel.IsNotSureSelected);
        Assert.True(viewModel.HasChosenCyclePhase);

        viewModel.SelectCyclePhaseCommand.Execute("NotSure");
        Assert.True(viewModel.IsNotSureSelected);
        Assert.False(viewModel.IsMenstrualSelected);
        Assert.False(viewModel.HasChosenCyclePhase);

        viewModel.SelectTrainingGoalCommand.Execute("Strength");
        Assert.True(viewModel.IsStrengthGoalSelected);
        viewModel.SelectTrainingGoalCommand.Execute("Strength");
        Assert.False(viewModel.IsStrengthGoalSelected);
    }

    [Fact]
    public async Task Fresh_journey_completes_onboarding_without_asking_a_training_question()
    {
        var setup = new GatedSetupUseCase();
        setup.Gate.SetResult(new ProfileSetupResult(ProfileSetupError.None));
        var quiz = new RecordingQuizUseCase();
        var afterSetup = 0;
        var logins = 0;
        var viewModel = new ProfileSetupViewModel(setup,
            () => { afterSetup++; return Task.CompletedTask; }, null, quiz,
            () => { logins++; return Task.CompletedTask; });
        FillValidForm(viewModel);
        viewModel.SelectTrainingGoalCommand.Execute("Strength");
        viewModel.SelectCyclePhaseCommand.Execute("Luteal");

        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(1, setup.Starts);
        Assert.Equal(1, quiz.FreshJourneyCalls);
        Assert.Equal(UserGoal.Strength, quiz.LastGoal);
        Assert.Equal("Luteal", quiz.LastCyclePhaseKey);
        Assert.Equal(0, quiz.QuestionLoads);
        Assert.Equal(1, afterSetup);
        Assert.Equal(0, logins);
        Assert.Equal(string.Empty, viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Fresh_journey_completion_failure_stays_on_the_profile_form()
    {
        var setup = new GatedSetupUseCase();
        setup.Gate.SetResult(new ProfileSetupResult(ProfileSetupError.None));
        var quiz = new RecordingQuizUseCase
        {
            FreshResult = new QuizCommitResult(false, false, "We couldn't save your preferences.")
        };
        var afterSetup = 0;
        var viewModel = new ProfileSetupViewModel(setup, () => { afterSetup++; return Task.CompletedTask; }, null, quiz);
        FillValidForm(viewModel);

        await viewModel.ContinueCommand.ExecuteAsync(null);

        Assert.Equal(1, quiz.FreshJourneyCalls);
        Assert.Equal(0, afterSetup);
        Assert.Equal("We couldn't save your preferences.", viewModel.ErrorMessage);
    }

    [Fact]
    public async Task Taken_registration_offers_log_in_with_its_email()
    {
        var useCase = new GatedSetupUseCase();
        useCase.Gate.SetResult(new ProfileSetupResult(ProfileSetupError.None));
        var quiz = new RecordingQuizUseCase
        {
            FreshResult = new QuizCommitResult(false, true, "This email or username is already in use.",
                "taken@example.test")
        };
        string? openedLogin = null;
        var viewModel = new ProfileSetupViewModel(useCase, () => Task.CompletedTask, onboardingQuizUseCase: quiz,
            navigateToExistingLoginAsync: email => { openedLogin = email; return Task.CompletedTask; });
        FillValidForm(viewModel);

        await viewModel.ContinueCommand.ExecuteAsync(null);
        Assert.True(viewModel.IsSignInOffered);
        await viewModel.SignInInsteadCommand.ExecuteAsync(null);

        Assert.Equal("taken@example.test", openedLogin);
    }

    [Fact]
    public void Fresh_journey_defaults_answer_every_required_question_deterministically()
    {
        var questions = SeedQuestions();

        var strength = FreshJourneyQuizDefaults.Build(questions, UserGoal.Strength, "Luteal", Equipment.Bodyweight);
        var byType = strength.GroupBy(s => QuestionType(questions, s.QuestionId)).ToDictionary(g => g.Key, g => g.ToList());
        Assert.Equal(16, byType.Count);
        Assert.Contains(byType.Keys, type => type == QuizQuestionType.DietaryPreference);
        Assert.Equal(3, byType[QuizQuestionType.AvailableWeekdays].Count);
        Assert.Single(byType[QuizQuestionType.GoalPace]);
        Assert.Equal((int)UserGoal.Strength, Mapped(questions, byType[QuizQuestionType.Goal][0]));
        Assert.Equal(3, Mapped(questions, byType[QuizQuestionType.Equipment][0]));
        Assert.Equal(2, Mapped(questions, byType[QuizQuestionType.SessionDuration][0]));
        Assert.Equal(3, Mapped(questions, byType[QuizQuestionType.CurrentCyclePhase][0]));

        var gentle = FreshJourneyQuizDefaults.Build(questions, null, "NotSure", Equipment.FullGym);
        Assert.Equal(1, Mapped(questions, gentle.First(s =>
            QuestionType(questions, s.QuestionId) == QuizQuestionType.Equipment)));
        var gentleTypes = gentle.Select(s => QuestionType(questions, s.QuestionId)).ToList();
        Assert.DoesNotContain(QuizQuestionType.GoalPace, gentleTypes);
        Assert.Equal((int)UserGoal.MaintainHealth,
            Mapped(questions, gentle.First(s => QuestionType(questions, s.QuestionId) == QuizQuestionType.Goal)));
        Assert.Equal(4, Mapped(questions, gentle.First(s => QuestionType(questions, s.QuestionId) == QuizQuestionType.CurrentCyclePhase)));
    }

    private static List<QuizQuestionDto> SeedQuestions() =>
    [
        Question(1, QuizQuestionType.CurrentCyclePhase, (1, 0), (2, 1), (3, 2), (4, 3), (5, 4)),
        Question(2, QuizQuestionType.Goal, (6, 0), (7, 1), (8, 2), (9, 3)),
        Question(3, QuizQuestionType.GoalPace, (10, 0), (11, 1)),
        Question(4, QuizQuestionType.ExperienceLevel, (12, 1), (13, 2), (14, 3)),
        Question(5, QuizQuestionType.AvailableWeekdays, (15, 1), (16, 2), (17, 3), (18, 4), (19, 5), (20, 6), (21, 0)),
        Question(6, QuizQuestionType.DietaryPreference, (22, 0), (23, 1), (24, 2)),
        Question(7, QuizQuestionType.SessionDuration, (27, 1), (28, 2), (29, 3)),
        Question(8, QuizQuestionType.Equipment, (32, 1), (33, 2), (34, 3)),
        Question(9, QuizQuestionType.MenstrualPain, (35, 1), (36, 2)),
        Question(10, QuizQuestionType.MenstrualEnergy, (40, 1), (42, 3)),
        Question(11, QuizQuestionType.FollicularPain, (45, 1), (46, 2)),
        Question(12, QuizQuestionType.FollicularEnergy, (50, 1), (52, 3)),
        Question(13, QuizQuestionType.OvulatoryPain, (55, 1), (56, 2)),
        Question(14, QuizQuestionType.OvulatoryEnergy, (60, 1), (62, 3)),
        Question(15, QuizQuestionType.LutealPain, (65, 1), (66, 2)),
        Question(16, QuizQuestionType.LutealEnergy, (70, 1), (72, 3))
    ];

    private static QuizQuestionDto Question(int id, QuizQuestionType type, params (int Id, int Mapped)[] answers) =>
        new(id, type.ToString(), id, type,
            answers.Select((a, i) => new QuizAnswerDto(a.Id, $"Option {a.Id}", i + 1, a.Mapped)).ToArray());

    private static QuizQuestionType QuestionType(List<QuizQuestionDto> questions, int questionId) =>
        questions.Single(q => q.Id == questionId).QuestionType;

    private static int Mapped(List<QuizQuestionDto> questions, QuizSelectionDto selection) =>
        questions.Single(q => q.Id == selection.QuestionId).Answers.Single(a => a.Id == selection.AnswerId).MappedValue;

    private sealed class RecordingQuizUseCase : IOnboardingQuizUseCase
    {
        public int FreshJourneyCalls;
        public int QuestionLoads;
        public UserGoal? LastGoal;
        public string? LastCyclePhaseKey;
        public QuizCommitResult FreshResult { get; init; } = new(true, false, null);

        public Task<IReadOnlyList<QuizQuestionDto>> LoadQuestionsAsync(bool refresh = false,
            CancellationToken cancellationToken = default)
        {
            QuestionLoads++;
            return Task.FromResult<IReadOnlyList<QuizQuestionDto>>([]);
        }

        public Task<QuizCommitResult> CommitAsync(IReadOnlyList<QuizSelectionDto> selections,
            CancellationToken cancellationToken = default) => Task.FromResult(new QuizCommitResult(true, false, null));

        public Equipment? LastEquipment;

        public Task<QuizCommitResult> CompleteFreshJourneyAsync(UserGoal? goal, string? cyclePhaseKey, Equipment equipment,
            CancellationToken cancellationToken = default)
        {
            FreshJourneyCalls++;
            LastGoal = goal;
            LastEquipment = equipment;
            LastCyclePhaseKey = cyclePhaseKey;
            return Task.FromResult(FreshResult);
        }
    }

    private static void FillValidForm(ProfileSetupViewModel viewModel)
    {
        viewModel.Name = "Maya";
        viewModel.BirthDate = DateTime.Today.AddYears(-25);
        viewModel.BirthDateConfirmed = true;
        viewModel.SelectedHeightCm = 170;
        viewModel.SelectedWeightKg = 65;
        var strength = viewModel.WorkoutActivityOptions.First(option =>
            WorkoutPlanningConstants.IsStrengthActivity(option.ActivityType));
        viewModel.ToggleWorkoutActivityCommand.Execute(strength);
    }

    private sealed class GatedSetupUseCase : IProfileSetupUseCase
    {
        public int Starts;
        public ProfileSetupDraft? LastDraft;
        public TaskCompletionSource<ProfileSetupResult> Gate { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ProfileSetupLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileSetupLoadResult(false, null, null));

        public Task<ProfileSetupResult> SaveAndPrepareQuizAsync(
            ProfileSetupDraft draft, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Starts);
            LastDraft = draft;
            return Gate.Task;
        }
    }
}
