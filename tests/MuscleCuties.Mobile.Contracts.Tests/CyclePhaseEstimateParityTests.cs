using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UseCases.Features.Cycle.Contracts;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The calendar in the app and the server's overview read the same logs the same way.</summary>
public sealed class CyclePhaseEstimateParityTests
{
    private const int Length = 28;
    private static readonly DateOnly Start = new(2026, 11, 2);

    [Theory]
    [InlineData("1M")]
    [InlineData("1M 2M 3M 4M 5M")]
    [InlineData("1M 2M 4M 7M 10M")]
    [InlineData("3M 5M")]
    [InlineData("1M 2M 12O")]
    [InlineData("1M 6O 7M")]
    public async Task The_app_estimates_every_day_as_the_server_does(string logs)
    {
        var parsed = logs.Split(' ').Select(item => (Day: int.Parse(item[..^1]),
            Phase: item[^1] == 'M' ? CyclePhaseDto.Menstrual : CyclePhaseDto.Ovulatory)).ToArray();
        // The page is read on the last logged day, so every later day is the app's own estimate.
        var today = parsed[^1].Day;
        var prediction = await ServerAsync(parsed, today);

        for (var day = 1; day <= Length; day++)
        {
            var server = await ServerAsync(parsed, day);
            Assert.True(server.CurrentPhase == Client(parsed, prediction, day, today).ToString(), $"day {day}: {server.CurrentPhase}");
        }
    }

    [Fact]
    public async Task Daily_flow_logs_leave_the_calendar_as_the_first_day_alone_does()
    {
        (int, CyclePhaseDto)[] first = [(1, CyclePhaseDto.Menstrual)];
        var daily = Enumerable.Range(1, 5).Select(day => (day, CyclePhaseDto.Menstrual)).ToArray();
        for (var day = 1; day <= Length; day++)
            Assert.Equal(Client(first, await ServerAsync(first, 5), day, 5), Client(daily, await ServerAsync(daily, 5), day, 5));
    }

    private static CyclePhaseDto Client((int Day, CyclePhaseDto Phase)[] logs, CyclePredictionProjection prediction, int day, int today)
    {
        var start = Start.ToDateTime(TimeOnly.MinValue);
        var summary = new CyclePredictionSummary(prediction.HasActiveCycle, start, prediction.CurrentDay,
            prediction.PredictedCycleLength, Enum.Parse<CyclePhaseDto>(prediction.CurrentPhase), null, 0, null, null, null,
            prediction.PredictionSource);
        return CycleCalendarItemBuilder.CreateCalendarDayItem(start.AddDays(day - 1), summary,
            [.. logs.Select(log => new CyclePhaseEntry(log.Day, 1, log.Phase, FlowIntensityDto.Medium, start.AddDays(log.Day - 1), null, start))],
            [new CycleHistoryItem(1, start, null, 0)], null, start.AddDays(today - 1), start, false,
            new CyclePhaseProjectionUseCase()).Phase;
    }

    private static Task<CyclePredictionProjection> ServerAsync((int Day, CyclePhaseDto Phase)[] logs, int today) =>
        new CycleHistoryUseCase(new Store(new CyclePredictionInputs([new CycleObservation(Guid.NewGuid(), Start, null, 0)], Length,
            [.. logs.Where(log => log.Day <= today).Select(log => new CycleManualPhaseLog(log.Phase.ToString(), Start.AddDays(log.Day - 1)))])))
            .ProjectPredictionAsync(Guid.NewGuid(), Start.AddDays(today - 1));

    private sealed class Store(CyclePredictionInputs inputs) : ICycleHistoryStore
    {
        public Task<CyclePredictionInputs> LoadPredictionInputsAsync(Guid userId, DateOnly today,
            CancellationToken cancellationToken) => Task.FromResult(inputs);
        public Task<CycleHistorySnapshot> LoadAsync(Guid userId, DateOnly from, DateOnly through,
            CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<CycleObservation?> SaveCycleAsync(SaveCycleObservation request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<CycleSymptom?> SaveSymptomAsync(SaveCycleSymptom request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<bool> DeleteSymptomAsync(Guid userId, Guid symptomId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
