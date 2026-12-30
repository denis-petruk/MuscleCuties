using System.Text;
using Amazon.Lambda.Core;
using MuscleCuties.DbMaintenance;
using Npgsql;

[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.SystemTextJson.DefaultLambdaJsonSerializer))]

namespace MuscleCuties.DbMaintenance.Lambda;

/// <summary>
///     The only input this function accepts: one allowlisted maintenance command, plus the caller's
///     self-description for the audit row. The caller value is untrusted; the trusted target ARN is
///     taken from the Lambda context.
/// </summary>
public sealed record MaintenanceRequest(string? Command, string? RequestedBy = null);

/// <summary>The command's outcome, returned to the caller instead of being left only in CloudWatch.</summary>
public sealed record MaintenanceResponse(
    string Command,
    int ExitCode,
    string Output,
    string Error,
    string? AuditError);

/// <summary>
///     The commands an explicit in-VPC invocation may run. Deliberately narrower than the CLI: <c>dbinit</c>
///     and <c>baseline-script</c> provision or overwrite a schema and stay with the operator.
/// </summary>
public static class MaintenanceCommandPolicy
{
    private static readonly HashSet<string> AllowedCommands =
        new(StringComparer.Ordinal) { "dbcheck", "migrate", "seed", "import-foods", "foodcheck" };

    /// <summary>True when the command is one the maintenance function may run.</summary>
    public static bool IsAllowed(string? command) =>
        command is not null && AllowedCommands.Contains(command.Trim().ToLowerInvariant());
}

/// <summary>
///     Runs <c>DbMaintenance</c> inside the VPC after the database loses its public route. The CLI keeps
///     refusing Lambda on its own; only this explicit invocation passes <c>allowInLambda</c>, so a cold start
///     can never migrate. The connection string reaches the function only as the environment value the
///     template resolves from Secrets Manager at deploy time.
/// </summary>
public sealed class Function
{
    internal const string ConnectionStringKey = "ConnectionStrings__PostgreSql";
    private const string UnknownCaller = "unknown-caller";
    private const int MaxCallerLength = 200;
    private const int MaxAuditedOutputLength = 4000;
    private const int LockOwnershipPollMilliseconds = 1000;
    private const int FailureExitCode = 1;
    private const int UnreachableExitCode = 3;
    private const int DeploymentLockAcquireTimeoutSeconds = 5;
    private const int DeploymentLockPollMilliseconds = 100;
    private const string InsertAuditSql = """
        INSERT INTO ops.maintenance_runs
            (run_id, command, requested_by, target_function_arn, started_at_utc, finished_at_utc, exit_code, output)
        VALUES
            (@run_id, @command, @requested_by, @target_function_arn, @started_at, now(), @exit_code, @output)
        """;

    /// <summary>
    ///     Acquires the deployment lock, or returns null when another run holds it. Internal so a test can
    ///     drive the refused path without PostgreSQL; the handler always uses the real session lock.
    /// </summary>
    internal Func<string, Task<NpgsqlConnection?>> DeploymentLockAcquirer { get; set; } =
        TryAcquireDeploymentLockAsync;

