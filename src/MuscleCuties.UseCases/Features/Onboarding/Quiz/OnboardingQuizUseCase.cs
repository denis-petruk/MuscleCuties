using MuscleCuties.Core.Domain.Onboarding;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;

namespace MuscleCuties.UseCases.Features.Onboarding.Quiz;

/// <summary>Commits the quiz answers once and folds them into the profile.</summary>
public sealed class OnboardingQuizUseCase(IOnboardingQuizStore store) : IOnboardingQuizUseCase
{
    /// <summary>The questions the store already holds.</summary>
    public IReadOnlyList<QuizQuestionDto>? LoadedQuestions => store.LoadedQuestions;

    /// <summary>Loads the onboarding quiz questions.</summary>
    public Task<IReadOnlyList<QuizQuestionDto>> LoadQuestionsAsync(
        bool refresh = false, CancellationToken cancellationToken = default)
    {
        return store.LoadQuestionsAsync(refresh, cancellationToken);
    }

    /// <summary>Saves the quiz answers and finishes onboarding.</summary>
    public async Task<QuizCommitResult> CommitAsync(
        IReadOnlyList<QuizSelectionDto> selections, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selections);

        var questions = await store.LoadQuestionsAsync(false, cancellationToken).ConfigureAwait(false);

        var responseObservations = selections
            .Where(selection => selection is not null)
            .Select(selection => new QuizResponseObservation(selection.QuestionId, selection.AnswerId))
            .ToArray();
        var questionObservations = questions
            .Where(question => question is not null)
            .Select(question => new QuizQuestionObservation(
                question.Id,
                question.Question,
                question.QuestionType,
                question.Answers?.Where(answer => answer is not null)
                    .Select(answer => new QuizAnswerObservation(answer.Id, answer.MappedValue))
                    .ToArray() ?? []))
            .ToArray();
        var validation = OnboardingValidationRule.ValidateQuizResponses(
            responseObservations, questionObservations);
        if (!validation.IsValid)
            return new QuizCommitResult(false, false, validation.ErrorMessage);

        return await store.CommitAsync(selections, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Completes a fresh journey without the retired questionnaire, using the profile form's optional
    /// choices and neutral defaults for the server-required answers.</summary>
    public async Task<QuizCommitResult> CompleteFreshJourneyAsync(
        UserGoal? goal, string? cyclePhaseKey, Equipment equipment, CancellationToken cancellationToken = default)
    {
        var questions = await store.LoadQuestionsAsync(false, cancellationToken).ConfigureAwait(false);
        var selections = FreshJourneyQuizDefaults.Build(questions, goal, cyclePhaseKey, equipment);
        return await CommitAsync(selections, cancellationToken).ConfigureAwait(false);
    }
}
