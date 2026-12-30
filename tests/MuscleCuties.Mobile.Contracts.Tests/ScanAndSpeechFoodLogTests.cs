using System.Reflection;
using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The add-food sheet from a barcode or a spoken phrase to a saved entry.</summary>
public sealed class ScanAndSpeechFoodLogTests
{
    private const string Code = "3017620422003";

    [Theory]
    [InlineData(BarcodeCaptureOutcome.TypeDigits, true, true, false)]
    [InlineData(BarcodeCaptureOutcome.PermissionDenied, true, true, true)]
    [InlineData(BarcodeCaptureOutcome.Cancelled, false, false, false)]
    public async Task The_camera_opens_at_once_and_leaves_to_the_digits_or_back_to_the_foods(
        BarcodeCaptureOutcome outcome, bool staysOpen, bool types, bool denied)
    {
        var camera = new Camera(new BarcodeCameraCaptureResult(outcome));
        using var vm = new FoodLogViewModel(new DiaryFoodSearchViewModelTests.FakeDiary(), new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
            barcodeHardwareService: camera);
        await vm.OpenAddFoodAsync(MealType.Lunch);

        await vm.OpenBarcodeScannerAsync();

        Assert.Equal(1, camera.Captures);
        Assert.Equal(staysOpen, vm.IsBarcodeScannerVisible);
        Assert.Equal(!staysOpen, vm.IsFastLoggingVisible);
        Assert.Equal(types, vm.IsTypingBarcode);
        Assert.Equal(denied, vm.IsCameraDenied);
        Assert.Empty(vm.BarcodeScanStatus);
    }

