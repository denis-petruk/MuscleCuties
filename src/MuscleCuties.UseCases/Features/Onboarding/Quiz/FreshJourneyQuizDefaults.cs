using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Quiz;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.UseCases.Features.Onboarding.Quiz;

/// <summary>
/// Answers the retired onboarding questionnaire for a fresh journey without asking the user, so the combined
/// profile form is the last onboarding step. The goal, cycle phase and equipment reflect the chips on that form
/// and the remaining values are neutral starting points the user can change later in settings.
/// </summary>
public static class FreshJourneyQuizDefaults
{
    private const int Monday = 1;
    private const int Wednesday = 3;
    private const int Friday = 5;
    private const int SteadyPace = 0;
    private const int BeginnerExperience = 1;
    private const int ThreeDaysPerWeek = 3;
    private const int NoDietaryPreference = 0;
    private const int FortyFiveMinutes = 2;
    private const int NoCyclePhase = 4;
    private const int NeutralPain = 1;
    private const int SteadyEnergy = 3;

    /// <summary>Builds one selection per required question from the form's optional choices and neutral defaults.</summary>
    public static IReadOnlyList<QuizSelectionDto> Build(
        IReadOnlyList<QuizQuestionDto> questions, UserGoal? goal, string? cyclePhaseKey, Equipment equipment)
    {
        ArgumentNullException.ThrowIfNull(questions);

        var effectiveGoal = goal ?? UserGoal.MaintainHealth;
        var selections = new List<QuizSelectionDto>();
        foreach (var question in questions)
        {
            if (question.Answers is not { Count: > 0 })
                continue;

            var chosen = Choose(question, effectiveGoal, cyclePhaseKey, equipment);
            if (chosen.Count > 0)
                selections.AddRange(chosen.Select(answer => new QuizSelectionDto(question.Id, answer.Id)));
        }
        return selections;
    }

    private static IReadOnlyList<QuizAnswerDto> Choose(
        QuizQuestionDto question, UserGoal goal, string? cyclePhaseKey, Equipment equipment)
    {
        var answers = question.Answers;
        return question.QuestionType switch
        {
            QuizQuestionType.Goal => Single(answers, (int)goal),
            QuizQuestionType.GoalPace => goal is UserGoal.FatLoss or UserGoal.Strength
                ? Single(answers, SteadyPace)
                : [],
            QuizQuestionType.ExperienceLevel => Single(answers, BeginnerExperience),
            QuizQuestionType.AvailableWeekdays => Weekdays(answers),
            QuizQuestionType.WorkoutDaysPerWeek => Single(answers, ThreeDaysPerWeek),
            QuizQuestionType.DietaryPreference => Single(answers, NoDietaryPreference),
            QuizQuestionType.SessionDuration => Duration(answers),
            QuizQuestionType.Equipment => Single(answers, EquipmentValue(equipment)),
            QuizQuestionType.CurrentCyclePhase => Single(answers, CyclePhaseValue(cyclePhaseKey)),
            QuizQuestionType.MenstrualPain or QuizQuestionType.FollicularPain or
                QuizQuestionType.OvulatoryPain or QuizQuestionType.LutealPain => Single(answers, NeutralPain),
            QuizQuestionType.MenstrualEnergy or QuizQuestionType.FollicularEnergy or
                QuizQuestionType.OvulatoryEnergy or QuizQuestionType.LutealEnergy => Single(answers, SteadyEnergy),
            _ => []
        };
    }

    private static IReadOnlyList<QuizAnswerDto> Single(IReadOnlyList<QuizAnswerDto> answers, int mappedValue) =>
        [answers.FirstOrDefault(answer => answer.MappedValue == mappedValue) ??
         answers.OrderBy(answer => answer.OrderIndex).ThenBy(answer => answer.Id).First()];

    private static IReadOnlyList<QuizAnswerDto> Weekdays(IReadOnlyList<QuizAnswerDto> answers)
    {
        var preferred = answers
            .Where(answer => answer.MappedValue is Monday or Wednesday or Friday)
            .OrderBy(answer => answer.OrderIndex)
            .ToList();
        if (preferred.Count >= WorkoutPreferencesRule.MinimumDaysPerWeek)
            return preferred;
        return answers.OrderBy(answer => answer.OrderIndex).ThenBy(answer => answer.Id).Take(3).ToList();
    }

    private static IReadOnlyList<QuizAnswerDto> Duration(IReadOnlyList<QuizAnswerDto> answers)
    {
        var preferred = answers.FirstOrDefault(answer =>
            answer.MappedValue == FortyFiveMinutes &&
            ActivitySessionDurationRule.TryResolveStrengthQuizSessionDurationMinutes(answer.MappedValue, out _));
        if (preferred is not null)
            return [preferred];
        var valid = answers.FirstOrDefault(answer =>
            ActivitySessionDurationRule.TryResolveStrengthQuizSessionDurationMinutes(answer.MappedValue, out _));
        return [valid ?? answers.OrderBy(answer => answer.OrderIndex).ThenBy(answer => answer.Id).First()];
    }

    private static int EquipmentValue(Equipment equipment) => equipment switch
    {
        Equipment.FullGym => 1,
        Equipment.HomeDumbbellsBands => 2,
        _ => 3
    };

    private static int CyclePhaseValue(string? cyclePhaseKey) => cyclePhaseKey switch
    {
        "Menstrual" => (int)CyclePhase.Menstrual,
        "Follicular" => (int)CyclePhase.Follicular,
        "Ovulatory" => (int)CyclePhase.Ovulatory,
        "Luteal" => (int)CyclePhase.Luteal,
        _ => NoCyclePhase
    };
}
