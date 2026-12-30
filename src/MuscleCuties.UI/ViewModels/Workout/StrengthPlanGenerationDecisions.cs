using MuscleCuties.UseCases.Features.Workout.Planning;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>
/// The planning page's activation and Apply-availability decisions, kept free of MAUI so they can be
/// exercised directly. The view model delegates to these members; it does not repeat their logic.
/// </summary>
internal static class StrengthPlanGenerationDecisions
{
    internal const string FeasibleStatus = "Feasible";
    internal const string PlanChangedKey = "Workout_Generation_PlanChanged";
    internal const string PreviewNotSavedKey = "Workout_Generation_PreviewNotSaved";
    internal const string PreviewLeaseUnavailableKey = "Workout_Generation_PreviewLeaseUnavailable";
    internal const string NoStrengthSessionsKey = "Workout_Generation_ApplyUnavailableNoStrengthSessions";
    internal const string NoSafeStrengthContentRemainingKey =
        "Workout_Generation_Reason_NoSafeStrengthContentRemaining";
    private const string NoSafeStrengthStyleFitCode = "NoSafeStrengthStyleFit";

    /// <summary>Prepare Apply only while the exact preview is current across confirmation and lease renewal.</summary>
    internal static async Task<(AcceptStrengthPlanProposalRequestV020? Request, bool InvalidLease)> PrepareApplyAsync(
        StrengthPlanProposalCreatedV020 proposal, bool fromApplyTap, bool replacementDisclosedUpFront,
        Func<string, Task<bool>>? confirmReplacementAsync, Func<string> replacementSummary,
        Func<PlanningLeaseRequest, Task<PlanningLeaseResult>> renewAsync, Func<bool> isCurrent)
    {
        if (!isCurrent() || (proposal.ReplacesExistingPlan && !fromApplyTap))
            return (null, false);

        if (proposal.Lease is not { } lease)
            return (null, true);

        if (!await ConfirmReplacementAsync(proposal, replacementDisclosedUpFront, confirmReplacementAsync,
                replacementSummary) || !isCurrent())
            return (null, false);

        var renewed = await renewAsync(new PlanningLeaseRequest(proposal.ProposalId, lease.LeaseId, lease.Fence));
        if (!isCurrent())
            return (null, false);

        if (renewed.Lease is null || string.Equals(renewed.Status, "Stale", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(renewed.Status, "Expired", StringComparison.OrdinalIgnoreCase))
            return (null, true);

        return (BuildAcceptance(proposal, renewed.Lease, fromApplyTap), false);
    }

    /// <summary>
    /// Apply is the user's acceptance. A replacement whose consequence was not disclosed on an
    /// initiating Generate/Regenerate is stated once more before it is sent; declining keeps the
    /// active plan and sends nothing.
    /// </summary>
    private static async Task<bool> ConfirmReplacementAsync(StrengthPlanProposalCreatedV020 proposal,
        bool replacementDisclosedUpFront, Func<string, Task<bool>>? confirmReplacementAsync,
        Func<string> replacementSummary)
    {
        if (!WorkoutPlanningFlow.RequiresReplacementConfirmation(proposal.ReplacesExistingPlan,
                replacementDisclosedUpFront))
            return true;

        return confirmReplacementAsync is not null && await confirmReplacementAsync(replacementSummary());
    }

    /// <summary>Cross the Accept request boundary only while the preview remains the user's current intent.</summary>
    internal static Task<AcceptStrengthPlanProposalResultV020>? DispatchApplyIfCurrent(
        AcceptStrengthPlanProposalRequestV020? request, Func<bool> isCurrent,
        Func<AcceptStrengthPlanProposalRequestV020, Task<AcceptStrengthPlanProposalResultV020>> acceptAsync) =>
        request is not null && isCurrent() ? acceptAsync(request) : null;

    /// <summary>Everything the Apply tap accepts for the visible preview and its live lease.</summary>
    private static AcceptStrengthPlanProposalRequestV020 BuildAcceptance(StrengthPlanProposalCreatedV020 proposal,
        PlanningLeaseDto lease, bool fromApplyTap = true)
    {
        var acceptance = WorkoutPlanningFlow.AcceptanceAcknowledgments(
            proposal.ReplacesExistingPlan,
            proposal.Preview.RequiresReducedVolumeAcknowledgment());
        return new AcceptStrengthPlanProposalRequestV020(
            proposal.ProposalId, lease.LeaseId, lease.Fence, proposal.ProposalVersion,
            ReplacementConfirmed: acceptance.ReplacementConfirmed,
            ReducedVolumeAcknowledged: fromApplyTap && proposal.Preview.RequiresReducedVolumeAcknowledgment());
    }

    /// <summary>
    /// U-04/U-05: the reason Apply is unavailable for the visible preview, in the user's language, or
    /// an empty string when nothing about the preview blocks Apply. Every disabled-Apply state that a
    /// person can see has a reason; transient states (busy, already applied) are not reasons.
    /// </summary>
    public static string ApplyUnavailableReason(StrengthPlanPreviewResponseV020? preview,
        StrengthPlanProposalCreatedV020? proposal, bool invalidated, bool uncertainAcceptance)
    {
        if (preview is null)
            return string.Empty;

        if (invalidated && !uncertainAcceptance)
            return UiTextCatalog.Get(PlanChangedKey);

        if (!string.Equals(preview.Status, FeasibleStatus, StringComparison.Ordinal))
            return StrengthPlanGenerationDisplayMapper.GetPreviewLimitationMessage(preview);

        if (proposal is not { IsPersisted: true })
            return UiTextCatalog.Get(PreviewNotSavedKey);

        if (proposal.Lease is null)
            return UiTextCatalog.Get(PreviewLeaseUnavailableKey);

        if (preview.Sessions.Count == 0)
            return UiTextCatalog.Get(preview.AdvisoryCodes.Contains(NoSafeStrengthStyleFitCode)
                ? NoSafeStrengthContentRemainingKey
                : NoStrengthSessionsKey);

        return string.Empty;
    }
}

/// <summary>Reads the acknowledgment a preview demands. The server's flag is not the only source: an advisory code</summary>
/// that reduced volume also requires the user to accept it, so a plan never starts on less training than was</summary>
/// asked for without that being seen.</summary>
public static class StrengthPlanPreviewExtensions
{
    private static readonly HashSet<string> ReducedVolumeCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ReducedVolume",
        "VolumeReduction",
        "HighVolumeConservativeStart"
    };

    /// <summary>True when the preview either says so outright or carries a volume-reduction advisory; a preview that</summary>
    /// failed to load demands nothing.</summary>
    public static bool RequiresReducedVolumeAcknowledgment(this StrengthPlanPreviewResponseV020? preview)
    {
        if (preview is null)
            return false;

        if (preview.RequiresReducedVolumeAcknowledgment)
            return true;

        if (preview.AdvisoryCodes.Any(code => ReducedVolumeCodes.Contains(code)))
            return true;

        if (preview.LimitationCodes.Any(code => ReducedVolumeCodes.Contains(code)))
            return true;

        if (preview.MixedActivitySchedule?.InputReasonCodes.Any(code => ReducedVolumeCodes.Contains(code)) == true)
            return true;

        return preview.MixedActivitySchedule?.Activities.Any(
            decision => decision.ReasonCodes.Any(code => ReducedVolumeCodes.Contains(code))) == true;
    }
}
