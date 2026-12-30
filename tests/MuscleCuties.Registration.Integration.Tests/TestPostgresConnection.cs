using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>Refuses any connection string that is not a loopback disposable test database.</summary>
internal static class TestPostgresConnection
{
    public const string WriteVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";

    public static string Require(string databasePrefix, string variable = WriteVariable)
    {
        var connectionString = Environment.GetEnvironmentVariable(variable);
        Assert.False(string.IsNullOrWhiteSpace(connectionString),
            $"Set {variable} to a disposable local PostgreSQL test database.");
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        Assert.Equal("127.0.0.1", builder.Host);
        Assert.StartsWith(databasePrefix, builder.Database, StringComparison.Ordinal);
        return connectionString!;
    }
}
