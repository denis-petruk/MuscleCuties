using Microsoft.EntityFrameworkCore;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

[Collection(DisposableDatabaseCollection.Name)]
public sealed class PasswordLoginLimiterPostgresTests(DisposableDatabaseFixture fixture)
{
    private static readonly byte[] SigningKey = new byte[32];

    [PostgresFact]
    public async Task DistinctAccountAndSourceWindowsRemainIndependent()
    {
        var connection = await fixture.CreateCopyAsync("password_windows");
        try
        {
            await using var db = CreateDb(connection);
            var time = new TestClock();
            var limiter = new PostgresPasswordLoginLimiter(db, time, SigningKey);
            for (var i = 0; i < 8; i++)
                Assert.True(await limiter.ReserveAsync("account@example.invalid", $"192.0.2.{i + 1}", default));
            Assert.False(await limiter.ReserveAsync("account@example.invalid", "192.0.2.20", default));

            for (var i = 0; i < 20; i++)
                Assert.True(await limiter.ReserveAsync($"other{i}@example.invalid", "198.51.100.1", default));
            Assert.False(await limiter.ReserveAsync("new@example.invalid", "198.51.100.1", default));

            time.Advance(TimeSpan.FromMinutes(5));
            Assert.True(await limiter.ReserveAsync("new@example.invalid", "198.51.100.1", default));
            Assert.False(await limiter.ReserveAsync("account@example.invalid", "192.0.2.20", default));
            time.Advance(TimeSpan.FromMinutes(10));
            Assert.True(await limiter.ReserveAsync("account@example.invalid", "192.0.2.20", default));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task ConcurrentReservationsCannotExceedAccountBudget()
    {
        var connection = await fixture.CreateCopyAsync("password_concurrency");
        try
        {
            var time = new TestClock();
            var results = await Task.WhenAll(Enumerable.Range(1, 12).Select(async i =>
            {
                await using var db = CreateDb(connection);
                return await new PostgresPasswordLoginLimiter(db, time, SigningKey)
                    .ReserveAsync("concurrent@example.invalid", $"192.0.2.{i}", default);
            }));
            Assert.Equal(8, results.Count(allowed => allowed));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task ClearAccountResetsAllAliasesButNeverSourceBudget()
    {
        var connection = await fixture.CreateCopyAsync("password_clear");
        try
        {
            var time = new TestClock();
            await using var db = CreateDb(connection);
            var user = new MuscleCuties.Infrastructure.PostgreSql.Models.App.UserRecord
            {
                Id = Guid.CreateVersion7(),
                Email = "member@example.invalid",
                Username = "member_alias",
                CredentialType = "Password",
                PasswordHash = "synthetic-only",
                CreatedAt = time.GetUtcNow().UtcDateTime,
                UpdatedAt = time.GetUtcNow().UtcDateTime
            };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            var limiter = new PostgresPasswordLoginLimiter(db, time, SigningKey);
            for (var i = 0; i < 8; i++)
            {
                Assert.True(await limiter.ReserveAsync(user.Email, "192.0.2.1", default));
                Assert.True(await limiter.ReserveAsync(user.Username!, "192.0.2.1", default));
                Assert.True(await limiter.ReserveCanonicalAccountAsync(user.Id, default));
            }
            Assert.False(await limiter.ReserveCanonicalAccountAsync(user.Id, default));
            for (var i = 0; i < 4; i++)
                Assert.True(await limiter.ReserveAsync($"other{i}@example.invalid", "192.0.2.1", default));
            Assert.False(await limiter.ReserveAsync("unrelated@example.invalid", "192.0.2.1", default));

            await limiter.ClearAccountAfterSuccessAsync(user, user.Username!, default);
            Assert.True(await limiter.ReserveAsync(user.Email, "192.0.2.2", default));
            Assert.True(await limiter.ReserveAsync(user.Username!, "192.0.2.2", default));
            Assert.True(await limiter.ReserveCanonicalAccountAsync(user.Id, default));
            Assert.False(await limiter.ReserveAsync("unrelated@example.invalid", "192.0.2.1", default));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    private static PostgresDbContext CreateDb(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan amount) => now += amount;
    }
}
