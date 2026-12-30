using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Discovery-time guard for the database-backed integration suite. A missing fixture must
/// produce one clear skip reason on every affected test, not a cascade of connection errors.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (PostgresTestEnvironment.IsConfigured) return;
        Skip = PostgresTestEnvironment.SkipReason;
    }
}

/// <summary>
/// Discovery-time guard for the real S3 photo round-trip. The test needs both the database
/// fixture and configured storage credentials; without either it skips instead of failing the suite.
/// </summary>
public sealed class PhotoStorageFactAttribute : FactAttribute
{
    public PhotoStorageFactAttribute()
    {
        if (!PostgresTestEnvironment.IsConfigured)
        {
            Skip = PostgresTestEnvironment.SkipReason;
            return;
        }

        var storageSkipReason = PhotoStorageTestEnvironment.SkipReason;
        if (storageSkipReason is not null) Skip = storageSkipReason;
    }
}

/// <inheritdoc cref="PostgresFactAttribute"/>
public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (PostgresTestEnvironment.IsConfigured) return;
        Skip = PostgresTestEnvironment.SkipReason;
    }
}

/// <summary>The storage settings the real upload-then-fetch test needs, checked before test discovery.</summary>
internal static class PhotoStorageTestEnvironment
{
    private const string BucketVariable = "Storage__S3__BucketName";
    private const string RegionVariable = "Storage__S3__Region";
    private const string AccessKeyVariable = "Storage__S3__AccessKeyId";
    private const string SecretKeyVariable = "Storage__S3__SecretAccessKey";
    private const string AwsAccessKeyVariable = "AWS_ACCESS_KEY_ID";
    private const string AwsSecretKeyVariable = "AWS_SECRET_ACCESS_KEY";

    /// <summary>Why the real storage test must skip, or null when the bucket and credentials are present.</summary>
    public static string? SkipReason
    {
        get
        {
            if (IsPresent(BucketVariable) && IsPresent(RegionVariable) &&
                (IsPresent(AccessKeyVariable) || IsPresent(AwsAccessKeyVariable)) &&
                (IsPresent(SecretKeyVariable) || IsPresent(AwsSecretKeyVariable)))
                return null;

            return "S3 photo storage credentials are not configured. Set Storage__S3__BucketName, " +
                   "Storage__S3__Region, and AWS_ACCESS_KEY_ID/AWS_SECRET_ACCESS_KEY (or " +
                   "Storage__S3__AccessKeyId/Storage__S3__SecretAccessKey; add AWS_SESSION_TOKEN for " +
                   "temporary credentials), then rerun. The real upload-then-fetch round-trip test skips " +
                   "without them.";
        }
    }

    private static bool IsPresent(string variable) =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable));
}

internal static class PostgresTestEnvironment
{
    public const string MarkerVariable = "MC_INTEGRATION_POSTGRES";

    public static bool IsConfigured =>
        string.Equals(Environment.GetEnvironmentVariable(MarkerVariable), "1", StringComparison.Ordinal);

    public const string SkipReason =
        "PostgreSQL integration fixtures are not configured. Source the repository .env " +
        "(set -a; . ./.env; set +a) so MC_INTEGRATION_POSTGRES=1 and the MC_*_POSTGRES connection " +
        "variables are exported, confirm a local PostgreSQL server accepts connections, then rerun.";

    public static string RequireConnection(string variable)
    {
        var value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(value)) return value;
        throw new InvalidOperationException(
            $"{variable} is not set. Source the repository .env (set -a; . ./.env; set +a) so " +
            "MC_INTEGRATION_POSTGRES=1 and the MC_*_POSTGRES connection variables are exported, then rerun.");
    }
}
