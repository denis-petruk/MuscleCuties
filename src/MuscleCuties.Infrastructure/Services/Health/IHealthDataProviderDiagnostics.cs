namespace MuscleCuties.Core.Services.Health;

/// <summary>The diagnostics a provider can report about itself, for the settings page's status line.</summary>
public interface IHealthDataProviderDiagnostics
{
    string UnavailableMessage { get; }
    string EmptyDataMessage { get; }

    /// <summary>True when today already has samples, which also shows that read access is on.</summary>
    Task<bool> HasTodayDataAsync(DateTime today, CancellationToken cancellationToken = default);
}
