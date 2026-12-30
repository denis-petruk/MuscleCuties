using MuscleCuties.Core.Domain.Cycle;
using MuscleCuties.UseCases.Features.Cycle.Contracts;

namespace MuscleCuties.UseCases.Features.Cycle.PhaseLog;

/// <summary>Saves a phase log, creating the cycle row first when none covers the day.</summary>
public sealed class SaveCyclePhaseLogUseCase(ICyclePhaseLogStore store) : ISaveCyclePhaseLogUseCase
{
    /// <summary>Saves one day's phase log and reports what changed.</summary>
    public Task<SaveCyclePhaseLogOutput> ExecuteAsync(
        SaveCyclePhaseLogInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (string.IsNullOrWhiteSpace(input.OwnerId))
            return Task.FromResult(new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.InvalidInput));

        // Without a phase there is only a flow to record, and a start always has one.
        var hasPhase = input.Phase != CyclePhaseDto.Unknown;
        if (!hasPhase && (input.FlowIntensity is null || input.IsPeriodStart == true))
            return Task.FromResult(new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.InvalidInput));

        try
        {
            var phase = hasPhase ? CycleContractMapper.ToCore(input.Phase) : (MuscleCuties.Core.Models.Enums.Cycle.CyclePhase?)null;
            var flowIntensity = input.FlowIntensity is { } requestedFlow
                ? CycleContractMapper.ToCore(requestedFlow)
                : (MuscleCuties.Core.Models.Enums.Cycle.FlowIntensity?)null;
            CycleQuickLogRule.Validate(new CycleQuickLogInput(
                input.LocalDate.ToDateTime(TimeOnly.MinValue), false,
                flowIntensity, [], phase, input.Note));
        }
        catch (ArgumentException)
        {
            return Task.FromResult(new SaveCyclePhaseLogOutput(SaveCyclePhaseLogOutcomeKind.InvalidInput));
        }

        return store.UpsertAsync(input, cancellationToken);
    }
}
