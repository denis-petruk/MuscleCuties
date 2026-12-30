// Food source tabs and result paging.
// Second half of NutritionViewModel; see its declaration for the full contract.

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The food finder's three sources — catalog search, barcode and a custom food — and the tab state that shows</summary>
/// which one is active.</summary>
public partial class NutritionViewModel
{
    /// <summary>Shows the barcode food source.</summary>
    [RelayCommand]
    private async Task SelectBarcodeFoodSourceAsync()
    {
        SelectFoodSource(MealFoodSource.Barcode);
        if (!IsBarcodeScannerOpen) return;
        if (HasCamera) await ScanAsync(explainsCamera: false);
        else IsTypingBarcode = true;
    }

    /// <summary>Shows the custom food source.</summary>
    [RelayCommand]
    private void SelectCustomFoodSource() => SelectFoodSource(MealFoodSource.Custom);

    /// <summary>Switches source, stopping a barcode scan that belongs to the tab being left.</summary>
    private void SelectFoodSource(MealFoodSource source)
    {
        if (IsBusy)
            return;

        BarcodeScan.Cancel();
        IsCameraDenied = false;
        _scannedDraft = null;
        _editingIngredient = null;
        SelectedFoodResult = null;
        SelectedFoodSource = source;
        IsFoodFinderExpanded = true;
        IsCustomFoodPanelVisible = source == MealFoodSource.Custom;
        AddFoodMessage = string.Empty;
        IsTypingBarcode = false;

        if (source == MealFoodSource.Barcode)
        {
            BarcodeInputText = string.Empty;
            BarcodeScanStatus = string.Empty;
            HasCamera = BarcodeScan.HasCamera;
        }
        else
        {
            BarcodeScanStatus = string.Empty;
        }

        NotifyFoodFinderProperties();
    }

    /// <summary>Returns the finder to catalog search with no barcode left behind, used when the editor closes.</summary>
    private void ResetFoodSource()
    {
        BarcodeScan.Cancel();
        SelectedFoodSource = MealFoodSource.Search;
        IsTypingBarcode = false;
        BarcodeInputText = string.Empty;
        BarcodeScanStatus = string.Empty;
    }
}
