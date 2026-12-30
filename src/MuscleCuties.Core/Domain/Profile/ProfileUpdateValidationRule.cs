using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.Core.Domain.Onboarding;

namespace MuscleCuties.Core.Domain.Profile;

/// <summary>The fields of one profile update, which the rule checks.</summary>
public sealed record ProfileUpdateObservation(
    DateOnly? DateOfBirth,
    bool SetDateOfBirth,
    decimal? HeightCm,
    decimal? WeightKg,
    int? CycleLength);

/// <summary>Validates a profile update, naming every refused field rather than the first.</summary>
public static class ProfileUpdateValidationRule
{
    public const decimal MinimumHeightCm = 50m;
    public const decimal MaximumHeightCm = 280m;
    public const decimal MinimumWeightKg = 20m;
    public const decimal MaximumWeightKg = 400m;

    /// <summary>True when height, weight and cycle length are each inside their accepted ranges.</summary>
    public static bool IsValidRequiredMeasurements(float heightCm, float weightKg, int cycleLength) =>
        IsValidHeight(heightCm) &&
        IsValidWeight(weightKg) &&
        IsValidCycleLength(cycleLength);

    /// <summary>Height and weight only, for a save that leaves an unset cycle length untouched.</summary>
    public static bool IsValidRequiredBodyMeasurements(float heightCm, float weightKg) =>
        IsValidHeight(heightCm) && IsValidWeight(weightKg);

    /// <summary>Whether the update may be stored as submitted.</summary>
    public static bool IsValid(ProfileUpdateObservation? update, DateOnly today)
    {
        if (update is null)
            return false;

        // Setting the date means supplying one: a missing, future or underage date is refused instead of
        // clearing or replacing a stored eligible date.
        if (update.SetDateOfBirth &&
            (update.DateOfBirth is not { } birthDate ||
             BirthDateEligibilityRule.Assess(birthDate.ToDateTime(TimeOnly.MinValue), today.ToDateTime(TimeOnly.MinValue))
                 != BirthDateEligibility.Eligible))
            return false;

        if (update.HeightCm is { } height && !IsValidHeight((double)height))
            return false;
        if (update.WeightKg is { } weight && !IsValidWeight((double)weight))
            return false;
        if (update.CycleLength is { } cycleLength && !IsValidCycleLength(cycleLength))
            return false;
        return true;
    }

    /// <summary>True when the height falls in the range the profile accepts.</summary>
    private static bool IsValidHeight(double heightCm) =>
        double.IsFinite(heightCm) && heightCm >= (double)MinimumHeightCm &&
        heightCm <= (double)MaximumHeightCm;

    /// <summary>True when the weight falls in the range the profile accepts.</summary>
    private static bool IsValidWeight(double weightKg) =>
        double.IsFinite(weightKg) && weightKg >= (double)MinimumWeightKg &&
        weightKg <= (double)MaximumWeightKg;

    /// <summary>True when the cycle length falls in the range the profile accepts.</summary>
    private static bool IsValidCycleLength(int cycleLength) =>
        cycleLength >= CycleLengthLimits.Minimum && cycleLength <= CycleLengthLimits.Maximum;
}
