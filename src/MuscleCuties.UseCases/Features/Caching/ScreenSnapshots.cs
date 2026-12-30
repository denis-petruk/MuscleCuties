using System.Text.RegularExpressions;

namespace MuscleCuties.UseCases.Features.Caching;

/// <summary>Identifies one stored screen payload. The account is passed beside it, never inside it.</summary>
/// <param name="Screen">Stable screen name, lowercase letters, digits and hyphens. Photo and vault screens are refused.</param>
/// <param name="LocalDate">Device-local day for screens whose numbers are day-bound. Null for day-free screens.</param>
/// <param name="Culture">App culture (for example "en-US") when the payload holds localised text. Null otherwise.</param>
/// <param name="SchemaVersion">Payload shape version. An entry written under another version is deleted on read.</param>
public sealed record ScreenSnapshotKey(
    string Screen,
    DateOnly? LocalDate = null,
    string? Culture = null,
    int SchemaVersion = 1)
{
    private static readonly Regex ScreenPattern = new("^[a-z][a-z0-9-]{0,39}$", RegexOptions.CultureInvariant);
    private static readonly Regex CulturePattern = new("^[a-z]{2,3}(-[a-z0-9]{1,8})?$", RegexOptions.CultureInvariant);

    /// <summary>True when the key names a screen the cache may store.</summary>
    public bool IsValid =>
        SchemaVersion is >= 1 and <= 999 &&
        Screen is { } screen && ScreenPattern.IsMatch(screen) &&
        // Private photo vault content is never written to the snapshot cache.
        !screen.StartsWith("photo", StringComparison.Ordinal) &&
        !screen.StartsWith("vault", StringComparison.Ordinal) &&
        (Culture is null || CulturePattern.IsMatch(Culture.ToLowerInvariant()));

    /// <summary>The culture in the form the cache stores it (lowercase), or null.</summary>
    public string? NormalizedCulture => Culture?.ToLowerInvariant();
}

/// <summary>Limits applied to every screen snapshot. Values are part of the contract: changing them changes what a
/// device keeps.</summary>
public static class ScreenSnapshotPolicy
{
    /// <summary>Largest single encrypted payload, before encryption.</summary>
    public const int MaximumPayloadBytes = 512 * 1024;

    /// <summary>Total bytes of screen snapshots kept per account on the device.</summary>
    public const long MaximumTotalBytes = 4L * 1024 * 1024;

    /// <summary>A snapshot older than this is deleted instead of shown.</summary>
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(7);

    /// <summary>Day-bound snapshots older than yesterday are deleted.</summary>
    public const int KeptDayBoundDays = 1;

    /// <summary>How old a snapshot may be before it is reported as stale. It still hydrates; the caller shows it as
    /// stale.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromHours(12);
}

/// <summary>Decides whether the device owner has passed any lock before a snapshot is shown. The cache refuses to
/// return screen payloads when this returns false, and when no gate is registered it refuses all of them.</summary>
public interface ISnapshotAccessGate
{
    Task<bool> IsUnlockedAsync(Guid accountId, CancellationToken cancellationToken = default);
}
