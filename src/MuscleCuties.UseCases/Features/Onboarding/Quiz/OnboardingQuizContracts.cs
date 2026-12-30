global using QuizSelectionDto = MuscleCuties.Contracts.Onboarding.QuizSelectionDto;
using MuscleCuties.Core.Models.Enums.Quiz;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.UseCases.Features.Onboarding.Quiz;

/// <summary>One answer option as the quiz shows it.</summary>
public sealed record QuizAnswerDto(int Id, string Text, int OrderIndex, int MappedValue);

/// <summary>One quiz question with its options.</summary>
public sealed record QuizQuestionDto(
    int Id,
    string Question,
    int OrderIndex,
    QuizQuestionType QuestionType,
    IReadOnlyList<QuizAnswerDto> Answers);


/// <summary>What committing the quiz stored.</summary>
public sealed record QuizCommitResult(bool Succeeded, bool AccountCreatedNeedsLogin, string? ErrorMessage,
    string? SignInEmail = null);

/// <summary>The onboarding quiz.</summary>
public interface IOnboardingQuizUseCase
{
    /// <summary>The questions already in memory, or null when they still have to be loaded.</summary>
    IReadOnlyList<QuizQuestionDto>? LoadedQuestions => null;

    Task<IReadOnlyList<QuizQuestionDto>> LoadQuestionsAsync(bool refresh = false,
        CancellationToken cancellationToken = default);

    Task<QuizCommitResult> CommitAsync(IReadOnlyList<QuizSelectionDto> selections,
        CancellationToken cancellationToken = default);

    /// <summary>Finishes a fresh journey without the retired questionnaire: answers every server-required question
    /// from the profile form's choices and neutral defaults, then commits them.</summary>
    Task<QuizCommitResult> CompleteFreshJourneyAsync(UserGoal? goal, string? cyclePhaseKey, Equipment equipment,
        CancellationToken cancellationToken = default);
}
