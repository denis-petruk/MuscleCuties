using Microsoft.EntityFrameworkCore;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Npgsql;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

// Responses carry the planner definition id in ExerciseId and the catalog id in PublicExerciseId. Pictures use the latter.
public sealed class ExerciseIdentityOutputIntegrationTests
{
    [PostgresFact]
    public async Task Exclusion_options_carry_the_public_id_of_their_definition_and_never_a_neighbours()
    {
        var connection = PostgresTestEnvironment.RequireConnection("MC_REGISTRATION_WRITE_TEST_POSTGRES");
        Assert.StartsWith("mc_test_", new NpgsqlConnectionStringBuilder(connection).Database, StringComparison.Ordinal);
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

        var options = await new PostgresReviewedExerciseExclusionCatalogV020Store(db).LoadAsync();

        var pushUp = Assert.Single(options, option => option.Name == "Push-Up");
        Assert.Equal(42, pushUp.PublicExerciseId);
        var overhead = Assert.Single(options, option => option.Name == "Overhead Cable Extension");
        Assert.Equal(48, overhead.PublicExerciseId);
        Assert.NotEqual(pushUp.ExerciseId, pushUp.PublicExerciseId);
    }

    [PostgresFact]
    public async Task Every_linked_exclusion_option_names_the_same_exercise_as_its_public_id()
    {
        var connection = PostgresTestEnvironment.RequireConnection("MC_REGISTRATION_WRITE_TEST_POSTGRES");
        await using var db = new PostgresDbContext(new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options);

        var options = await new PostgresReviewedExerciseExclusionCatalogV020Store(db).LoadAsync();
        var publicNames = await db.Exercises.AsNoTracking().ToDictionaryAsync(row => row.Id, row => row.Name);

        Assert.NotEmpty(options.Where(option => option.PublicExerciseId is not null));
        Assert.All(options.Where(option => option.PublicExerciseId is { } id),
            option => Assert.True(ExerciseIdentityMap.SameName(option.Name, publicNames[option.PublicExerciseId!.Value]),
                $"Definition {option.ExerciseId} '{option.Name}' is linked to public {option.PublicExerciseId} '{publicNames[option.PublicExerciseId!.Value]}'."));
    }
}
