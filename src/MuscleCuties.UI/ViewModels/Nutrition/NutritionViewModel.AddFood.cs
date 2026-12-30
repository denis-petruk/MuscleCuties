// The diary's add-food sheet over Nutrition, so "+" is the same sheet on both pages.

using System.ComponentModel;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>"+" opens the diary's own sheet. What it adds is saved behind this page's note with Undo.</summary>
public partial class NutritionViewModel
{
    private readonly Func<FoodLogViewModel>? _createAddFood;

    /// <summary>The sheet's own state. One is kept for the account and the day.</summary>
    [ObservableProperty] private FoodLogViewModel? _addFood;

    /// <summary>The sheet for today; yesterday's is replaced, because it would log to yesterday.</summary>
    private FoodLogViewModel ReadyAddFood()
    {
        if (AddFood is { IsSelectedDateToday: true } ready) return ready;
        DropAddFood();
        var created = _createAddFood!();
        created.LogThroughPageAsync = LogFromSheetAsync;
        created.PropertyChanged += OnAddFoodChanged;
        AddFood = created;
        return created;
    }

    private void DropAddFood()
    {
        if (AddFood is not { } old) return;
        old.PropertyChanged -= OnAddFoodChanged;
        old.LogThroughPageAsync = null;
        old.CloseEditModal();
        AddFood = null;
    }

    private void ShowAddFood(bool isOpen)
    {
        // The sheet is open when the call returns; what still runs refreshes its recent foods and reports its own failure.
        if (isOpen) _ = ReadyAddFood().OpenAddFoodAsync(EntryMealType);
        else if (AddFood is { IsEditModalVisible: true } open) open.CloseEditModal();
    }

    private void OnAddFoodChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FoodLogViewModel.IsEditModalVisible) && AddFood is { IsEditModalVisible: false })
            CloseMealEntry();
    }

    /// <summary>Names the foods at once with Undo and saves them behind the note. When that fails, the note offers to try again.</summary>
    private async Task LogFromSheetAsync(FoodsFromSheet added)
    {
        var accountRevision = _accountRevision;
        var save = SaveFromSheetAsync(added);
        var note = ShowLoggedNote(added.Name, (float)added.Calories, save, () => UndoAddedFoodsAsync(added.Ids, added.Date));
        var isSaved = await save;
        if (accountRevision != _accountRevision || note.IsUndone) return;
        if (isSaved) await ReloadAfterQuickAddAsync(added.Date, accountRevision);
        else AddFailedLog(added, added.Name, () => LogFromSheetAsync(added));
    }

    private static async Task<bool> SaveFromSheetAsync(FoodsFromSheet added)
    {
        try
        {
            await added.SaveAsync();
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Nutrition] Saving from the add-food sheet failed ({ex.GetType().Name}).");
            return false;
        }
    }
}
