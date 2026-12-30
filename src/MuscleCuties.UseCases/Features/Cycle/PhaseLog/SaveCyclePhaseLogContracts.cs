using MuscleCuties.UseCases.Features.Cycle.Contracts;

namespace MuscleCuties.UseCases.Features.Cycle.PhaseLog;

/// <summary>Authenticated owner and local calendar date identify the corrected phase log. IsPeriodStart is true only
/// when she said that her period started that day; a client that does not know the field leaves it null.</summary>
public sealed record SaveCyclePhaseLogInput(
    string? OwnerId,
    DateOnly LocalDate,
    CyclePhaseDto Phase,
    FlowIntensityDto? FlowIntensity = null,
    string? Note = null,
    bool? IsPeriodStart = null);

/// <summary>How saving a phase log ended, so the client can offer the right next step.</summary>
public enum SaveCyclePhaseLogOutcomeKind
{
    Saved,
    InvalidInput,
    Conflict,
    PhaseOrderConflict
}

/// <summary>A persistence-free result; SuggestedPhase is populated for phase-order conflicts.</summary>
public sealed record SaveCyclePhaseLogOutput(
    SaveCyclePhaseLogOutcomeKind Outcome,
    CyclePhaseDto? SuggestedPhase = null);

/// <summary>Saves a day's phase log.</summary>
public interface ISaveCyclePhaseLogUseCase
{
    Task<SaveCyclePhaseLogOutput> ExecuteAsync(
        SaveCyclePhaseLogInput input,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Performs owner/date upsert, legacy neighbor-order checks, and legacy note normalization
/// (trim, blank to null, cap at 1000 characters). Null flow preserves the existing day's flow.
/// An Unknown phase with a flow records the flow alone: no cycle, and a stored phase stays.
/// </summary>
public interface ICyclePhaseLogStore
{
    Task<SaveCyclePhaseLogOutput> UpsertAsync(
        SaveCyclePhaseLogInput input,
        CancellationToken cancellationToken);

    /// <summary>Takes back the period start recorded on a day. A day that is no start is left as it is and counts as
    /// done, so a repeated call is harmless.</summary>
    Task<SaveCyclePhaseLogOutput> RemoveStartAsync(Guid ownerId, DateOnly localDate, CancellationToken cancellationToken);
}
