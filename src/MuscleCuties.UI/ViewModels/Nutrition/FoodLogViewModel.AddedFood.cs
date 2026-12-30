using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Foods added from the add-food sheet, as the note about them names them.</summary>
/// <param name="Name">The food with its amount, or the number of foods.</param>
/// <param name="Calories">Their calories together.</param>
/// <param name="Date">The day they belong to.</param>
/// <param name="Ids">Their diary rows, which Undo removes.</param>
public sealed record FoodsFromSheet(string Name, double Calories, DateOnly Date, IReadOnlyList<Guid> Ids)
{
    /// <summary>Writes the rows. The ids stay the same, so a second try cannot store a food twice.</summary>
    public Func<Task> SaveAsync { get; init; } = () => Task.CompletedTask;
}

/// <summary>What happens after a food is added: Undo on the diary, or the note of the page that shows the sheet.</summary>
public partial class FoodLogViewModel
{
    private FoodsFromSheet? _undoableFoods;

    /// <summary>True while the confirmation on the diary can still take the added food out again.</summary>
    [ObservableProperty] private bool _canUndoLoggedFood;

    /// <summary>Set by a page that shows only the sheet over its own day. It saves one-tap foods behind its own note.</summary>
    public Func<FoodsFromSheet, Task>? LogThroughPageAsync { get; set; }

    /// <summary>Logs a row she tapped. A page with its own note gets it at once; the diary waits for the save.</summary>
    private async Task LogRowAsync(FoodsFromSheet added, string success)
    {
        if (LogThroughPageAsync is not { } logThroughPage)
        {
            await CommitFoodAsync(added.Date, added.SaveAsync, success, added: added);
            return;
        }

        CloseEditModal();
        await logThroughPage(added);
    }

    /// <summary>Logs the ticked rows one by one, each with its own id, so that Undo can remove them.</summary>
    private Task LogRowsThroughPageAsync(DateOnly date, List<LoggedFoodItemDto> rows)
    {
        var timestamp = date.ToDateTime(TimeOnly.FromDateTime(DateTime.Now)).ToUniversalTime();
        var foods = rows.Select(row => row with { Id = Guid.NewGuid(), LoggedAtTimestamp = timestamp }).ToList();
        var waiting = new Queue<LoggedFoodItemDto>(foods);
        var name = foods is [var food]
            ? AddedName(food.Name, food.ServingSize * food.ServingsCount, food.ServingUnit)
            : UiTextCatalog.FormatPlural("Nutrition_LoggedNote_Foods", foods.Count);
        return LogRowAsync(new FoodsFromSheet(name, foods.Sum(item => item.Calories), date, foods.Select(item => item.Id).ToList())
        {
            SaveAsync = async () =>
            {
                while (waiting.TryPeek(out var next))
                {
                    await _dailyLogUseCase.SaveFoodItemAsync(date, next);
                    waiting.Dequeue();
                }
            }
        }, string.Empty);
    }

    private static FoodsFromSheet AddedFood(FoodLogEntry entry) => new(
        AddedName(entry.Name, entry.ServingSize * entry.ServingsCount, entry.ServingUnit), entry.Calories,
        DateOnly.FromDateTime(entry.LoggedAtTimestamp), [entry.Id]);

    /// <summary>"Honey, 20 g"; an amount in servings is left out, because one serving says nothing.</summary>
    private static string AddedName(string name, double amount, string unit) => unit == GramsUnit
        ? UiTextCatalog.Format("Nutrition_LoggedNote_FoodFormat", LoggedMealName.Display(name), DisplayFormat.Decimal2(amount),
            UiTextCatalog.Get("Nutrition_Unit_GramsShort"))
        : LoggedMealName.Display(name);

    /// <summary>Takes the food she has just added out of the diary again. When that fails, Undo stays.</summary>
    [RelayCommand]
    private async Task UndoLoggedFoodAsync()
    {
        if (!CanUndoLoggedFood || IsWriting || _undoableFoods is not { } added) return;
        CanUndoLoggedFood = false;
        var outcome = await CommitFoodAsync(added.Date, async () =>
        {
            foreach (var id in added.Ids)
                await _dailyLogUseCase.DeleteFoodItemAsync(id);
        }, UiTextCatalog.Get("Nutrition_FoodLog_ItemDeleted"), "Nutrition_MealCards_UndoFailed");
        if (outcome == FoodWriteOutcome.Confirmed) return;
        _undoableFoods = added;
        CanUndoLoggedFood = true;
    }
}
