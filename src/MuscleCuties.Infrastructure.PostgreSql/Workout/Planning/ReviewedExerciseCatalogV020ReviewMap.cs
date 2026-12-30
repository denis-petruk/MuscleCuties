using MuscleCuties.Infrastructure.PostgreSql.Models.Catalog;

namespace MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;

/// <summary>The reviewed mapping for one slot: the exercises a reviewer approved for it.</summary>
internal sealed record ReviewedExerciseSlotMapV020(
    IReadOnlyDictionary<string, IReadOnlySet<int>> AllowedIds,
    IReadOnlyDictionary<string, string> Conditions, IReadOnlySet<int> MatchedExerciseIds,
    IReadOnlyDictionary<int, string> ExerciseConditions);

/// <summary>The review map the importer and the planner both read, so an unreviewed slot is never prescribed.</summary>
internal static class ReviewedExerciseCatalogV020ReviewMap
{
    private const string ReviewResourceName =
        "MuscleCuties.Infrastructure.PostgreSql.Workout.Planning.ReviewData.ReviewedExerciseCatalogV020.json";

    private static readonly Lazy<IReadOnlyDictionary<int, string>> ShippedConditions = new(() =>
    {
        using var stream = typeof(ReviewedExerciseCatalogV020ReviewMap).Assembly.GetManifestResourceStream(ReviewResourceName);
        if (stream is null) return new Dictionary<int, string>();
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("exercises").EnumerateArray().ToDictionary(
            entry => entry.GetProperty("sourceExerciseId").GetInt32(),
            entry => entry.GetProperty("conditionsAndExclusions").GetString() ?? string.Empty);
    });

    private sealed record StoredCondition(int Id, int SourceId, string Conditions);

    /// <summary>The exercises whose stored review condition is no longer the reviewed one. Only these exercises wait for a
    /// new review; every plan that holds one goes on without it.</summary>
    internal static async Task<IReadOnlySet<int>> ChangedReviewsAsync(PostgresDbContext db, CancellationToken ct)
    {
        var stored = await db.Database.SqlQuery<StoredCondition>($"""
            SELECT id AS "Id", source_exercise_id AS "SourceId",
                review_evidence_v020->'exercise'->>'conditionsAndExclusions' AS "Conditions"
            FROM catalog.workout_exercise_definitions
            WHERE source_exercise_id IS NOT NULL AND
                review_evidence_v020->'exercise'->>'conditionsAndExclusions' IS NOT NULL
            """).ToListAsync(ct).ConfigureAwait(false);
        return stored.Where(row => IsChanged(row.SourceId, row.Conditions)).Select(row => row.Id).ToHashSet();
    }

    private static bool IsChanged(int sourceId, string? conditions) => conditions is not null &&
        ShippedConditions.Value.TryGetValue(sourceId, out var reviewed) && !string.Equals(reviewed, conditions, StringComparison.Ordinal);