    /// <summary>Runs one allowlisted command and records it, returning the command's own exit code.</summary>
    public async Task<MaintenanceResponse> FunctionHandler(MaintenanceRequest request, ILambdaContext context)
    {
        var command = request?.Command?.Trim().ToLowerInvariant() ?? string.Empty;
        var requestedBy = NormalizeCaller(request?.RequestedBy);
        if (!MaintenanceCommandPolicy.IsAllowed(command))
        {
            return new MaintenanceResponse(
                command,
                InvalidUsageExitCode,
                string.Empty,
                "Allowed commands: dbcheck, migrate, seed, import-foods, foodcheck.",
                null);
        }

        // CloudFormation resolves the secret into this variable at deploy time. The function shares the
        // API's private subnets and has no internet route, so it cannot call Secrets Manager itself: an
        // empty value is a deployment fault, and reading it as exit 3 keeps it out of the drift branch.
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringKey);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return new MaintenanceResponse(
                command,
                UnreachableExitCode,
                string.Empty,
                $"The {ConnectionStringKey} environment variable is empty, so no session was opened. " +
                "No schema was compared.",
                null);
        }

        // The CLI's session-lock-runner cannot wrap a Lambda invocation, so the function holds the
        // same deployment advisory lock itself for the whole command. Without it two overlapping
        // invocations could migrate the same database at once.
        NpgsqlConnection? deploymentLock;
        try
        {
            deploymentLock = await DeploymentLockAcquirer(connectionString).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new MaintenanceResponse(
                command,
                UnreachableExitCode,
                string.Empty,
                $"The database session needed for the deployment lock could not be opened ({exception.GetType().Name}). " +
                "No schema was compared.",
                null);
        }

        if (deploymentLock is null)
        {
            // Refused before the command ran, so the schema is unknown. Exit 4 keeps that distinct from
            // both a schema verdict (1) and a connectivity failure (3).
            return new MaintenanceResponse(
                command,
                RefusedExitCode,
                string.Empty,
                "Another database maintenance run holds the deployment advisory lock; nothing was executed and no schema was compared.",
                null);
        }

        // The CLI's session-lock-runner killed its child when the lock session vanished. A Lambda cannot
        // kill itself, so ownership is polled on the lock connection and the command is cancelled instead.
        using var cancellation = new CancellationTokenSource();
        var backendPid = deploymentLock.ProcessID;
        var monitor = MonitorLockOwnershipAsync(deploymentLock, backendPid, cancellation, context);
        try
        {
            context.Logger.LogInformation("Running maintenance command {Command}.", command);

            var startedAt = DateTimeOffset.UtcNow;
            using var output = new StringWriter();
            using var error = new StringWriter();
            var originalOut = Console.Out;
            var originalError = Console.Error;
            Console.SetOut(output);
            Console.SetError(error);
            int exitCode;
            try
            {
                exitCode = await DatabaseMaintenance
                    .RunAsync([command], allowInLambda: true, cancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The lock session disappeared mid-run: another run may now hold it, so this result is
                // rejected and reported as an operation failure, never as a schema verdict.
                exitCode = FailureExitCode;
                error.WriteLine(
                    "The deployment advisory lock session was lost while the command ran; the command was cancelled and its result is not accepted.");
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }

            // One Npgsql connection runs one command at a time, so the monitor must be off the lock
            // connection before the acceptance probe shares it. Otherwise the probe races the poll and a
            // run that still holds the lock can fail with an unexpected data-reader error.
            await StopMonitoringAsync(cancellation, monitor, context).ConfigureAwait(false);

            if (exitCode == 0 && !await DatabaseMaintenance
                    .HasSessionLockAsync(deploymentLock, backendPid, CancellationToken.None)
                    .ConfigureAwait(false))
            {
                // The same boundary the CLI applies: a result produced without proven lock ownership is
                // not accepted, even when the command itself reported success.
                exitCode = FailureExitCode;
                error.WriteLine(
                    "The deployment advisory lock session was lost before the result was accepted; the result is discarded.");
            }

            var auditError = await TryAuditAsync(
                    connectionString, command, requestedBy, context, startedAt, exitCode, output.ToString())
                .ConfigureAwait(false);
            context.Logger.LogInformation("Maintenance command {Command} exited {ExitCode}.", command, exitCode);

            return new MaintenanceResponse(command, exitCode, output.ToString(), error.ToString(), auditError);
        }
        finally
        {
            // Idempotent: the success path already stopped the monitor before its probe.
            await StopMonitoringAsync(cancellation, monitor, context).ConfigureAwait(false);

            // Release explicitly, then close: a session-level lock must not depend on how the
            // connection is recycled. Disposing the non-pooled connection is the backstop.
            try
            {
                await using var release = new NpgsqlCommand(
                    "SELECT pg_advisory_unlock(@lock_class, @lock_key)", deploymentLock);
                release.Parameters.AddWithValue("lock_class", DeploymentAdvisoryLock.ClassId);
                release.Parameters.AddWithValue("lock_key", DeploymentAdvisoryLock.KeyId);
                await release.ExecuteScalarAsync().ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                context.Logger.LogWarning(
                    "The deployment lock could not be released explicitly ({Type}); closing the session releases it.",
                    exception.GetType().Name);
            }

            await deploymentLock.DisposeAsync().ConfigureAwait(false);
        }
    }

    private const int InvalidUsageExitCode = 2;

    /// <summary>Refused before any comparison; the caller must not read it as drift.</summary>
    private const int RefusedExitCode = 4;

    /// <summary>
    ///     Takes <see cref="DeploymentAdvisoryLock" /> on its own connection and returns that connection, or
    ///     null when another run holds it. The caller keeps the connection open until the command finishes.
    /// </summary>
    private static async Task<NpgsqlConnection?> TryAcquireDeploymentLockAsync(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        DatabaseMaintenance.ApplyRootCertificateFallback(builder);
        // A pooled connection would be returned to the pool on Dispose and keep the session (and
        // therefore the session-level advisory lock) alive for the next invocation.
        builder.Pooling = false;
        var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(DeploymentLockAcquireTimeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                await using var command = new NpgsqlCommand(
                    "SELECT pg_try_advisory_lock(@lock_class, @lock_key)", connection);
                command.Parameters.AddWithValue("lock_class", DeploymentAdvisoryLock.ClassId);
                command.Parameters.AddWithValue("lock_key", DeploymentAdvisoryLock.KeyId);
                if (await command.ExecuteScalarAsync().ConfigureAwait(false) is true)
                    return connection;

                await Task.Delay(DeploymentLockPollMilliseconds).ConfigureAwait(false);
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await connection.DisposeAsync().ConfigureAwait(false);
        return null;
    }

    /// <summary>Records the run; an audit failure never changes the command's own outcome.</summary>
    private static async Task<string?> TryAuditAsync(
        string connectionString,
        string command,
        string requestedBy,
        ILambdaContext context,
        DateTimeOffset startedAt,
        int exitCode,
        string output)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            DatabaseMaintenance.ApplyRootCertificateFallback(builder);
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync().ConfigureAwait(false);
            await using var insert = new NpgsqlCommand(InsertAuditSql, connection);
            insert.Parameters.AddWithValue("run_id", Guid.NewGuid());
            insert.Parameters.AddWithValue("command", command);
            insert.Parameters.AddWithValue("requested_by", requestedBy);
            insert.Parameters.AddWithValue(
                "target_function_arn", (object?)context.InvokedFunctionArn ?? DBNull.Value);
            insert.Parameters.AddWithValue("started_at", startedAt);
            insert.Parameters.AddWithValue("exit_code", exitCode);
            insert.Parameters.AddWithValue("output", Truncate(output, MaxAuditedOutputLength));
            await insert.ExecuteNonQueryAsync().ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return exception.GetType().Name;
        }
    }

    /// <summary>
    ///     The caller description is a claim made by the invoker, so it is evidence only next to the
    ///     trusted target ARN. Control characters and runs of whitespace are removed and its length is
    ///     bounded, so an invocation cannot inject noise into the audit row.
    /// </summary>
    public static string NormalizeCaller(string? requestedBy)
    {
        if (string.IsNullOrWhiteSpace(requestedBy))
            return UnknownCaller;

        var builder = new StringBuilder(Math.Min(requestedBy.Length, MaxCallerLength));
        var previousWhitespace = false;
        foreach (var character in requestedBy)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && !previousWhitespace)
                    builder.Append(' ');
                previousWhitespace = true;
                continue;
            }

            previousWhitespace = false;
            if (builder.Length == MaxCallerLength)
                break;
            builder.Append(character);
        }

        var normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? UnknownCaller : normalized;
    }

    /// <summary>
    ///     Polls the lock session while the command runs and cancels it the moment ownership is gone,
    ///     preserving the session-lock-runner guarantee the Lambda replaced.
    /// </summary>
    private static async Task MonitorLockOwnershipAsync(
        NpgsqlConnection lockConnection,
        int backendPid,
        CancellationTokenSource cancellation,
        ILambdaContext context)
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                await Task.Delay(LockOwnershipPollMilliseconds, cancellation.Token).ConfigureAwait(false);
                if (!await DatabaseMaintenance
                        .HasSessionLockAsync(lockConnection, backendPid, cancellation.Token)
                        .ConfigureAwait(false))
                {
                    context.Logger.LogWarning(
                        "The deployment advisory lock could not be proven held; cancelling the maintenance command.");
                    cancellation.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The command completed (or was cancelled): nothing left to monitor.
        }
        catch (Exception exception)
        {
            context.Logger.LogWarning(
                "The lock-ownership monitor failed unexpectedly ({Type}); cancelling the maintenance command.",
                exception.GetType().Name);
            cancellation.Cancel();
        }
    }

    /// <summary>
    ///     Ends the lock monitor before its connection is used again. Cancelling is idempotent and a
    ///     finished task can be awaited twice, so both the success path and the finally can call this.
    /// </summary>
    private static async Task StopMonitoringAsync(
        CancellationTokenSource cancellation,
        Task monitor,
        ILambdaContext context)
    {
        cancellation.Cancel();
        try
        {
            await monitor.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected: the monitor observes the cancellation that ends the command.
        }
        catch (Exception exception)
        {
            context.Logger.LogWarning(
                "The lock-ownership monitor ended unexpectedly ({Type}).", exception.GetType().Name);
        }
    }

    private static string Truncate(string value, int maximumLength) =>
        value.Length <= maximumLength ? value : value[..maximumLength];
}
