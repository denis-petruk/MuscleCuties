using MuscleCuties.Contracts.Account;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Domain.Onboarding;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UseCases.Features.Account.Registration;

namespace MuscleCuties.Core.Tests;

/// <summary>
///     An Apple account is created onboarding-incomplete, so its only route to a finished account is the
///     onboarding completion use case: that gate must refuse a missing or underage date of birth, and it must
///     refuse it before anything is written, because Apple never supplies an age.
/// </summary>
public sealed class AppleOnboardingBirthDateGateTests
{
    private static readonly DateTime Today = new(2026, 11, 30);

    [Fact]
    public async Task AppleOnboardingWithoutADateOfBirthIsRefusedBeforeTheAccountIsMarkedComplete()
    {
        var store = new RecordingOnboardingStore();
        var useCase = new CompleteAccountOnboardingUseCase(store, new FixedTimeProvider(Today));

        var result = await useCase.ExecuteAsync(Guid.CreateVersion7(), Request(default));

        Assert.False(result.Succeeded);
        Assert.Equal(CompleteAccountOnboardingStatus.InvalidProfile, result.Status);
        Assert.Equal("Please provide your date of birth.", result.ErrorMessage);
        Assert.False(store.Wrote);
    }

    [Fact]
    public async Task UnderageAppleOnboardingIsRefusedBeforeTheAccountIsMarkedComplete()
    {
        var store = new RecordingOnboardingStore();
        var useCase = new CompleteAccountOnboardingUseCase(store, new FixedTimeProvider(Today));

        var result = await useCase.ExecuteAsync(Guid.CreateVersion7(), Request(Today.AddYears(-17)));

        Assert.False(result.Succeeded);
        Assert.Equal(CompleteAccountOnboardingStatus.InvalidProfile, result.Status);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("18", result.ErrorMessage, StringComparison.Ordinal);
        Assert.False(store.Wrote);
    }

    [Fact]
    public void EligibleAppleDateOfBirthPassesTheProfileGateThatCompletionRequires()
    {
        var profile = Profile(Today.AddYears(-26));

        var result = OnboardingValidationRule.ValidateProfileSetup(
            new StagedProfileObservation(
                profile.Name,
                profile.BirthDate,
                profile.HeightCm,
                profile.WeightKg,
                profile.CycleLength),
            profile.SelectedActivityTypes,
            Today);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Fact]
    public void ProfileSetupRejectsActivitiesWithoutTheStrengthStyleRequiredAtCompletion()
    {
        var profile = Profile(Today.AddYears(-26));
        var result = OnboardingValidationRule.ValidateProfileSetup(
            new StagedProfileObservation(profile.Name, profile.BirthDate, profile.HeightCm,
                profile.WeightKg, profile.CycleLength),
            [(int)WorkoutActivityType.Yoga], Today);

        Assert.False(result.IsValid);
        Assert.Contains("strength", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    private static CompleteAccountOnboardingRequest Request(DateTime birthDate) => new(Profile(birthDate), []);

    private static ProfileSetupDraft Profile(DateTime birthDate) =>
        new(
            "Synthetic Member",
            birthDate,
            166f,
            60f,
            string.Empty,
            28,
            [(int)WorkoutActivityType.GeneralStrength],
            true);

    /// <summary>The stored onboarding answers, recording whether completion ever reached a write.</summary>
    private sealed class RecordingOnboardingStore : ICompleteAccountOnboardingStore
    {
        public bool Wrote { get; private set; }

        public Task<IReadOnlyList<AccountRegistrationQuizQuestion>> LoadQuizQuestionsAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AccountRegistrationQuizQuestion>>([]);

        public Task<CompleteAccountOnboardingResult> CompleteOnboardingAsync(
            Guid userId,
            CompleteAccountOnboardingRequest request,
            CancellationToken cancellationToken)
        {
            Wrote = true;
            return Task.FromResult(new CompleteAccountOnboardingResult(
                CompleteAccountOnboardingStatus.Completed, userId));
        }
    }

    /// <summary>A clock pinned to the day the age is assessed against.</summary>
    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
    }
}
