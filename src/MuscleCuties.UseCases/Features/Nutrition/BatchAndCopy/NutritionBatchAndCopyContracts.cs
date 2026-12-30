using System.Text.Json.Serialization;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;

namespace MuscleCuties.UseCases.Features.Nutrition.BatchAndCopy;

/// <summary>One entry of a batch save. The optional catalog seed code is omitted from the JSON when absent, so a batch
/// without it hashes exactly as before.</summary>
public sealed record BatchNutritionDiaryEntryInput(
    string? Identity,
    MealType MealType,
    string Name,
    decimal ServingSize,
    string ServingUnit,
    decimal ServingsCount,
    decimal Calories,
    decimal Protein,
    decimal Carbs,
    decimal Fat,
    DateTime LoggedAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CatalogFoodSeedCode = null);

/// <summary>Several entries saved in one call, idempotent on their key.</summary>
public sealed record BatchSaveNutritionDiaryRequest(
    string IdempotencyKey,
    DateOnly Date,
    IReadOnlyList<string> DeleteIdentities,
    IReadOnlyList<BatchNutritionDiaryEntryInput> UpsertEntries);

/// <summary>What the batch wrote, so the client can show the day at once.</summary>
public sealed record BatchSaveNutritionDiaryResponse(
    Guid LogId,
    DateOnly Date,
    IReadOnlyList<string> SavedIdentities,
    int DeletedCount,
    bool Replayed);

/// <summary>A copy of one day onto another.</summary>
public sealed record CopyNutritionDiaryRequest(
    string IdempotencyKey,
    DateOnly SourceDate,
    DateOnly TargetDate,
    MealType? MealType = null);

/// <summary>What the copy wrote, with the new day's totals.</summary>
public sealed record CopyNutritionDiaryResponse(
    Guid TargetLogId,
    DateOnly TargetDate,
    int CopiedCount,
    IReadOnlyList<string> CopiedIdentities,
    bool Replayed);

/// <summary>The persistence batch saves and copies need.</summary>
public interface INutritionBatchAndCopyStore
{
    Task<BatchSaveNutritionDiaryResponse> BatchSaveAsync(
        Guid userId,
        BatchSaveNutritionDiaryRequest request,
        CancellationToken cancellationToken);

    Task<CopyNutritionDiaryResponse> CopyAsync(
        Guid userId,
        CopyNutritionDiaryRequest request,
        CancellationToken cancellationToken);
}
