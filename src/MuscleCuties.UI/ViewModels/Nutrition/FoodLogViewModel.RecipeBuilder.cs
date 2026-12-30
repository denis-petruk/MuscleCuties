// Recipe creation, ingredient rows, and saved-recipe loading.
// Second half of FoodLogViewModel; see its declaration for the full contract.

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes.Contracts;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The recipe builder: ingredients from the catalog or by hand, a live preview of the totals, and loading a
/// saved recipe back into the editor.</summary>
public partial class FoodLogViewModel
{
    private const float InitialRecipeServings = 1f;
    private const float DefaultCatalogRecipeGrams = 100f;
    private const int FirstSavedRecipeIndex = 0;
    private const int InitialRecipeConcurrencyVersion = 1;
    private const int MaximumRecipeFoodResults = 12;
    private int _recipeEditorRevision;
    private static readonly ConcurrentDictionary<string, CompositeFormat> RecipePreviewFormats = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualEditorVisible), nameof(EditModalTitle))]
    private bool _isRecipeBuilderVisible;
    [ObservableProperty] private Guid? _editingRecipeId;
    [ObservableProperty] private int _editingRecipeVersion = InitialRecipeConcurrencyVersion;
    [ObservableProperty] private string _recipeName = string.Empty;
    [ObservableProperty] private string _recipeDescription = string.Empty;
    [ObservableProperty] private string _recipeServingsText = InitialRecipeServings.ToString(CultureInfo.CurrentCulture);
    [ObservableProperty] private string _recipeCookedWeightText = string.Empty;
    [ObservableProperty] private string _recipeEditorStatus = string.Empty;
    /// <summary>The recipe's per-serving totals, worked out from the ingredients as they stand. Null while a field does not
    /// read as a number or there is no ingredient yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecipePreview), nameof(RecipePreviewSummary))]
    private RecipeNutrientSummary? _recipeTotals;

    /// <summary>What she typed to find an ingredient.</summary>
    [ObservableProperty] private string _recipeIngredientQuery = string.Empty;
    /// <summary>Catalog foods that match the ingredient search, with their nutrients per 100 g.</summary>
    public ObservableCollection<QuickFoodItemUiModel> RecipeIngredientResults { get; } = [];
    /// <summary>True when the ingredient search has matches to show.</summary>
    public bool HasRecipeIngredientResults => RecipeIngredientResults.Count > 0;

    /// <summary>The ingredients being edited.</summary>
    public ObservableCollection<RecipeIngredientEditor> RecipeEditorIngredients { get; } = [];
    /// <summary>True when recipe creation is available.</summary>
    public bool CanCreateRecipes => _createRecipeUseCase is not null;
    /// <summary>True when a preview is shown.</summary>
    public bool HasRecipePreview => RecipeTotals is not null;
    /// <summary>The recipe's totals as one line, or the prompt to add ingredients while it has none.</summary>
    public string RecipePreviewSummary => RecipeTotals is { } totals
        ? string.Format(CultureInfo.CurrentCulture, RecipePreviewFormats.GetOrAdd(UiTextCatalog.Get("Nutrition_Recipe_PreviewSummary"), CompositeFormat.Parse),
            totals.PerServingCalories, totals.PerServingProtein, totals.PerServingCarbs,
            totals.PerServingFats, totals.PerServingGrams)
        : string.Empty;

    /// <summary>Opens the recipe builder.</summary>
    [RelayCommand]
    public void OpenRecipeBuilder()
    {
        if (IsWriting || !IsEditModalVisible || !CanCreateRecipes) return;
        ResetRecipeBuilder();
        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        IsRecipeBuilderVisible = true;
        CancelFoodSearch();
    }

    /// <summary>Fills the builder from a saved recipe, so an existing recipe is edited rather than recreated.</summary>
    public void LoadSavedRecipeIntoEditor(RecipeDetailsItem? details)
    {
        if (details is null || IsWriting || !CanCreateRecipes) return;
        ResetRecipeBuilder();
        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = false;
        IsRecipeBuilderVisible = true;
        EditingRecipeId = details.Id;
        EditingRecipeVersion = Math.Max(InitialRecipeConcurrencyVersion, details.ConcurrencyVersion);
        RecipeName = details.Name;
        RecipeDescription = details.Description ?? string.Empty;
        RecipeServingsText = details.ServingsCount.ToString(CultureInfo.CurrentCulture);
        RecipeCookedWeightText = details.CookedWeightGrams.HasValue
            ? details.CookedWeightGrams.Value.ToString(CultureInfo.CurrentCulture)
            : string.Empty;
        IsCookedWeightOpen = !string.IsNullOrWhiteSpace(RecipeCookedWeightText);

        foreach (var ing in details.Ingredients)
        {
            var row = new RecipeIngredientEditor
            {
                OriginalFiber = ing.Fiber,
                OriginalSugarAlcohols = ing.SugarAlcohols
            };
            if (ing.FoodItemId.HasValue && ing.FoodItemId.Value != Guid.Empty)
            {
                row.ApplyCatalogSnapshot(
                    ing.FoodItemId.Value,
                    ing.Name,
                    ing.Grams,
                    ing.Calories,
                    ing.Protein,
                    ing.Carbs,
                    ing.Fats,
                    ing.SourceKind ?? "Catalog",
                    ing.SourceLabel,
                    ing.SourceVersion);
            }
            else
            {
                row.Name = ing.Name;
                row.Grams = ing.Grams.ToString(CultureInfo.CurrentCulture);
                row.Calories = ing.Calories.ToString(CultureInfo.CurrentCulture);
                row.Protein = ing.Protein.ToString(CultureInfo.CurrentCulture);
                row.Carbs = ing.Carbs.ToString(CultureInfo.CurrentCulture);
                row.Fats = ing.Fats.ToString(CultureInfo.CurrentCulture);
            }
            row.PropertyChanged += OnRecipeIngredientChanged;
            RecipeEditorIngredients.Add(row);
        }
        InvalidateRecipePreview();
    }

    /// <summary>Adds a catalog food from the ingredient search. Its weight starts at the usual portion, or 100 g, and its
    /// nutrients follow the catalog's per-100 g values.</summary>
    [RelayCommand]
    public void PickRecipeFood(QuickFoodItemUiModel? food)
    {
        if (food?.Item.CatalogFoodSeedCode is not { } seedCode || IsWriting || !IsRecipeBuilderVisible) return;
        var catalog = food.Item;
        var grams = HouseholdMeasure.PortionGrams(CatalogFoodSearch.Find(seedCode)?.Slug);
        var scale = grams / DefaultCatalogRecipeGrams;
        var row = new RecipeIngredientEditor();
        row.ApplyCatalogSnapshot(RecipeFoodId(seedCode), catalog.Name, grams,
            (float)(catalog.Calories * scale), (float)(catalog.Protein * scale),
            (float)(catalog.Carbs * scale), (float)(catalog.Fat * scale),
            sourceKind: "Catalog", sourceLabel: null, sourceVersion: seedCode);
        row.CatalogSeedCode = seedCode;
        row.PropertyChanged += OnRecipeIngredientChanged;
        RecipeEditorIngredients.Add(row);
        RecipeIngredientQuery = string.Empty;
        InvalidateRecipePreview();
    }

    /// <summary>Adds a row for a food that is not in the list: every field is typed by hand.</summary>
    [RelayCommand]
    public void EnterRecipeIngredientByHand()
    {
        RecipeIngredientQuery = string.Empty;
        AddRecipeIngredient();
    }

    /// <summary>Lists the catalog foods that match the ingredient search, offline, with nutrients per 100 g.</summary>
    partial void OnRecipeIngredientQueryChanged(string value) => RefreshRecipeIngredientResults();

    private void RefreshRecipeIngredientResults()
    {
        RecipeIngredientResults.Clear();
        var query = RecipeIngredientQuery.Trim();
        if (query.Length > 0)
        {
            foreach (var food in DiaryFoodSearch.Search(query, [], IsRussian, 0, MaximumRecipeFoodResults).Catalog)
                RecipeIngredientResults.Add(new QuickFoodItemUiModel(ToRow(food, null)));
        }
        OnPropertyChanged(nameof(HasRecipeIngredientResults));
    }

    /// <summary>A stable identifier for a catalog food, so the same food always names the same ingredient.</summary>
    private static Guid RecipeFoodId(string seedCode) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"catalog-food:{seedCode}")).AsSpan(0, 16));

    /// <summary>The per-serving totals the server computes, worked out here by the same rule. Null while a field is not a
    /// number or there is no ingredient.</summary>
    private RecipeNutrientSummary? TryCalculateRecipeTotals()
    {
        if (RecipeEditorIngredients.Count == 0) return null;
        try
        {
            var ingredients = RecipeEditorIngredients.Select(row => new MuscleCuties.Core.Domain.Nutrition.RecipeIngredient(Guid.Empty, row.Name,
                ParseRecipeNumber(row.Grams), ParseRecipeNumber(row.Calories), ParseRecipeNumber(row.Protein),
                ParseRecipeNumber(row.Carbs), ParseRecipeNumber(row.Fats), row.Fiber, row.SugarAlcohols)).ToList();
            var cooked = string.IsNullOrWhiteSpace(RecipeCookedWeightText) ? (float?)null : ParseRecipeNumber(RecipeCookedWeightText);
            return RecipeBatchCalculationRule.Calculate(ingredients, ParseRecipeNumber(RecipeServingsText), cooked);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Adds an empty ingredient row.</summary>
    [RelayCommand]
    public void AddRecipeIngredient()
    {
        if (IsWriting || !IsRecipeBuilderVisible) return;
        var row = new RecipeIngredientEditor();
        row.PropertyChanged += OnRecipeIngredientChanged;
        RecipeEditorIngredients.Add(row);
        InvalidateRecipePreview();
    }

    /// <summary>Removes an ingredient row.</summary>
    [RelayCommand]
    public void RemoveRecipeIngredient(RecipeIngredientEditor? row)
    {
        if (IsWriting || row is null || !RecipeEditorIngredients.Contains(row)) return;
        row.PropertyChanged -= OnRecipeIngredientChanged;
        RecipeEditorIngredients.Remove(row);
        InvalidateRecipePreview();
    }

    /// <summary>Saves the recipe.</summary>
    [RelayCommand]
    public async Task SaveRecipeAsync()
    {
        if (IsWriting || !IsRecipeBuilderVisible || _createRecipeUseCase is null) return;

        var revision = _recipeEditorRevision;
        IsWriting = true;
        try
        {
            var saved = await NutritionPresentationMapper.SaveRecipeAsync(
                _createRecipeUseCase, EditingRecipeId, EditingRecipeVersion, RecipeName,
                string.IsNullOrWhiteSpace(RecipeDescription) ? null : RecipeDescription.Trim(),
                ParseRecipeNumber(RecipeServingsText),
                string.IsNullOrWhiteSpace(RecipeCookedWeightText) ? null : ParseRecipeNumber(RecipeCookedWeightText),
                BuildRecipeIngredients());

            if (revision != _recipeEditorRevision || !IsRecipeBuilderVisible) return;
            var summary = new RecipeSummaryItem(saved.Id, saved.Name,
                saved.ServingsCount, saved.PerServingCalories, saved.PerServingProtein, saved.PerServingCarbs,
                saved.PerServingNetCarbs, saved.PerServingFats, saved.PerServingGrams, saved.Ingredients.Count,
                saved.CreatedAtUtc, saved.ConcurrencyVersion);
            var existingIdx = SavedRecipes.ToList().FindIndex(r => r.Id == saved.Id);
            if (existingIdx >= 0)
                SavedRecipes[existingIdx] = summary;
            else
                SavedRecipes.Insert(FirstSavedRecipeIndex, summary);

            NotifyShelfVisibility();
            ResetRecipeBuilder();
            IsFastLoggingVisible = IsEditModalVisible;
            ShowStatus(UiTextCatalog.Get("Nutrition_Recipe_Saved"));
        }
        catch (FormatException) { RecipeEditorStatus = "Nutrition_Recipe_NumberError"; }
        catch (ArgumentException) { RecipeEditorStatus = "Nutrition_Recipe_ValidationError"; }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Recipe save failed ({ex.GetType().Name}).");
            RecipeEditorStatus = "Nutrition_Recipe_SaveError";
        }
        finally { IsWriting = false; }
    }

    /// <summary>The ingredients as they are sent to the server.</summary>
    public List<RecipeIngredientInput> BuildRecipeIngredients() =>
        RecipeEditorIngredients.Select(row => new RecipeIngredientInput(
            row.FoodItemId,
            row.Name,
            ParseRecipeNumber(row.Grams),
            ParseRecipeNumber(row.Calories),
            ParseRecipeNumber(row.Protein),
            ParseRecipeNumber(row.Carbs),
            ParseRecipeNumber(row.Fats),
            row.Fiber,
            row.SugarAlcohols,
            SourceKind: row.SourceKind,
            SourceLabel: row.SourceLabel,
            SourceVersion: row.SourceVersion)).ToList();

    /// <summary>Reads the number, or zero when unreadable.</summary>
    private static float ParseRecipeNumber(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
            ? value
            : throw new FormatException("Invalid recipe number.");

    /// <summary>Drops the stale preview when an ingredient changes.</summary>
    private void OnRecipeIngredientChanged(object? sender, PropertyChangedEventArgs args) => InvalidateRecipePreview();
    /// <summary>Drops the stale preview when the name changes.</summary>
    partial void OnRecipeNameChanged(string value) => InvalidateRecipePreview();
    /// <summary>Drops the stale preview when the description changes.</summary>
    partial void OnRecipeDescriptionChanged(string value) => InvalidateRecipePreview();
    /// <summary>Drops the stale preview when the servings change.</summary>
    partial void OnRecipeServingsTextChanged(string value) => InvalidateRecipePreview();
    /// <summary>Drops the stale preview when the cooked weight changes.</summary>
    partial void OnRecipeCookedWeightTextChanged(string value)
    {
        InvalidateRecipePreview();
        if (!string.IsNullOrWhiteSpace(value)) IsCookedWeightOpen = true;
    }

    /// <summary>Whether the optional cooked-weight field is shown. It stays hidden behind one quiet row until used.</summary>
    [ObservableProperty] private bool _isCookedWeightOpen;

    /// <summary>Opens the optional cooked-weight field from its quiet row.</summary>
    [RelayCommand]
    public void OpenCookedWeight() => IsCookedWeightOpen = true;

    /// <summary>Marks the preview stale after an ingredient changed, so it is recomputed before it is shown again.</summary>
    private void InvalidateRecipePreview()
    {
        _recipeEditorRevision++;
        RecipeEditorStatus = string.Empty;
        RecipeTotals = TryCalculateRecipeTotals();
    }

    /// <summary>Empties the builder — name, ingredients and preview — before a new recipe.</summary>
    private void ResetRecipeBuilder()
    {
        _recipeEditorRevision++;
        IsRecipeBuilderVisible = false;
        EditingRecipeId = null;
        EditingRecipeVersion = InitialRecipeConcurrencyVersion;
        foreach (var row in RecipeEditorIngredients) row.PropertyChanged -= OnRecipeIngredientChanged;
        RecipeEditorIngredients.Clear();
        RecipeName = string.Empty;
        RecipeDescription = string.Empty;
        RecipeServingsText = InitialRecipeServings.ToString(CultureInfo.CurrentCulture);
        RecipeCookedWeightText = string.Empty;
        IsCookedWeightOpen = false;
        RecipeTotals = null;
        RecipeEditorStatus = string.Empty;
        RecipeIngredientQuery = string.Empty;
    }
}
