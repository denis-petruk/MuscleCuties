using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;

using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class WorkoutRecoverySpacingNoticeTests
{
    private const string FallbackCode = "SingleStrengthSessionForRecoverySpacing";
    private const string LegacySpacing = "StrengthSessionsReducedForMuscleRecovery";
    private const string Alternative = "Workout_Generation_RecoverySpacingAlternative";
    private const string ReducedVolume = "Workout_Generation_ReducedVolumeNotice";

    [Theory]
    [InlineData("Feasible", 1, FallbackCode, true)]
    [InlineData("Feasible", 2, FallbackCode, false)]
    [InlineData("Feasible", 0, FallbackCode, false)]
    [InlineData("Limited", 1, FallbackCode, false)]
    [InlineData("Feasible", 1, LegacySpacing, false)]
    [InlineData("Limited", 1, LegacySpacing, false)]
    public void Recovery_copy_requires_the_exact_feasible_alternative(
        string status, int count, string advisory, bool show)
    {
        var preview = Preview(status, count, advisory);

        Assert.Equal(show ? Alternative : null,
            StrengthPlanGenerationDisplayMapper.RecoverySpacingFallbackNotice(preview));
        var coverage = StrengthPlanGenerationDisplayMapper.CoverageNotes(preview);
        if (show)
            Assert.DoesNotContain(ReducedVolume, coverage);
        else
            Assert.Contains(ReducedVolume, coverage);
    }

    [Fact]
    public void The_typed_hard_duration_limit_is_the_actual_disabled_Apply_reason()
    {
        var preview = Preview("Limited", 1, LegacySpacing) with
        {
            LimitationCodes = ["SingleStrengthSessionCouldNotFitSessionDuration"]
        };

        Assert.True(StrengthPlanGenerationDisplayMapper.HasRecoverySpacingDurationLimit(preview));
        Assert.Equal("Workout_Generation_RecoverySpacingDurationLimit",
            StrengthPlanGenerationDecisions.ApplyUnavailableReason(preview, null,
                invalidated: false, uncertainAcceptance: false));
        Assert.Null(StrengthPlanGenerationDisplayMapper.RecoverySpacingFallbackNotice(preview));
    }

    [Fact]
    public void An_unknown_or_misplaced_duration_signal_never_invents_the_specific_limitation()
    {
        var preview = Preview("Limited", 1, "SingleStrengthSessionCouldNotFitSessionDuration");

        Assert.False(StrengthPlanGenerationDisplayMapper.HasRecoverySpacingDurationLimit(preview));
        Assert.Equal("Workout_Generation_LimitationGeneral",
            StrengthPlanGenerationDecisions.ApplyUnavailableReason(preview, null,
                invalidated: false, uncertainAcceptance: false));
    }

    private static StrengthPlanPreviewResponseV020 Preview(string status, int count, string advisory) =>
        new("synthetic", "1", "1", status, 1,
            Enumerable.Range(0, count)
                .Select(i => new StrengthPlanPreviewSessionV020("synthetic", "1", i, 60,
                    [], [], new Dictionary<string, string>()))
                .ToArray(),
            [], [], [advisory], RequiresReducedVolumeAcknowledgment: true);
}
