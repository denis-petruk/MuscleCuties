using Amazon.Lambda.Core;
using MuscleCuties.DbMaintenance.Lambda;
using Npgsql;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>
///     The handler reads and writes the process-wide connection-string variable, so this class must not run in
///     parallel with the CLI exit-code tests that set the same variable.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MaintenanceEnvironmentCollection
{
    public const string Name = "maintenance environment";
}

/// <summary>
///     The deployment advisory lock and an absent connection string are the two things that can make a
///     maintenance invocation refuse before it compares anything. Each needs its own exit code: 1 means a
///     schema verdict or a failed command to the release workflow, so reading either refusal as 1 would turn
///     it into drift advice. The handler's lock acquisition is a seam so the lock path is testable without
///     PostgreSQL.
/// </summary>
[Collection(MaintenanceEnvironmentCollection.Name)]
public sealed class MaintenanceLockContentionTests
{
    private const int BusyLockExitCode = 4;

    /// <summary>A held lock must return the busy code, and it must not be 1 (drift) or 3 (connectivity).</summary>
    [Fact]
    public async Task A_held_deployment_lock_is_refused_with_the_busy_exit_code()
    {
        var previous = Environment.GetEnvironmentVariable("ConnectionStrings__PostgreSql");
        Environment.SetEnvironmentVariable(
            "ConnectionStrings__PostgreSql",
            "Host=127.0.0.1;Database=unused;Username=unused;Password=unused");
        try
        {
            var function = new Function
            {
                DeploymentLockAcquirer = _ => Task.FromResult<NpgsqlConnection?>(null)
            };

            var response = await function.FunctionHandler(
                new MaintenanceRequest("dbcheck"),
                new StubLambdaContext());

            Assert.Equal(BusyLockExitCode, response.ExitCode);
            Assert.NotEqual(1, response.ExitCode);
            Assert.NotEqual(3, response.ExitCode);
            Assert.Equal("dbcheck", response.Command);
            Assert.Contains("deployment advisory lock", response.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Null(response.AuditError);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__PostgreSql", previous);
        }
    }

    /// <summary>
    ///     No connection string means no session was opened, so it must be exit 3 (connectivity) and never 1:
    ///     the template always resolves the value, so an empty one is a deployment fault, not schema drift.
    /// </summary>
    [Fact]
    public async Task An_absent_connection_string_is_unreachable_not_drift()
    {
        var previous = Environment.GetEnvironmentVariable("ConnectionStrings__PostgreSql");
        Environment.SetEnvironmentVariable("ConnectionStrings__PostgreSql", null);
        try
        {
            var response = await new Function().FunctionHandler(
                new MaintenanceRequest("dbcheck"),
                new StubLambdaContext());

            Assert.Equal(3, response.ExitCode);
            Assert.Contains("ConnectionStrings__PostgreSql", response.Error);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ConnectionStrings__PostgreSql", previous);
        }
    }

    private sealed class StubLambdaContext : ILambdaContext
    {
        public string AwsRequestId => "test-request";
        public IClientContext ClientContext => null!;
        public string FunctionName => "musclecuties-db-maintenance";
        public string FunctionVersion => "$LATEST";
        public ICognitoIdentity Identity => null!;
        public string InvokedFunctionArn =>
            "arn:aws:lambda:us-east-2:000000000000:function:musclecuties-db-maintenance";
        public ILambdaLogger Logger { get; } = new NullLambdaLogger();
        public string LogGroupName => "/aws/lambda/musclecuties-db-maintenance";
        public string LogStreamName => "test";
        public int MemoryLimitInMB => 1024;
        public TimeSpan RemainingTime => TimeSpan.FromMinutes(1);
        public string XRayTraceId => null!;
        public string TenantId => null!;

        private sealed class NullLambdaLogger : ILambdaLogger
        {
            public void Log(string message)
            {
            }

            public void LogLine(string message)
            {
            }
        }
    }
}
