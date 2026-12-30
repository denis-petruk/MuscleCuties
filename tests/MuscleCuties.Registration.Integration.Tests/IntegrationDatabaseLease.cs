using System.Collections;
using System.Runtime.CompilerServices;
using Npgsql;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
///     Holds one process-level lease before the suite runs, so two suite processes overlapping on one
///     server cannot interleave SERIALIZABLE writes and fail with SQLSTATE 40001. Advisory locks are
///     scoped to a database, so the lease always pins the server's maintenance <c>postgres</c> database
///     with one fixed key: every run on that server contends for the same lease, whichever fixture
///     database it uses. The connection is never pooled and stays open for the process lifetime, so the
///     server releases the lease when the process ends.
/// </summary>
internal static class IntegrationDatabaseLease
{
    /// <summary>The lease key; it is fixed across fixture databases: one suite per server.</summary>
    private const string LeaseKey = "mc-integration-suite";

    /// <summary>The maintenance database the lease lives in; advisory locks are per database.</summary>
    private const string MaintenanceDatabase = "postgres";

    /// <summary>The lease connection's application name, so the server log names its owner.</summary>
    private const string ApplicationName = "mc_integration_lease";

    private static readonly TimeSpan WaitInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromMinutes(15);

    /// <summary>The configured variables, preferred in this order when more than one is set.</summary>
    private static readonly string[] CandidateVariables =
    [
        "MC_SCHEMA_COMPATIBILITY_POSTGRES",
        "MC_REGISTRATION_WRITE_TEST_POSTGRES",
        "MC_INTEGRATION_POSTGRES"
    ];

    private static readonly object Gate = new();
    private static NpgsqlConnection? lease;

    /// <summary>
    ///     Takes the lease once per process when any integration database is configured; a run with no
    ///     integration database has nothing to serialize. A second call returns the lease already held.
    /// </summary>
    [ModuleInitializer]
    internal static void Acquire()
    {
        lock (Gate)
        {
            if (lease is not null)
                return;

            var (variable, configured) = FindConfiguredConnectionString();
            if (configured is null)
                return;

            var builder = new NpgsqlConnectionStringBuilder(configured)
            {
                Database = MaintenanceDatabase,
                Pooling = false,
                ApplicationName = ApplicationName
            };

            var candidate = new NpgsqlConnection(builder.ConnectionString);
            var acquired = false;
            try
            {
                try
                {
                    candidate.Open();
                }
                catch (Exception exception) when (exception is NpgsqlException or System.Net.Sockets.SocketException)
                {
                    throw new InvalidOperationException(
                        $"The integration database lease cannot connect to the '{MaintenanceDatabase}' " +
                        $"database for {variable}; refusing to run without the lease.", exception);
                }

                var waited = Stopwatch.StartNew();
                while (!TryTake(candidate))
                {
                    if (waited.Elapsed >= WaitLimit)
                        throw new InvalidOperationException(
                            $"FAIL: another integration suite still holds the '{MaintenanceDatabase}' " +
                            "database lease; rerun when it finishes.");

                    Console.WriteLine(
                        $"waiting for integration database lock {LeaseKey} in {MaintenanceDatabase} " +
                        "(held by another suite)");
                    Thread.Sleep(WaitInterval);
                }

                lease = candidate;
                acquired = true;
            }
            finally
            {
                if (!acquired)
                    candidate.Dispose();
            }
        }
    }

    /// <summary>Confirms this process still owns the lease; the fixture calls this instead of taking a second.</summary>
    internal static void EnsureHeld() => Acquire();

    /// <summary>Asks the server for the one key; the connection must stay open to keep holding it.</summary>
    private static bool TryTake(NpgsqlConnection connection)
    {
        using var command = new NpgsqlCommand(
            "SELECT pg_try_advisory_lock(hashtextextended(@key, 0))", connection);
        command.Parameters.AddWithValue("key", LeaseKey);
        return command.ExecuteScalar() is true;
    }

    /// <summary>The first configured connection string and the variable it came from.</summary>
    private static (string Variable, string? ConnectionString) FindConfiguredConnectionString()
    {
        foreach (var variable in CandidateVariables)
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
                return (variable, value);
        }

        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            var name = entry.Key?.ToString();
            if (name is null ||
                !name.StartsWith("MC_", StringComparison.Ordinal) ||
                !name.EndsWith("_POSTGRES", StringComparison.Ordinal))
                continue;

            var value = entry.Value?.ToString();
            if (!string.IsNullOrWhiteSpace(value))
                return (name, value);
        }

        return (string.Empty, null);
    }
}
