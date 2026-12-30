using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Account.Registration;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.UseCases.Features.Account.Authentication;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// The documented operator path: numbered migrations, then <c>services/postgresql/roles-and-grants.sql</c>, then a
/// login that holds only the runtime group. That login must serve an authenticated request (session check, refresh,
/// revoke), its planning state and its own account purge, while auth-only tables and catalog writes stay refused.
/// The cluster superuser only creates the database, the login and the synthetic account.
/// </summary>
public sealed class RuntimeLoginGrantsTests : IAsyncLifetime
{
    private const string Database = "mc_test_f024_runtime_grants";
    private const string Runtime = "mc_test_f024_runtime";
    private const string AppGroup = "musclecuties_app";
    private const string SigningKey = "runtime-grants-test-signing-key-0123456789abcdef";

    private static readonly string[] TenantTables =
    [
        "workout_account_planning_states", "workout_plan_proposals_v02", "workout_plan_revisions_v02",
        "workout_completion_day_credits", "nutrition_diary_event_cursors", "nutrition_diary_command_events",
        "photo_upload_intents", "photo_object_cleanups"
    ];

    private readonly string secret = Guid.NewGuid().ToString("N");
    private string admin = "";

    public async Task InitializeAsync()
    {
        if (!PostgresTestEnvironment.IsConfigured) return;
        var builder = new NpgsqlConnectionStringBuilder(
            PostgresTestEnvironment.RequireConnection(DisposableDatabaseFixture.EnvironmentVariable))
        { Database = "postgres", Pooling = false };
        Assert.Equal("127.0.0.1", builder.Host);
        admin = builder.ConnectionString;
        Assert.True(await Scalar<bool>(admin, "SELECT rolsuper FROM pg_roles WHERE rolname = current_user"));
        await Execute(admin, $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)");
        await Execute(admin, $"CREATE DATABASE {Database} TEMPLATE template0 ENCODING 'UTF8'");

        await using (var context = Context(Admin))
            await PostgresSchemaMigrations.ApplyMigrationsAsync(context);
        Assert.Equal(PostgresSchemaMigrations.Scripts[^1].Version, await Scalar<int>(Admin, "SELECT max(version) FROM ops.schema_migrations"));
        await Execute(Admin, await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "services", "postgresql",
            "roles-and-grants.sql")));

        await Execute(admin, $"""
            DO $$ BEGIN
                IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{Runtime}') THEN
                    CREATE ROLE {Runtime} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION;
                END IF;
            END $$;
            ALTER ROLE {Runtime} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION
                PASSWORD '{secret}';
            GRANT {AppGroup} TO {Runtime};
            """);
    }

    /// <summary>Drops the login and its membership so no other suite sees an extra runtime member.</summary>
    public async Task DisposeAsync()
    {
        if (admin.Length == 0) return;
        NpgsqlConnection.ClearAllPools();
        await Execute(admin, $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)");
        await Execute(admin, $"DROP ROLE IF EXISTS {Runtime}");
    }

    private string Admin => new NpgsqlConnectionStringBuilder(admin) { Database = Database }.ConnectionString;

    private string RuntimeConnection => new NpgsqlConnectionStringBuilder(Admin)
    {
        Username = Runtime,
        Password = secret,
        Options = $"-c role={AppGroup}",
        Pooling = false
    }.ConnectionString;

    [PostgresFact]
    public async Task RuntimeGroupServesAnAuthenticatedSessionPlanningStateAndOwnPurge()
    {
        Assert.Equal($"{AppGroup}|{Runtime}|false|false", await Scalar<string>(RuntimeConnection, """
            SELECT concat_ws('|', current_user, session_user, rolsuper::text, rolbypassrls::text)
            FROM pg_roles WHERE rolname = session_user
            """));

        var owner = Guid.NewGuid();
        var family = Guid.NewGuid();
        var refreshToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await ProvisionAccount(owner, family, refreshToken);

        await using (var db = Context(RuntimeConnection))
        {
            var auth = Authentication(db);
            Assert.False(await auth.IsAccessTokenRevokedAsync("f024-access-1", family.ToString(), default));

            var refreshed = await auth.RefreshAsync(new RefreshSessionRequest(refreshToken), default);
            Assert.Equal(SessionOperationStatus.Succeeded, refreshed.Status);
            Assert.NotNull(refreshed.Tokens);

            Assert.True(await auth.RevokeAsync(new RevokeSessionRequest(owner, refreshed.Tokens.RefreshToken,
                "f024-access-2", DateTimeOffset.UtcNow.AddMinutes(10)), default));
            Assert.True(await auth.IsAccessTokenRevokedAsync("f024-access-2", family.ToString(), default));
        }

        await using (var db = Context(RuntimeConnection))
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await PostgresTenantContext.SetForCurrentTransactionAsync(db, owner);
            db.WorkoutAccountPlanningStates.Add(new WorkoutAccountPlanningStateRecord
            {
                Id = Guid.NewGuid(),
                UserId = owner,
                TimeZoneId = "Europe/Paris"
            });
            await db.SaveChangesAsync();
            Assert.Equal(1, await db.WorkoutAccountPlanningStates.Where(row => row.UserId == owner)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.PromotionPending, true)));
            Assert.True(await db.WorkoutAccountPlanningStates.AsNoTracking()
                .Where(row => row.UserId == owner).Select(row => row.PromotionPending).SingleAsync());
            await transaction.CommitAsync();
        }

        await using (var db = Context(RuntimeConnection))
            Assert.Equal(0, await db.WorkoutAccountPlanningStates.AsNoTracking().CountAsync());
        Assert.Equal(1L, await Scalar<long>(Admin, $"SELECT count(*) FROM app.workout_account_planning_states WHERE user_id = '{owner}'"));

        await using (var db = Context(RuntimeConnection))
        {
            var purge = await new PostgresAccountPurgeStore(db, TimeProvider.System).PurgeAccountDataAsync(owner);
            Assert.True(purge.Succeeded);
        }
        Assert.Equal(0L, await Scalar<long>(Admin, $"""
            SELECT (SELECT count(*) FROM app.users WHERE id = '{owner}')
                 + (SELECT count(*) FROM app.refresh_sessions WHERE user_id = '{owner}')
                 + (SELECT count(*) FROM app.revoked_access_tokens WHERE user_id = '{owner}')
                 + (SELECT count(*) FROM app.workout_account_planning_states WHERE user_id = '{owner}')
            """));
    }

    [PostgresFact]
    public async Task RuntimeGroupStaysRefusedOutsideItsNeedsAndTenantTablesKeepForcedRowSecurity()
    {
        await Refused(RuntimeConnection, "SELECT count(*) FROM app.email_challenges");
        await Refused(RuntimeConnection, "UPDATE catalog.exercises SET name = name");
        await Refused(RuntimeConnection, "UPDATE app.revoked_access_tokens SET revoked_at_utc = revoked_at_utc");
        await Refused(RuntimeConnection, "UPDATE app.workout_plan_revisions_v02 SET user_id = user_id");

        var tables = string.Join(", ", TenantTables.Select(t => $"'{t}'"));
        Assert.Equal(TenantTables.Length, await Scalar<long>(Admin, $"""
            SELECT count(*) FROM pg_class
            WHERE relnamespace = 'app'::regnamespace AND relname IN ({tables})
              AND relrowsecurity AND relforcerowsecurity
            """));
        Assert.Equal(0L, await Scalar<long>(Admin, """
            SELECT count(*) FROM pg_class c, aclexplode(c.relacl) a
            WHERE c.relnamespace IN ('app'::regnamespace, 'ops'::regnamespace)
              AND (a.grantee = 0 OR (a.grantee = 'musclecuties_app'::regrole AND a.is_grantable))
            """));
        Assert.Equal(0L, await Scalar<long>(Admin, """
            SELECT count(*) FROM pg_class
            WHERE relnamespace IN ('app'::regnamespace, 'ops'::regnamespace) AND relkind = 'r'
              AND relrowsecurity AND NOT relforcerowsecurity
            """));
    }

    private async Task ProvisionAccount(Guid owner, Guid family, string refreshToken)
    {
        await using var db = Context(Admin);
        var now = DateTime.UtcNow;
        db.Users.Add(new UserRecord
        {
            Id = owner,
            Email = $"f024-{owner:N}@example.invalid",
            CredentialType = "Password",
            PasswordHash = "synthetic-hash",
            CreatedAt = now,
            UpdatedAt = now
        });
        db.RefreshSessions.Add(new RefreshSessionRecord
        {
            Id = Guid.NewGuid(),
            UserId = owner,
            FamilyId = family,
            TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken))).ToLowerInvariant(),
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddDays(1)
        });
        await db.SaveChangesAsync();
    }

    private static PostgresAccountAuthenticationUseCase Authentication(PostgresDbContext db) =>
        new(db, new Pbkdf2RegistrationPasswordHasher(), TimeProvider.System, SigningKey,
            "https://f024.example.invalid", "f024-audience", "f024.apple.audience", new NoAppleKeys());

    private sealed class NoAppleKeys : IApplePublicKeySource
    {
        public Task<string?> FindPublicKeyPemAsync(string keyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }

    private static PostgresDbContext Context(string connectionString) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);

    private static async Task Refused(string connectionString, string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => Execute(connectionString, sql));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T> Scalar<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "global.json")))
                return directory.FullName;
        throw new InvalidOperationException("Repository root (global.json) not found.");
    }
}
