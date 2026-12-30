using System.Runtime.CompilerServices;
using System.Text.Json;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Workout;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class WorkoutMuscleLabelTests
{
    [Fact]
    public void Every_muscle_group_has_english_and_russian_names_in_the_localization_sources()
    {
        var english = ReadSource("../../src/MuscleCuties.UI/Services/Localization/UiTextCatalog.WorkoutGeneration.cs");
        var russian = ReadSource("../../src/MuscleCuties.UI/Services/Localization/RussianUiText.WorkoutGeneration.cs");

        foreach (var muscle in Enum.GetNames<MuscleGroup>())
        {
            var key = $"Workout_Inspection_Muscle_{muscle}";
            Assert.Contains($"\"{key}\"", english);
            Assert.Contains($"\"{key}\"", russian);
        }
    }

    [Fact]
    public void Muscle_labels_resolve_through_the_muscle_key_and_never_return_the_raw_enum_name()
    {
        foreach (var muscle in Enum.GetNames<MuscleGroup>())
        {
            var label = RollingWorkoutInspection.InspectionLabel("Muscle", muscle);
            Assert.Equal(UiTextCatalog.Get($"Workout_Inspection_Muscle_{muscle}"), label);
        }
    }

    [Fact]
    public void Every_planning_muscle_name_has_english_and_russian_labels()
    {
        var english = ReadSource("../../src/MuscleCuties.UI/Services/Localization/UiTextCatalog.WorkoutGeneration.cs");
        var russian = ReadSource("../../src/MuscleCuties.UI/Services/Localization/RussianUiText.WorkoutGeneration.cs");
        foreach (var name in PlanningRows("WorkoutMuscleGroup").Select(row => row.GetProperty("name").GetString()!))
        {
            var key = $"Workout_Inspection_Muscle_{name}";
            Assert.Contains($"\"{key}\"", english);
            Assert.Contains($"\"{key}\"", russian);
        }
    }

    [Fact]
    public void All_67_reviewed_exercises_resolve_every_muscle_and_equipment_name_to_a_label()
    {
        var english = ReadSource("../../src/MuscleCuties.UI/Services/Localization/UiTextCatalog.WorkoutGeneration.cs");
        var russian = ReadSource("../../src/MuscleCuties.UI/Services/Localization/RussianUiText.WorkoutGeneration.cs");
        var groups = PlanningRows("WorkoutMuscleGroup").ToDictionary(row => row.GetProperty("sourceId").GetInt32(),
            row => row.GetProperty("name").GetString()!);
        var contributions = PlanningRows("ExerciseMuscleContribution")
            .ToLookup(row => row.GetProperty("exerciseId").GetInt32(),
                row => groups[row.GetProperty("muscleGroupId").GetInt32()]);
        var catalog = PlanningRows("Exercise");
        var reviewed = ReviewedExercises();
        Assert.Equal(67, reviewed.Length);

        void AssertLabeled(string kind, string name)
        {
            var key = $"Workout_Inspection_{kind}_{name}";
            Assert.Contains($"\"{key}\"", english);
            Assert.Contains($"\"{key}\"", russian);
        }

        foreach (var exercise in reviewed)
        {
            var sourceId = exercise.GetProperty("sourceExerciseId").GetInt32();
            var row = catalog.Single(item => item.TryGetProperty("planningDefinitionSourceId", out var id) &&
                id.ValueKind == JsonValueKind.Number && id.GetInt32() == sourceId);
            var muscles = new List<string> { ((MuscleGroup)row.GetProperty("primaryMuscle").GetInt32()).ToString() };
            muscles.AddRange(row.GetProperty("secondaryMuscles").GetString()!
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            muscles.AddRange(contributions[sourceId]);
            foreach (var muscle in muscles.Distinct())
                AssertLabeled("Muscle", muscle);

            var equipment = exercise.GetProperty("expectedRequiredEquipment").GetInt32();
            foreach (var flag in Enum.GetValues<EquipmentSet>())
                if (flag != EquipmentSet.None && ((int)flag & equipment) == (int)flag)
                    AssertLabeled("Kit", flag.ToString());
        }
    }

    private static JsonElement[] PlanningRows(string entityType)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(RepoFile(
            "src/MuscleCuties.Infrastructure.PostgreSql/Persistence/Seed/CanonicalCatalogManifest.json")));
        var rows = document.RootElement.GetProperty("entityTypes").EnumerateArray()
            .First(entity => entity.GetProperty("entityType").GetString() == entityType)
            .GetProperty("rows").EnumerateArray().Select(row => row.Clone()).ToArray();
        return rows;
    }

    private static JsonElement[] ReviewedExercises()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(RepoFile(
            "src/MuscleCuties.Infrastructure.PostgreSql/Workout/Planning/ReviewData/ReviewedExerciseCatalogV020.json")));
        return document.RootElement.GetProperty("exercises").EnumerateArray().Select(row => row.Clone()).ToArray();
    }

    private static string RepoFile(string relativePath, [CallerFilePath] string callerPath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(callerPath)!, "../..", relativePath));

    private static string ReadSource(string relativePath, [CallerFilePath] string callerPath = "")
    {
        var directory = Path.GetDirectoryName(callerPath)!;
        return File.ReadAllText(Path.GetFullPath(Path.Combine(directory, relativePath)));
    }
}
