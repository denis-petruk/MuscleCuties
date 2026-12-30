using MuscleCuties.Core.Domain.Nutrition;
// Custom food entry that is not in the catalog.
// Second half of NutritionViewModel; see its declaration for the full contract.

using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The custom-food form: a food the catalog does not hold, entered with its serving and macros.</summary>
public partial class NutritionViewModel
{
    /// <summary>Switches the food finder between the catalog search and the custom-food form.</summary>
    private void ToggleCustomFoodPanel()
    {
        SelectFoodSource(IsCustomFoodPanelVisible ? MealFoodSource.Search : MealFoodSource.Custom);
    }

    /// <summary>Saves a custom food and selects it as the ingredient, refusing a form whose name, serving or calories</summary>
    /// cannot be read.</summary>
    private async Task CreateCustomFoodAsync()
    {
        var accountRevision = _accountRevision;
        if (!TryParseAmount(CustomFoodServingAmount, out var servingAmount) ||
            !TryParseAmount(CustomFoodCalories, out var calories) ||
            !TryParseOptionalMacro(CustomFoodProtein, out var protein) ||
            !TryParseOptionalMacro(CustomFoodCarbs, out var carbs) ||
            !TryParseOptionalMacro(CustomFoodFats, out var fats) ||
            !TryParseOptionalNutrient(CustomFoodIron, out var iron) ||
            !TryParseOptionalNutrient(CustomFoodVitaminB12, out var vitaminB12) ||
            !TryParseOptionalNutrient(CustomFoodVitaminD, out var vitaminD) ||
            !TryParseOptionalNutrient(CustomFoodCalcium, out var calcium))
        {
            AddFoodMessage = "Ui_Nutrition_Error_CustomFoodInvalid";
            return;
        }

        // An empty macro is saved as zero, which the next scan would show as the label's own value, so the code is left out.
        var scanned = new[] { CustomFoodProtein, CustomFoodCarbs, CustomFoodFats }.Any(string.IsNullOrWhiteSpace) ? null : _scannedDraft;
        IsBusy = true;
        try
        {
            var food = await _overviewUseCase.CreateCustomFoodAsync(new CreateCustomFoodRequest(
                CustomFoodName,
                servingAmount,
                SelectedCustomFoodServingUnit,
                calories,
                protein,
                carbs,
                fats,
                CustomFoodCompanySource,
                iron,
                vitaminB12,
                vitaminD,
                calcium,
                scanned?.Barcode,
                scanned is { IsOpenFoodFacts: true } ? FoodCatalogProvenanceRule.OpenFoodFactsDataType : null));

            if (accountRevision != _accountRevision) return;
            var item = CreateFoodSearchResultItem(NutritionPresentationMapper.FromCustomFood(food));
            ResetFoodSource();
            IsCustomFoodPanelVisible = false;
            SelectedFoodResult = item;
            FoodSearchResults = [];
            ResetFoodSearchPaging();
            FoodGrams = "1";
            ClearCustomFoodForm();
            AddFoodMessage = $"{item.Name} saved. Add it to this meal when ready.";
        }
        catch when (accountRevision != _accountRevision)
        {
            // The old account's operation must not update this screen.
        }
        catch (ArgumentException)
        {
            AddFoodMessage = "Ui_Nutrition_Error_CheckFoodValues";
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[NutritionViewModel] Custom food save failed ({ex.GetType().Name}).");
            AddFoodMessage = "Ui_Nutrition_Error_SaveFood";
        }
        finally
        {
            if (accountRevision == _accountRevision) IsBusy = false;
        }
    }

    /// <summary>Empties the form back to a hundred grams, which is the unit its numbers are entered against.</summary>
    private void ClearCustomFoodForm()
    {
        _scannedDraft = null;
        CustomFoodName = string.Empty;
        CustomFoodCalories = string.Empty;
        CustomFoodCompanySource = string.Empty;
        CustomFoodIron = string.Empty;
        CustomFoodVitaminB12 = string.Empty;
        CustomFoodVitaminD = string.Empty;
        CustomFoodCalcium = string.Empty;
        CustomFoodProtein = string.Empty;
        CustomFoodCarbs = string.Empty;
        CustomFoodFats = string.Empty;
        CustomFoodServingAmount = "100";
        SelectedCustomFoodServingUnit = "g";
    }

    /// <summary>A macro value, where an empty field means none of that macro rather than an error.</summary>
    private static bool TryParseOptionalMacro(string value, out float amount)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            amount = 0f;
            return true;
        }

        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out amount) &&
            !float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out amount))
        {
            amount = 0f;
            return false;
        }

        return float.IsFinite(amount) && amount >= 0f;
    }

    /// <summary>A micronutrient value, where empty means unreported and is kept apart from zero.</summary>
    private static bool TryParseOptionalNutrient(string value, out float? amount)
    {
        amount = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) &&
            !float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
            return false;
        if (!float.IsFinite(parsed) || parsed < 0f)
            return false;
        amount = parsed;
        return true;
    }
}
