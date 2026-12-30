using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

/// <summary>
/// Test-only programming evidence for the rolling plan classes. The stock seed ships no reviewed
/// template floors, so without rows the rolling plan cannot become Ready. Each class receives fictional
/// reviewed floors for the full-body split only, removed after the class. The floors follow the product
/// minimum from <see cref="TemplateVolumeFloorRule.ForAvailableSlots"/>: one working set per required
/// slot, none for optional slots, and the required-slot count as the set and exercise minimum.
/// The premise of these classes is that the home setup has one legal pull and bodyweight has none, so
/// a reviewed full-body week needs that pull. Upper/lower halves stay unreviewed: a reviewed lower half
/// has no pull slot and would turn the bodyweight cases into a different test.
/// </summary>
public sealed class ReviewedFullBodyFloorFixture : IAsyncLifetime
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const int RequiredSlotMinimumSets = 1;
    private const int OptionalSlotMinimumSets = 0;
    private readonly string _marker = "test-fixture-" + Guid.NewGuid().ToString("N");
    private string? _connection;

    private static IReadOnlyList<StrengthTemplateDefinition> ReviewedTemplates { get; } = StrengthTemplateCatalog
        .Templates.Where(template => template.Split == StrengthTemplateSplit.FullBody).ToArray();

    public async Task InitializeAsync()
    {
        _connection = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(_connection)) return;
        await using var db = Create(_connection);
        // Rows left by an interrupted run never reached DisposeAsync. This fixture is their only writer (marker prefix
        // test-fixture-), so they are removed first; any other floor row still refuses the run below.
        await db.Database.ExecuteSqlRawAsync("DELETE FROM catalog.workout_template_volume_floors WHERE reviewer LIKE 'test-fixture-%'");
        // A database that already holds floors would decide feasibility instead of this fixture.
        Assert.Equal(0, await CountAsync(db));
        foreach (var template in ReviewedTemplates)
        {
            var floors = template.Slots.ToDictionary(slot => slot.SlotId,
                slot => slot.IsRequired ? RequiredSlotMinimumSets : OptionalSlotMinimumSets);
            var required = template.Slots.Count(slot => slot.IsRequired);
            var slots = JsonSerializer.Serialize(floors);
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO catalog.workout_template_volume_floors(template_id,template_version,minimum_working_sets,
                    minimum_exercises,slot_floors,reviewer,evidence_reference,evidence_sha256,reviewed_on)
                VALUES ({template.TemplateId},{template.Version},{required},{required},{slots}::jsonb,{_marker},
                    'fictional rolling plan fixture (full-body required slots)',{digest},{new DateOnly(2026, 6, 1)})
                """);
        }
        Assert.Equal(ReviewedTemplates.Count, await CountAsync(db));
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connection)) return;
        await using var db = Create(_connection);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM catalog.workout_template_volume_floors WHERE reviewer={_marker}");
    }

    private static PostgresDbContext Create(string connection) =>
        new(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

    private static Task<int> CountAsync(PostgresDbContext db) => db.Database
        .SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM catalog.workout_template_volume_floors")
        .SingleAsync();
}
