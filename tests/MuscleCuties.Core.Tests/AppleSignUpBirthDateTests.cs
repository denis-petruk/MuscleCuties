using MuscleCuties.Core.Domain.Onboarding;
using MuscleCuties.Core.Domain.Profile;

namespace MuscleCuties.Core.Tests;

/// <summary>
///     Apple never releases an age with its identity token, so an Apple sign-up is only acceptable when
///     onboarding makes the date of birth mandatory before the account can finish.
/// </summary>
public sealed class AppleSignUpBirthDateTests
{
    private static readonly DateTime Today = new(2026, 11, 30);

    private static StagedProfileObservation Profile(DateTime birthDate) =>
        new("Synthetic Member", birthDate, 166f, 60f, 28);

    [Fact]
    public void AppleSignUpCannotCompleteWithoutADateOfBirth()
    {
        var result = OnboardingValidationRule.ValidateStagedProfile(Profile(default), "apple_member", Today);

        Assert.False(result.IsValid);
        Assert.Equal("Please provide your date of birth.", result.ErrorMessage);
    }

    [Fact]
    public void UnderageAppleSignUpIsRefusedByTheAgeRule()
    {
        var result = OnboardingValidationRule.ValidateStagedProfile(
            Profile(Today.AddYears(-17)), "apple_member", Today);

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("18", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void AppleSignUpCompletesWithAnEligibleAge()
    {
        var result = OnboardingValidationRule.ValidateStagedProfile(
            Profile(Today.AddYears(-26)), "apple_member", Today);

        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Fact]
    public void ProfileUpdateCannotSetANonEligibleDateOfBirth()
    {
        var today = DateOnly.FromDateTime(Today);

        Assert.False(ProfileUpdateValidationRule.IsValid(
            new ProfileUpdateObservation(null, true, null, null, null), today));
        Assert.False(ProfileUpdateValidationRule.IsValid(
            new ProfileUpdateObservation(today.AddDays(1), true, null, null, null), today));
        Assert.False(ProfileUpdateValidationRule.IsValid(
            new ProfileUpdateObservation(today.AddYears(-17), true, null, null, null), today));
        Assert.True(ProfileUpdateValidationRule.IsValid(
            new ProfileUpdateObservation(today.AddYears(-30), true, null, null, null), today));
        Assert.True(ProfileUpdateValidationRule.IsValid(
            new ProfileUpdateObservation(null, false, null, null, null), today));
    }

    [Fact]
    public void MissingAgeIsIneligibleRatherThanAssumedAdult()
    {
        Assert.Equal(BirthDateEligibility.MissingOrInvalid, BirthDateEligibilityRule.Assess(default, Today));
        Assert.Equal(BirthDateEligibility.MissingOrInvalid, BirthDateEligibilityRule.Assess(Today.AddDays(1), Today));
        Assert.Equal(BirthDateEligibility.Underage, BirthDateEligibilityRule.Assess(Today.AddYears(-17), Today));
        Assert.Equal(BirthDateEligibility.Eligible, BirthDateEligibilityRule.Assess(Today.AddYears(-18), Today));
    }
}