    private sealed class Camera(BarcodeCameraCaptureResult result) : IBarcodeScannerHardwareService
    {
        public int Captures { get; private set; }
        public Task<bool> HasCameraPermissionAsync() => Task.FromResult(true);
        public Task<bool> RequestCameraPermissionAsync() => Task.FromResult(true);
        public Task<BarcodeCameraCaptureResult> CaptureBarcodeAsync(CancellationToken cancellationToken = default)
        {
            Captures++;
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task A_found_package_starts_with_one_serving_and_names_its_source()
    {
        var (vm, diary, _) = await OpenScannerAsync(new BarcodeLookupResult(true, true, Code,
            new FoodCatalogItemDto(7, "Spread", 539, 6.3f, 57.5f, 30.9f, 15, "g", null, FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, "", true), null));

        await vm.LookupBarcodeAsync(Code);

        Assert.True(vm.IsPortionEditor);
        Assert.Equal("15", vm.PortionGramsText);
        // The bar names the product, and nothing repeats what the form already shows.
        Assert.Equal("Spread", vm.EditModalTitle);
        Assert.False(vm.IsStatusVisible);
        Assert.Equal("Nutrition_Barcode_SourceOpenFoodFacts", vm.ScannedFoodSourceText);
        Assert.Equal(80.9, vm.EditingCalories, 0.2);
        Assert.True(vm.HasScannedFoodSource);
        await vm.SaveFoodItemCommand.ExecuteAsync(null);
        Assert.Equal(80.9, Assert.Single(diary.Saved).Calories, 0.2);
    }

    [Fact]
    public async Task A_drink_explains_its_millilitres_and_a_package_without_a_serving_starts_at_100()
    {
        var (vm, _, _) = await OpenScannerAsync(new BarcodeLookupResult(true, true, Code,
            new FoodCatalogItemDto(7, "Cola", 42, 0, 10.6f, 0, null, "g", null, FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, "", true), null)
        {
            KnownLabel = new PackagedFoodLabel("Cola", null) { IsSoldInMillilitres = true }
        });

        await vm.LookupBarcodeAsync(Code);

        Assert.Equal("100", vm.PortionGramsText);
        Assert.Equal("Nutrition_Barcode_SourceOpenFoodFactsMl", vm.ScannedFoodSourceText);
    }

    [Fact]
    public async Task An_unknown_package_opens_the_form_and_its_code_is_kept_after_saving()
    {
        var (vm, diary, foods) = await OpenScannerAsync(new BarcodeLookupResult(false, true, Code, null, "unknown"));

        await vm.LookupBarcodeAsync(Code);

        Assert.True(vm.IsManualEditorVisible);
        Assert.Contains(Code, vm.ScannedFoodNote);
        Assert.Equal(string.Empty, vm.EditingItemName);
        vm.EditingItemName = "Village jam";
        vm.PlainCaloriesText = "250";
        vm.PlainProteinText = "0";
        vm.PlainCarbsText = "62";
        vm.PlainFatText = "0";
        // The label is per 100 g and says so; the meal and the amount come next.
        Assert.True(vm.IsLabelForm);
        Assert.False(vm.ShowsMealPicker);
        Assert.Equal("Common_Continue", vm.SaveActionText);
        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        Assert.Empty(diary.Saved);
        Assert.Empty(foods);
        Assert.True(vm.IsPortionEditor);
        Assert.True(vm.ShowsMealPicker);
        Assert.Equal(("Village jam", "100", "Common_Save"), (vm.EditModalTitle, vm.PortionGramsText, vm.SaveActionText));
        vm.PortionGramsText = "50";
        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        var logged = Assert.Single(diary.Saved);
        Assert.Equal(("Village jam", 50d, 125d, 31d), (logged.Name, logged.ServingSize, logged.Calories, logged.Carbs));
        var kept = Assert.Single(foods);
        Assert.Equal((Code, 100f, 250f), (kept.GtinUpc, kept.ServingAmount, kept.Calories));
        Assert.Null(kept.Source);
    }

    [Fact]
    public async Task An_incomplete_label_fills_in_what_is_known_and_leaves_the_rest_empty()
    {
        var (vm, _, _) = await OpenScannerAsync(new BarcodeLookupResult(false, true, Code, null, "incomplete")
        {
            KnownLabel = new PackagedFoodLabel("Bar", "Brand") { Calories = 250 }
        });

        await vm.LookupBarcodeAsync(Code);

        Assert.Equal(("Bar", "250", ""), (vm.EditingItemName, vm.PlainCaloriesText, vm.PlainProteinText));
        Assert.True(vm.HasScannedFoodSource);

        await vm.OpenAddFoodAsync(MealType.Lunch);
        Assert.False(vm.HasScannedFoodNote);
        Assert.False(vm.HasScannedFoodSource);
    }

    [Fact]
    public async Task A_label_with_an_empty_macro_is_logged_but_not_kept_for_the_next_scan()
    {
        var (vm, diary, foods) = await OpenScannerAsync(new BarcodeLookupResult(false, true, Code, null, "unknown"));
        await vm.LookupBarcodeAsync(Code);
        vm.EditingItemName = "Village jam";
        vm.PlainCaloriesText = "250";
        await vm.SaveFoodItemCommand.ExecuteAsync(null);
        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        Assert.Single(diary.Saved);
        Assert.Empty(foods);
    }

    [Fact]
    public async Task A_found_product_is_kept_with_her_corrections_only_after_she_saves_it()
    {
        var label = new PackagedFoodLabel("Spread", null) { Calories = 400, Protein = 6, Carbs = 58, Fats = 31, ServingGrams = 20 };
        var answer = new BarcodeLookupResult(true, true, Code,
            new FoodCatalogItemDto(0, "Spread", 400, 6, 58, 31, 20, "g", null, FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, "", true), null)
        {
            KnownLabel = label
        };
        var (vm, diary, foods) = await OpenScannerAsync(answer);
        await vm.LookupBarcodeAsync(Code);
        vm.CloseEditModalCommand.Execute(null);
        Assert.Empty(foods);

        await vm.OpenAddFoodAsync(MealType.Lunch);
        await vm.OpenBarcodeScannerAsync();
        await vm.LookupBarcodeAsync(Code);
        vm.PortionGramsText = "50";
        vm.EditFoodDetailsCommand.Execute(null);
        Assert.Equal(("Spread", "400"), (vm.EditingItemName, vm.PlainCaloriesText));
        vm.PlainCaloriesText = "540";
        await vm.SaveFoodItemCommand.ExecuteAsync(null);
        Assert.Equal("50", vm.PortionGramsText);
        await vm.SaveFoodItemCommand.ExecuteAsync(null);

        Assert.Equal(270, Assert.Single(diary.Saved).Calories);
        var kept = Assert.Single(foods);
        // Stored for its serving of 20 g, which is the same 540 kcal in 100 g.
        Assert.Equal((Code, 20f), (kept.GtinUpc, kept.ServingAmount));
        Assert.Equal(108f, kept.Calories, 0.01f);
        Assert.Equal(FoodCatalogProvenanceRule.OpenFoodFactsDataType, kept.Source);
    }

    [Fact]
    public async Task Recent_foods_that_arrive_late_leave_the_notes_about_the_spoken_foods()
    {
        var diary = new TodayFlowsWorkflowTests.FakeDiary { RecentGate = new() };
        using var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        var opening = vm.OpenAddFoodAsync(MealType.Lunch);
        vm.ShowSpokenFoods("two eggs and xyzzy");
        var note = vm.FoodSearchStatus;
        Assert.Contains("Nutrition_Voice_NotFoundFormat", note);

        diary.RecentGate.SetResult();
        await opening;

        Assert.Equal(note, vm.FoodSearchStatus);
        Assert.Single(vm.FoodSearchResults, row => row.IsSelected);
    }

    [Theory]
    [InlineData("a slice of tomato and two eggs")]
    [InlineData("a slice of onion and two eggs")]
    public async Task A_slice_of_something_nobody_slices_by_weight_asks_to_check_the_amount(string phrase)
    {
        var (vm, _) = await OpenSearchAsync();
        vm.ShowSpokenFoods(phrase);
        Assert.Contains("Nutrition_Voice_CheckAmountFormat", vm.FoodSearchStatus);

        vm.ShowSpokenFoods("two slices of bread and two eggs");
        Assert.DoesNotContain("Nutrition_Voice_CheckAmountFormat", vm.FoodSearchStatus);
    }

    [Fact]
    public async Task A_service_that_did_not_answer_keeps_the_typed_code_and_offers_the_form()
    {
        var (vm, _, _) = await OpenScannerAsync(new BarcodeLookupResult(false, true, Code, null, "unknown") { IsOutsideSourceUnavailable = true });
        vm.BarcodeInputText = Code;

        await vm.LookupBarcodeAsync(Code);

        Assert.True(vm.IsBarcodeScannerVisible);
        Assert.Contains(Code, vm.BarcodeScanStatus);
        vm.EnterScannedFoodByHandCommand.Execute(null);
        Assert.True(vm.IsManualEditorVisible);
    }

    [Fact]
    public async Task Several_spoken_foods_become_ticked_rows_with_their_amounts_and_nothing_is_saved()
    {
        var (vm, diary) = await OpenSearchAsync();

        vm.ShowSpokenFoods("two eggs and 200 grams of rice");

        var picked = vm.FoodSearchResults.Where(row => row.IsSelected).Select(row => row.Item).ToList();
        Assert.Equal(2, picked.Count);
        Assert.Contains("egg", picked[0].Name, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(picked[0].ServingSize, 90, 130);
        Assert.Contains("rice", picked[1].Name, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(200, picked[1].ServingSize);
        Assert.True(vm.IsQuickSelectionMode);
        // Only what she said and its foods are on screen, until she adds or cancels them.
        Assert.Equal("Nutrition_Voice_YouSaidFormat:two eggs and 200 grams of rice", vm.SpokenFoodsNote);
        Assert.True(vm.HasSpokenFoods);
        Assert.False(vm.ShowsCommonFoods);
        Assert.Empty(diary.Saved);
    }

    [Fact]
    public async Task Cancelling_the_spoken_foods_brings_the_whole_sheet_back()
    {
        var (vm, diary) = await OpenSearchAsync();
        vm.ShowSpokenFoods("two eggs and 200 grams of rice");

        vm.ToggleQuickSelectionModeCommand.Execute(null);

        Assert.False(vm.HasSpokenFoods);
        Assert.False(vm.HasSelectedQuickFoods);
        Assert.Empty(vm.FoodSearchResults);
        Assert.True(vm.ShowsCommonFoods);
        Assert.Empty(diary.Saved);

        vm.ShowSpokenFoods("two eggs and 200 grams of rice");
        vm.CloseEditModalCommand.Execute(null);
        await vm.OpenAddFoodAsync(MealType.Lunch);
        Assert.False(vm.HasSpokenFoods);
        Assert.Empty(vm.FoodSearchResults);
        Assert.False(vm.HasSelectedQuickFoods);
    }

    [Theory]
    [InlineData("xyzzy")]
    [InlineData("two xyzzy and three plugh")]
    public async Task Words_that_name_no_food_go_into_the_search_where_she_can_fix_them(string phrase)
    {
        var (vm, _) = await OpenSearchAsync();
        vm.ShowSpokenFoods(phrase);

        Assert.Equal(phrase, vm.FoodSearchQuery);
        Assert.True(vm.HasFoodSearchStatus);
        Assert.False(vm.HasSpokenFoods);
        Assert.False(vm.IsQuickSelectionMode);
    }

    [Fact]
    public void Speech_leads_to_the_foods_without_a_question_in_between()
    {
        var code = File.ReadAllText(Path.Combine(UiRoot(), "Controls", "Nutrition", "FoodLogEntrySheet.xaml.cs"));
        Assert.DoesNotContain("DisplayPromptAsync", code, StringComparison.Ordinal);
        Assert.Contains("viewModel.ShowSpokenFoods(draft);", code, StringComparison.Ordinal);
    }

    private static string UiRoot([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "src", "MuscleCuties.UI");

    [Theory]
    [InlineData("two eggs and toast", "bread")]
    [InlineData("два яйца и тост", "bread")]
    [InlineData("two eggs and a cup of milk", "milk")]
    [InlineData("двести грамм курицы и стакан молока", "milk")]
    [InlineData("я съела овсянку с бананом", "banana")]
    public async Task Everyday_phrases_find_every_food(string phrase, string lastFood)
    {
        var (vm, _) = await OpenSearchAsync();
        vm.ShowSpokenFoods(phrase);

        var picked = vm.FoodSearchResults.Where(row => row.IsSelected).Select(row => row.Item.Name).ToList();
        Assert.True(picked.Count == 2, string.Join(", ", picked) + " / " + vm.FoodSearchStatus);
        Assert.Contains(lastFood, picked[1], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_food_nobody_knows_is_named_and_the_known_ones_stay_ticked()
    {
        var (vm, _) = await OpenSearchAsync();
        vm.ShowSpokenFoods("two eggs and xyzzy");

        Assert.Single(vm.FoodSearchResults, row => row.IsSelected);
        Assert.Equal("xyzzy", vm.FoodSearchQuery);
        Assert.Contains("xyzzy", vm.FoodSearchStatus);
    }

    [Fact]
    public async Task One_food_without_an_amount_is_a_plain_search()
    {
        var (vm, _) = await OpenSearchAsync();
        vm.ShowSpokenFoods("I had some honey");

        Assert.Equal("honey", vm.FoodSearchQuery);
        Assert.DoesNotContain(vm.FoodSearchResults, row => row.IsSelected);
    }

    [Fact]
    public void A_pause_ends_the_phrase_and_a_late_empty_reading_erases_nothing()
    {
        var speech = new SpeechEndpoint(TimeSpan.Zero);
        Assert.False(speech.IsOver(TimeSpan.FromSeconds(5)));
        speech.Hear("two eggs", TimeSpan.FromSeconds(5));
        speech.Hear("two eggs and toast", TimeSpan.FromSeconds(6.5));
        speech.Hear("", TimeSpan.FromSeconds(7));
        Assert.False(speech.IsOver(TimeSpan.FromSeconds(8)));
        Assert.True(speech.IsOver(TimeSpan.FromSeconds(8.5)));
        Assert.Equal("two eggs and toast", speech.Transcript);
        Assert.True(new SpeechEndpoint(TimeSpan.Zero).IsOver(SpeechEndpoint.WaitForFirstWord));
    }

    private static async Task<(FoodLogViewModel, DiaryFoodSearchViewModelTests.FakeDiary)> OpenSearchAsync()
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]));
        await vm.OpenAddFoodAsync(MealType.Lunch);
        return (vm, diary);
    }

    private static async Task<(FoodLogViewModel, DiaryFoodSearchViewModelTests.FakeDiary, List<CreateCustomFoodRequest>)> OpenScannerAsync(
        BarcodeLookupResult answer)
    {
        var diary = new DiaryFoodSearchViewModelTests.FakeDiary();
        var overview = DispatchProxy.Create<INutritionOverviewUseCase, Overview>();
        var vm = new FoodLogViewModel(diary, new RecipePortionUseCase(), new WaterQuickAddDefaults([250]),
            barcodeUseCase: new Lookup(answer), overviewUseCase: overview);
        await vm.OpenAddFoodAsync(MealType.Lunch);
        await vm.OpenBarcodeScannerAsync();
        return (vm, diary, ((Overview)overview).Foods);
    }

    private sealed class Lookup(BarcodeLookupResult answer) : ILookupBarcodeUseCase
    {
        public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, CancellationToken cancellationToken = default) => Task.FromResult(answer);
        public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, Guid? ownerUserId, CancellationToken cancellationToken = default) => Task.FromResult(answer);
    }

    /// <summary>Records the personal foods the sheet keeps.</summary>
    public class Overview : DispatchProxy
    {
        internal List<CreateCustomFoodRequest> Foods { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Foods.Add(Assert.IsType<CreateCustomFoodRequest>(args![0]));
            return Task.FromResult(new CustomFoodResultDto(7, "", 0, 0, 0, 0, "", null, null, null, ""));
        }
    }
}
