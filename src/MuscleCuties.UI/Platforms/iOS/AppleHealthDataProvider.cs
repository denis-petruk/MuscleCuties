using Foundation;
using HealthKit;
using Microsoft.Maui.ApplicationModel;
using MuscleCuties.Core.Services.Health;

namespace MuscleCuties.UI.Platforms.iOS;

/// <summary>HealthKit reader limited to the agreed signals: steps, sleep stages, active energy, resting heart</summary>
/// rate and HRV. Nothing else is requested, and nothing is written back.</summary>
public sealed class AppleHealthDataProvider : IHealthDataProvider, IHealthAuthorizationProvider, IHealthDataProviderDiagnostics, IDisposable
{
    private readonly HKHealthStore? _store;
    private bool _disposed;

    /// <summary>Opens the health store only when the device has Health data, so the provider can exist on a</summary>
    /// device without it.</summary>
    public AppleHealthDataProvider()
    {
        if (HKHealthStore.IsHealthDataAvailable)
        {
            _store = new HKHealthStore();
        }
    }

    /// <summary>The data source this provider reads.</summary>
    public HealthDataSource Source => HealthDataSource.AppleHealth;

    /// <summary>Name shown wherever the source is described.</summary>
    public string DisplayName => "Apple Health";

    /// <summary>Explains why syncing is not offered when HealthKit is missing.</summary>
    public string UnavailableMessage => "Apple Health is unavailable on this device.";

    /// <summary>Explains an empty read: usually a permission that was never granted rather than a lack of data.</summary>
    public string EmptyDataMessage => "No health data was available from Apple Health. Check permissions in Health settings and try again.";

