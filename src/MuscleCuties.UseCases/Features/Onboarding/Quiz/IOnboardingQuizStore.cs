namespace MuscleCuties.UseCases.Features.Onboarding.Quiz;

/// <summary>The quiz persistence: questions, answers and the commit.</summary>
public interface IOnboardingQuizStore
{
    /// <summary>The questions already in memory, or null, so a page can show them without waiting a frame.</summary>
    IReadOnlyList<QuizQuestionDto>? LoadedQuestions => null;

    Task<IReadOnlyList<QuizQuestionDto>> LoadQuestionsAsync(bool refresh, CancellationToken cancellationToken);

    Task<QuizCommitResult> CommitAsync(IReadOnlyList<QuizSelectionDto> selections,
        CancellationToken cancellationToken);
}