    private static string? StoredConditions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("exercise", out var exercise) &&
                exercise.TryGetProperty("conditionsAndExclusions", out var text) ? text.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Maps the catalog slots onto the review map.</summary>
    public static ReviewedExerciseSlotMapV020 MapSlots(
        IReadOnlyList<WorkoutExerciseDefinition> definitions, bool readyPreview = false)
    {
        using var stream = typeof(ReviewedExerciseCatalogV020ReviewMap).Assembly
            .GetManifestResourceStream(ReviewResourceName);
        if (stream is null)
            return Empty();

        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (root.GetProperty("policyVersion").GetString() != StrengthPlanPreviewRule.Version ||
            root.GetProperty("templateVersion").GetString() != StrengthTemplateCatalog.Version)
            return Empty();

        var bySeedCode = definitions.ToDictionary(row => row.SeedCode, StringComparer.Ordinal);
        var databaseIdBySourceId = new Dictionary<int, int>();
        var exerciseConditions = new Dictionary<int, string>();
        foreach (var entry in root.GetProperty("exercises").EnumerateArray())
        {
            var seedCode = entry.GetProperty("seedCode").GetString()!;
            if (!bySeedCode.TryGetValue(seedCode, out var row) ||
                row.Name != entry.GetProperty("expectedName").GetString() ||
                row.Pattern.ToString() != entry.GetProperty("expectedPattern").GetString() ||
                (int)row.Required != entry.GetProperty("expectedRequiredEquipment").GetInt32() ||
                row.SetupSeconds != entry.GetProperty("expectedSetupSeconds").GetInt32() ||
                row.SecondsPerRep != entry.GetProperty("expectedSecondsPerRep").GetInt32() ||
                (int)row.Contraindications != entry.GetProperty("expectedContraindications").GetInt32())
                continue;
            var sourceId = entry.GetProperty("sourceExerciseId").GetInt32();
            databaseIdBySourceId[sourceId] = row.Id;
            // An identity match is not proof of a completed import. Attribute conditions only
            // to the reviewed source id/version, never to a coincidentally similar catalog row.
            if (row.SourceExerciseId == sourceId &&
                row.TrainingCatalogVersionV020 == root.GetProperty("catalogSnapshot").GetString() &&
                entry.GetProperty("conditionsAndExclusions").GetString() is { Length: > 0 } reviewed &&
                !IsChanged(sourceId, StoredConditions(row.ReviewEvidenceV020Json)))
                exerciseConditions.Add(row.Id, reviewed);

        }

        var allowed = new Dictionary<string, IReadOnlySet<int>>(StringComparer.Ordinal);
        var conditions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var slot in root.GetProperty("templateSlots").EnumerateArray())
        {
            var fullId = slot.GetProperty("templateIdAndVersion").GetString() ?? string.Empty;
            var parts = fullId.Split(" / ", StringSplitOptions.None);
            if (parts.Length != 2 || parts[1] != StrengthTemplateCatalog.Version)
                continue;
            var slotId = slot.GetProperty("movementSlot").GetString() ?? string.Empty;
            var template = StrengthTemplateCatalog.Templates.FirstOrDefault(item =>
                item.TemplateId == parts[0]);
            var templateSlot = template?.Slots.FirstOrDefault(item => item.SlotId == slotId);
            if (templateSlot is null ||
                slot.GetProperty("requiredOrOptional").GetString() !=
                (templateSlot.IsRequired ? "Required" : "Optional") ||
                slot.GetProperty("roleByStyle").GetString() !=
                $"General={templateSlot.GeneralRole}; High volume={templateSlot.HighVolumeRole}; High intensity={(templateSlot.IsHeavyMainInHighIntensity ? "Heavy main" : templateSlot.HighIntensityRole.ToString())}")
                continue;

            var candidateSourceIds = slot.GetProperty("candidateSourceExerciseIds").EnumerateArray()
                .Select(value => value.GetInt32()).ToArray();
            if (!readyPreview && candidateSourceIds.Any(id => !databaseIdBySourceId.ContainsKey(id)))
                continue;
            var slotIds = candidateSourceIds.Where(databaseIdBySourceId.ContainsKey).Select(id => databaseIdBySourceId[id])
                .Where(id => !readyPreview || exerciseConditions.ContainsKey(id)).ToHashSet();
            if (readyPreview && slotIds.Count == 0) continue;
            var key = $"{parts[0]}|{slotId}";
            allowed[key] = slotIds;
            conditions[key] = slot.GetProperty("selectionConstraints").GetString() ?? string.Empty;
        }

        return new ReviewedExerciseSlotMapV020(allowed, conditions, databaseIdBySourceId.Values.ToHashSet(), exerciseConditions);
    }

    /// <summary>An empty map for a catalog with no slots.</summary>
    private static ReviewedExerciseSlotMapV020 Empty() => new(
        new Dictionary<string, IReadOnlySet<int>>(),
        new Dictionary<string, string>(), new HashSet<int>(), new Dictionary<int, string>());
}