    /// <summary>True when HealthKit exists on this device.</summary>
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(HKHealthStore.IsHealthDataAvailable);
    }

    /// <summary>Requests read access to exactly the five signal types and reports whether it was granted. The</summary>
    /// prompt is raised on the main thread, which HealthKit requires.</summary>
    public async Task<bool> RequestReadAuthorizationAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!HKHealthStore.IsHealthDataAvailable || _store == null)
        {
            return false;
        }

        var stepType = HKQuantityType.Create(HKQuantityTypeIdentifier.StepCount);
        var energyType = HKQuantityType.Create(HKQuantityTypeIdentifier.ActiveEnergyBurned);
        var rhrType = HKQuantityType.Create(HKQuantityTypeIdentifier.RestingHeartRate);
        var hrvType = HKQuantityType.Create(HKQuantityTypeIdentifier.HeartRateVariabilitySdnn);
        var sleepType = HKCategoryType.Create(HKCategoryTypeIdentifier.SleepAnalysis);

        var typesList = new List<NSObject>();
        if (stepType != null) typesList.Add(stepType);
        if (energyType != null) typesList.Add(energyType);
        if (rhrType != null) typesList.Add(rhrType);
        if (hrvType != null) typesList.Add(hrvType);
        if (sleepType != null) typesList.Add(sleepType);

        if (typesList.Count == 0)
        {
            return false;
        }

        var readTypes = new NSSet(typesList.ToArray());

        try
        {
            var (success, error) = await MainThread.InvokeOnMainThreadAsync(
                () => _store.RequestAuthorizationToShareAsync(new NSSet(), readTypes));

            return success && error == null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Today's steps only: the other signals already reach the summary on the day they are recorded.</summary>
    public async Task<bool> HasTodayDataAsync(DateTime today, CancellationToken cancellationToken = default)
    {
        if (!HKHealthStore.IsHealthDataAvailable || _store == null)
            return false;

        var predicate = HKQuery.GetPredicateForSamples(
            ToNSDate(today.Date), ToNSDate(today.Date.AddDays(1)), HKQueryOptions.None);
        var steps = await QuerySumAsync(HKQuantityType.Create(HKQuantityTypeIdentifier.StepCount), predicate,
            HKUnit.Count, cancellationToken);
        return steps > 0;
    }

    /// <summary>Owner-ratified calorie baseline window (2026-11-10 DK5): seven completed days, at least four with data.</summary>
    internal const int CompletedStepDays = 7;
    internal const int MinimumStepDays = 4;

    /// <summary>Builds the weekly summary from completed days only: a partial today never lowers an average, and a</summary>
    /// day with no samples counts as missing rather than zero.</summary>
    public async Task<HealthWeeklySummary?> ReadWeeklySummaryAsync(DateTime today, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!HKHealthStore.IsHealthDataAvailable || _store == null)
        {
            return null;
        }

        var start7d = today.Date.AddDays(-6);
        var end7d = today.Date.AddDays(1);

        var yesterdayStart = today.Date.AddDays(-1);
        var yesterdayEnd = today.Date;

        var lastNightStart = today.Date.AddDays(-1).AddHours(18);
        var lastNightEnd = today.Date.AddHours(12);

        var start3d = today.Date.AddDays(-2);

        var stepType = HKQuantityType.Create(HKQuantityTypeIdentifier.StepCount);
        var energyType = HKQuantityType.Create(HKQuantityTypeIdentifier.ActiveEnergyBurned);
        var rhrType = HKQuantityType.Create(HKQuantityTypeIdentifier.RestingHeartRate);
        var hrvType = HKQuantityType.Create(HKQuantityTypeIdentifier.HeartRateVariabilitySdnn);
        var sleepType = HKCategoryType.Create(HKCategoryTypeIdentifier.SleepAnalysis);

        var stepsYesterdayPredicate = HKQuery.GetPredicateForSamples(ToNSDate(yesterdayStart), ToNSDate(yesterdayEnd), HKQueryOptions.None);
        // Same completed-day window as the calorie step baseline (today-7 .. today-1).
        var energy7dPredicate = HKQuery.GetPredicateForSamples(ToNSDate(today.Date.AddDays(-CompletedStepDays)), ToNSDate(today.Date), HKQueryOptions.None);
        var lastNightSleepPredicate = HKQuery.GetPredicateForSamples(ToNSDate(lastNightStart), ToNSDate(lastNightEnd), HKQueryOptions.None);
        var sleep7dPredicate = HKQuery.GetPredicateForSamples(ToNSDate(start7d), ToNSDate(end7d), HKQueryOptions.None);

        var past48hStart = today.Date.AddDays(-1);
        var past48hPredicate = HKQuery.GetPredicateForSamples(ToNSDate(past48hStart), ToNSDate(end7d), HKQueryOptions.None);

        var bpmUnit = HKUnit.Count.UnitDividedBy(HKUnit.Minute);
        var msUnit = HKUnit.CreateSecondUnit(HKMetricPrefix.Milli);

        // Calorie baseline uses seven COMPLETED days (today-7 .. today-1). Each day is queried separately so a
        // missing day is "no data", not zero steps, and today's partial day never lowers the average.
        var completedDayStepTasks = Enumerable.Range(1, CompletedStepDays).Select(daysAgo =>
        {
            var dayStart = today.Date.AddDays(-daysAgo);
            var predicate = HKQuery.GetPredicateForSamples(ToNSDate(dayStart), ToNSDate(dayStart.AddDays(1)), HKQueryOptions.None);
            return QuerySumAsync(stepType, predicate, HKUnit.Count, cancellationToken);
        }).ToArray();
        var taskSteps7d = Task.WhenAll(completedDayStepTasks);
        var taskStepsYesterday = QuerySumAsync(stepType, stepsYesterdayPredicate, HKUnit.Count, cancellationToken);
        var taskEnergy7d = QuerySumAsync(energyType, energy7dPredicate, HKUnit.Kilocalorie, cancellationToken);
        var taskLastNightSleep = QuerySamplesAsync(sleepType, lastNightSleepPredicate, 0, null, cancellationToken);
        var taskSleep7d = QuerySamplesAsync(sleepType, sleep7dPredicate, 0, null, cancellationToken);
        var taskRhr = QueryMostRecentQuantityAsync(rhrType, past48hPredicate, bpmUnit, cancellationToken);
        var taskHrv = QueryMostRecentQuantityAsync(hrvType, past48hPredicate, msUnit, cancellationToken);

        await Task.WhenAll(
            taskSteps7d,
            taskStepsYesterday,
            taskEnergy7d,
            taskLastNightSleep,
            taskSleep7d,
            taskRhr,
            taskHrv);

        cancellationToken.ThrowIfCancellationRequested();

        var completedDaySteps = (await taskSteps7d)
            .Where(value => value.HasValue && value.Value > 0)
            .Select(value => value!.Value)
            .ToArray();
        var totalStepsYesterday = await taskStepsYesterday;
        var totalEnergy7d = await taskEnergy7d;
        var lastNightSamples = await taskLastNightSleep;
        var sleep7dSamples = await taskSleep7d;
        var recentRhr = await taskRhr;
        var recentHrv = await taskHrv;

        // Fewer than MinimumStepDays days with data means no reliable average: report none, not a low one.
        int averageSteps = completedDaySteps.Length >= MinimumStepDays
            ? (int)Math.Round(completedDaySteps.Average())
            : 0;
        int? yesterdaySteps = totalStepsYesterday.HasValue ? (int)Math.Round(totalStepsYesterday.Value) : null;
        double? averageActiveEnergyKcal = totalEnergy7d.HasValue ? Math.Round(totalEnergy7d.Value / 7.0, 1) : null;

        var lastNightHours = CalculateAsleepHours(lastNightSamples, lastNightStart, lastNightEnd, out var hasLastNightSleep);
        double? lastNightSleepHours = hasLastNightSleep ? Math.Round(lastNightHours, 1) : null;

        var total7dSleep = CalculateAsleepHours(sleep7dSamples, start7d, end7d, out var has7dSleep);
        var total3dSleep = CalculateAsleepHours(sleep7dSamples, start3d, end7d, out var has3dSleep);

        double averageSleepHours = has7dSleep ? Math.Round(total7dSleep / 7.0, 1) : 0.0;
        double? averageSleep3dHours = has3dSleep ? Math.Round(total3dSleep / 3.0, 1) : null;

        int sleepQualityScore = 0;
        if (lastNightSleepHours.HasValue)
        {
            var hours = lastNightSleepHours.Value;
            if (hours >= 8.0) sleepQualityScore = 5;
            else if (hours >= 7.0) sleepQualityScore = 4;
            else if (hours >= 6.0) sleepQualityScore = 3;
            else if (hours >= 4.5) sleepQualityScore = 2;
            else if (hours > 0.0) sleepQualityScore = 1;
            else sleepQualityScore = 0;
        }

        int restingHeartRate = recentRhr.HasValue ? (int)Math.Round(recentRhr.Value) : 0;
        int hrvScore = recentHrv.HasValue ? (int)Math.Round(recentHrv.Value) : 0;

        var hasAnyData = averageSteps > 0 ||
                         yesterdaySteps.HasValue ||
                         averageActiveEnergyKcal.HasValue ||
                         lastNightSleepHours.HasValue ||
                         averageSleepHours > 0 ||
                         averageSleep3dHours.HasValue ||
                         sleepQualityScore > 0 ||
                         restingHeartRate > 0 ||
                         hrvScore > 0;

        if (!hasAnyData)
        {
            return null;
        }

        return new HealthWeeklySummary(
            Source,
            start7d,
            today.Date,
            averageSteps,
            averageSleepHours,
            sleepQualityScore,
            restingHeartRate,
            hrvScore,
            DateTime.UtcNow,
            yesterdaySteps,
            lastNightSleepHours,
            averageActiveEnergyKcal,
            averageSleep3dHours);
    }

    /// <summary>The summed quantity of the samples the predicate matches.</summary>
    private async Task<double?> QuerySumAsync(
        HKQuantityType? quantityType,
        NSPredicate predicate,
        HKUnit unit,
        CancellationToken cancellationToken)
    {
        if (quantityType == null || _store == null)
        {
            return null;
        }

        var tcs = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var query = new HKStatisticsQuery(quantityType, predicate, HKStatisticsOptions.CumulativeSum, (_, result, error) =>
        {
            var sum = result?.SumQuantity();
            if (error != null || sum == null)
            {
                tcs.TrySetResult(null);
                return;
            }

            try
            {
                var val = sum.GetDoubleValue(unit);
                if (double.IsNaN(val) || double.IsInfinity(val) || val < 0)
                {
                    tcs.TrySetResult(null);
                }
                else
                {
                    tcs.TrySetResult(val);
                }
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        });

        await using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() =>
            {
                try { _store?.StopQuery(query); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[HealthKit] StopQuery failed ({ex.GetType().Name})."); }
                tcs.TrySetCanceled(cancellationToken);
            })
            : default;

        try
        {
            _store.ExecuteQuery(query);
        }
        catch
        {
            tcs.TrySetResult(null);
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>The samples the predicate matches.</summary>
    private async Task<HKSample[]?> QuerySamplesAsync(
        HKSampleType? sampleType,
        NSPredicate predicate,
        nuint limit,
        NSSortDescriptor[]? sortDescriptors,
        CancellationToken cancellationToken)
    {
        if (sampleType == null || _store == null)
        {
            return null;
        }

        var tcs = new TaskCompletionSource<HKSample[]?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var query = new HKSampleQuery(sampleType, predicate, limit, sortDescriptors, (_, results, error) =>
        {
            if (error != null || results == null)
            {
                tcs.TrySetResult(null);
                return;
            }

            tcs.TrySetResult(results);
        });

        await using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() =>
            {
                try { _store?.StopQuery(query); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[HealthKit] StopQuery failed ({ex.GetType().Name})."); }
                tcs.TrySetCanceled(cancellationToken);
            })
            : default;

        try
        {
            _store.ExecuteQuery(query);
        }
        catch
        {
            tcs.TrySetResult(null);
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>The most recent quantity the predicate matches.</summary>
    private async Task<double?> QueryMostRecentQuantityAsync(
        HKQuantityType? quantityType,
        NSPredicate predicate,
        HKUnit unit,
        CancellationToken cancellationToken)
    {
        if (quantityType == null || _store == null)
        {
            return null;
        }

        var tcs = new TaskCompletionSource<double?>(TaskCreationOptions.RunContinuationsAsynchronously);

        var sortDescriptor = new NSSortDescriptor(HKSample.SortIdentifierEndDate, false);
        var query = new HKSampleQuery(quantityType, predicate, (nuint)1, new[] { sortDescriptor }, (_, results, error) =>
        {
            if (error != null || results == null || results.Length == 0)
            {
                tcs.TrySetResult(null);
                return;
            }

            try
            {
                if (results[0] is HKQuantitySample qs)
                {
                    var val = qs.Quantity.GetDoubleValue(unit);
                    if (double.IsNaN(val) || double.IsInfinity(val) || val <= 0)
                    {
                        tcs.TrySetResult(null);
                    }
                    else
                    {
                        tcs.TrySetResult(val);
                    }
                }
                else
                {
                    tcs.TrySetResult(null);
                }
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        });

        await using var registration = cancellationToken.CanBeCanceled
            ? cancellationToken.Register(() =>
            {
                try { _store?.StopQuery(query); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine($"[HealthKit] StopQuery failed ({ex.GetType().Name})."); }
                tcs.TrySetCanceled(cancellationToken);
            })
            : default;

        try
        {
            _store.ExecuteQuery(query);
        }
        catch
        {
            tcs.TrySetResult(null);
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>Sums the asleep intervals that overlap the window, so a night spanning midnight is counted once</summary>
    /// and only its overlapping part. Reports whether any real sleep sample existed, which distinguishes</summary>
    /// "no sleep recorded" from "zero hours asleep".</summary>
    private static double CalculateAsleepHours(HKSample[]? samples, DateTime windowStart, DateTime windowEnd, out bool hasAnyAsleepSamples)
    {
        hasAnyAsleepSamples = false;
        if (samples == null || samples.Length == 0)
        {
            return 0.0;
        }

        var windowStartUtc = ToUtcDateTime(windowStart);
        var windowEndUtc = ToUtcDateTime(windowEnd);
        var intervals = new List<(DateTime Start, DateTime End)>();

        foreach (var s in samples)
        {
            if (s is HKCategorySample cs && IsAsleepValue((nint)cs.Value))
            {
                hasAnyAsleepSamples = true;
                var sampleStart = ToDateTimeUtc(cs.StartDate);
                var sampleEnd = ToDateTimeUtc(cs.EndDate);

                var start = sampleStart < windowStartUtc ? windowStartUtc : sampleStart;
                var end = sampleEnd > windowEndUtc ? windowEndUtc : sampleEnd;
                if (end > start)
                {
                    intervals.Add((start, end));
                }
            }
        }

        // Overlapping asleep samples from several sources (watch, phone, third-party apps) must not be double counted.
        return MergedHours(intervals);
    }

    /// <summary>Total hours covered by the union of the intervals (pure; no HealthKit types).</summary>
    internal static double MergedHours(IEnumerable<(DateTime Start, DateTime End)> intervals)
    {
        var ordered = intervals.OrderBy(i => i.Start).ToList();
        double totalSeconds = 0.0;
        DateTime? currentStart = null;
        DateTime currentEnd = DateTime.MinValue;
        foreach (var (start, end) in ordered)
        {
            if (currentStart is null || start > currentEnd)
            {
                if (currentStart is not null)
                {
                    totalSeconds += (currentEnd - currentStart.Value).TotalSeconds;
                }
                currentStart = start;
                currentEnd = end;
            }
            else if (end > currentEnd)
            {
                currentEnd = end;
            }
        }
        if (currentStart is not null)
        {
            totalSeconds += (currentEnd - currentStart.Value).TotalSeconds;
        }

        var hours = totalSeconds / 3600.0;
        return double.IsNaN(hours) || double.IsInfinity(hours) ? 0.0 : hours;
    }

    /// <summary>True for the asleep categories, including the core, deep and REM stages. In-bed and awake samples</summary>
    /// are deliberately not sleep.</summary>
    private static bool IsAsleepValue(nint value)
    {
        return value == (nint)HKCategoryValueSleepAnalysis.Asleep ||
               value == (nint)HKCategoryValueSleepAnalysis.AsleepCore ||
               value == (nint)HKCategoryValueSleepAnalysis.AsleepDeep ||
               value == (nint)HKCategoryValueSleepAnalysis.AsleepREM;
    }

    /// <summary>Converts a local date for a HealthKit predicate.</summary>
    private static NSDate ToNSDate(DateTime dateTime)
    {
        var utc = ToUtcDateTime(dateTime);
        return (NSDate)utc;
    }

    /// <summary>Treats an unspecified kind as local and returns UTC, which is the only form the interval maths is</summary>
    /// valid in.</summary>
    private static DateTime ToUtcDateTime(DateTime dateTime)
    {
        return dateTime.Kind == DateTimeKind.Utc
            ? dateTime
            : DateTime.SpecifyKind(dateTime, DateTimeKind.Local).ToUniversalTime();
    }

    /// <summary>A HealthKit timestamp as UTC.</summary>
    private static DateTime ToDateTimeUtc(NSDate nsDate)
    {
        return ((DateTime)nsDate).ToUniversalTime();
    }

    /// <summary>Releases the health store.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _store?.Dispose();
    }
}
