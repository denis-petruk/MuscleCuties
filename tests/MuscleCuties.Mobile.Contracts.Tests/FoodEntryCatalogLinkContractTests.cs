using System.Text.Json;
using MuscleCuties.UseCases.Features.Nutrition.BatchAndCopy;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;
using Xunit;
using DiaryMealType = MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts.MealType;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>
/// The catalog link is an optional, additive field. A body without it has the bytes an older app sent, and a body
/// from an older server reads as no link. Both directions are pinned here.
/// </summary>
public sealed class FoodEntryCatalogLinkContractTests
{
    private const string SeedCode = "urn:musclecuties:seed:v1:13beb208-be92-4686-9ace-babebc89f014";
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    [Fact]
    public void An_older_save_body_reads_with_no_link_and_is_written_without_the_key()
    {
        const string olderBody = """
            {"identity":null,"date":"2026-12-22","mealType":0,"name":"Carrot, raw","servingSize":100,"servingUnit":"g",
             "servingsCount":1,"calories":41,"protein":1,"carbs":10,"fat":0,"loggedAtUtc":"2026-12-22T12:00:00Z",
             "isDeleted":false,"requireExisting":true}
            """;

        var read = JsonSerializer.Deserialize<SaveNutritionDiaryEntry>(olderBody, Wire)!;

        Assert.Null(read.CatalogFoodSeedCode);
        Assert.DoesNotContain("catalogFoodSeedCode", JsonSerializer.Serialize(read, Wire), StringComparison.Ordinal);
    }

    [Fact]
    public void A_linked_save_body_carries_the_code_and_reads_back_unchanged()
    {
        var entry = new SaveNutritionDiaryEntry(null, new DateOnly(2026, 12, 22), DiaryMealType.Lunch, "Carrot, raw",
            100, "g", 1, 41, 1, 10, 0, new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc), CatalogFoodSeedCode: SeedCode);

        var json = JsonSerializer.Serialize(entry, Wire);

        Assert.Contains("\"catalogFoodSeedCode\":\"" + SeedCode + "\"", json, StringComparison.Ordinal);
        Assert.Equal(SeedCode, JsonSerializer.Deserialize<SaveNutritionDiaryEntry>(json, Wire)!.CatalogFoodSeedCode);
    }

    [Fact]
    public void Batch_entries_and_quick_adds_write_the_link_only_when_present()
    {
        var date = new DateOnly(2026, 12, 22);
        var unlinked = new BatchNutritionDiaryEntryInput(null, DiaryMealType.Dinner, "Rice", 150, "g", 1, 200, 4, 44, 0.5m,
            new DateTime(2026, 12, 22, 18, 0, 0, DateTimeKind.Utc));
        var linked = unlinked with { CatalogFoodSeedCode = SeedCode };

        // Without the link the server hashes the same bytes it hashed before the field existed.
        Assert.DoesNotContain("catalogFoodSeedCode", JsonSerializer.Serialize(unlinked, Wire), StringComparison.Ordinal);
        Assert.Contains("catalogFoodSeedCode", JsonSerializer.Serialize(linked, Wire), StringComparison.Ordinal);

        var quickAdd = new QuickAddNutritionDiaryEntry(Guid.NewGuid(), date, DiaryMealType.Snack, "Rice", 200);
        Assert.DoesNotContain("catalogFoodSeedCode", JsonSerializer.Serialize(quickAdd, Wire), StringComparison.Ordinal);
        Assert.Equal(SeedCode, JsonSerializer.Deserialize<QuickAddNutritionDiaryEntry>(
            JsonSerializer.Serialize(quickAdd with { CatalogFoodSeedCode = SeedCode }, Wire), Wire)!.CatalogFoodSeedCode);

        var copyPreviewItem = new DiaryCopyFoodDto("snapshot:1", "Rice", DiaryMealType.Dinner, 200, 4, 44, 0.5m);
        Assert.DoesNotContain("catalogFoodSeedCode", JsonSerializer.Serialize(copyPreviewItem, Wire), StringComparison.Ordinal);
    }

    [Fact]
    public void A_search_result_from_an_older_server_has_no_seed_code_and_a_newer_one_keeps_it()
    {
        const string olderItem = """
            {"id":7,"name":"Carrot, raw","calories":41,"protein":0.9,"carbs":9.6,"fats":0.2,"servingSize":100,
             "servingSizeUnit":"g","servingOptionsJson":null,"sourceSummary":"Nutrition_Source_UsdaFoodDataCentral",
             "nutritionSummary":"","isCustom":false,"foodKey":"fdc:1"}
            """;

        Assert.Null(JsonSerializer.Deserialize<FoodCatalogItemDto>(olderItem, Wire)!.SeedCode);

        var newer = JsonSerializer.Deserialize<FoodCatalogItemDto>(olderItem, Wire)! with { SeedCode = SeedCode };
        Assert.Equal(SeedCode, JsonSerializer.Deserialize<FoodCatalogItemDto>(JsonSerializer.Serialize(newer, Wire), Wire)!.SeedCode);
    }

    [Fact]
    public void An_older_client_ignores_the_link_a_newer_server_sends()
    {
        // The older client's search DTO has no seed code; the field it does not know is skipped, not refused.
        const string newerItem = """
            {"id":7,"name":"Carrot, raw","calories":41,"protein":0.9,"carbs":9.6,"fats":0.2,"servingSize":100,
             "servingSizeUnit":"g","servingOptionsJson":null,"sourceSummary":"s","nutritionSummary":"","isCustom":false,
             "foodKey":"fdc:1","seedCode":"urn:x"}
            """;

        var older = JsonSerializer.Deserialize<OlderFoodCatalogItem>(newerItem, Wire);

        Assert.Equal("Carrot, raw", older!.Name);
    }

    private sealed record OlderFoodCatalogItem(int Id, string Name, float? Calories);
}
