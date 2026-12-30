using MuscleCuties.Core.Domain.Nutrition;
// Barcode scanning and catalog lookup.
// Second half of NutritionViewModel; see its declaration for the full contract.

using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>Barcode entry for the food finder: the typed code and the camera scan, both resolving to a catalog food.</summary>
public partial class NutritionViewModel : IBarcodeEntry
{
    private readonly ILookupBarcodeUseCase? _barcodeUseCase;
    private readonly IBarcodeScannerHardwareService? _barcodeHardwareService;
    private BarcodeScanCoordinator? _barcodeScan;

    [ObservableProperty] private string _barcodeInputText = string.Empty;
    [ObservableProperty] private string _barcodeScanStatus = string.Empty;
    [ObservableProperty] private bool _isProcessingBarcode;

    /// <summary>True when the camera is switched off for the app; the panel then leads to Settings.</summary>
    [ObservableProperty] private bool _isCameraDenied;

    /// <summary>False on a device without a camera; only the digits are offered then.</summary>
    [ObservableProperty] private bool _hasCamera;

    /// <summary>True once the camera is out of the way and the digits are to be typed.</summary>
    [ObservableProperty] private bool _isTypingBarcode;

    // The code of the package the custom-food form is filled in for.
    private ScannedFoodDraft? _scannedDraft;

    /// <summary>The scan coordinator, created on first use so a page that never scans never touches the camera.</summary>
    private BarcodeScanCoordinator BarcodeScan =>
        _barcodeScan ??= new BarcodeScanCoordinator(_barcodeHardwareService);

    /// <summary>True when the scanner sheet is open.</summary>
    private bool IsBarcodeScannerOpen => IsBarcodeSourceVisible && IsMealEditorVisible;

    /// <summary>Starts the camera scan.</summary>
    [RelayCommand]
    private Task ScanBarcodeWithCameraAsync() => ScanAsync(explainsCamera: true);

    /// <summary>Reads one code. A camera that does not open says why only when she asked for it by name.</summary>
    private async Task ScanAsync(bool explainsCamera)
    {
        if (IsBusy || IsProcessingBarcode || !IsBarcodeScannerOpen)
            return;

        IsTypingBarcode = false;

        var accountRevision = _accountRevision;
        var scan = await BarcodeScan.ScanAsync(() => IsBarcodeScannerOpen);
        if (accountRevision != _accountRevision) return;
        IsCameraDenied = scan.IsCameraDenied;
        if (scan.BarcodeText is { } barcodeText)
        {
            BarcodeInputText = barcodeText;
            await LookupBarcodeInternalAsync(barcodeText, scan.Symbology, scan.Revision);
            return;
        }

        if (scan.StatusText is not { } statusText) return;
        if (scan.IsClosed)
        {
            SelectFoodSource(MealFoodSource.Search);
            return;
        }
        BarcodeScanStatus = scan.SaysWhy || (explainsCamera && !scan.WantsDigits) ? statusText : string.Empty;
        IsTypingBarcode = true;
    }

    /// <summary>Looks up the scanned barcode.</summary>
    [RelayCommand]
    private async Task LookupBarcodeAsync(string? barcodeString)
    {
        if (IsProcessingBarcode) return;
        var sessionRevision = BarcodeScan.NextRevision();
        await LookupBarcodeInternalAsync(barcodeString, BarcodeSymbology.Auto, sessionRevision);
    }

    /// <summary>Looks the barcode up and shows the food it finds.</summary>
    private async Task LookupBarcodeInternalAsync(
        string? barcodeString,
        BarcodeSymbology symbology,
        int expectedSessionRevision)
    {
        if (IsBusy || IsProcessingBarcode || !IsBarcodeScannerOpen)
            return;

        var accountRevision = _accountRevision;
        var attempt = await BarcodeScan.LookupAsync(
            _barcodeUseCase,
            barcodeString,
            BarcodeInputText,
            symbology,
            expectedSessionRevision,
            () => accountRevision == _accountRevision && IsBarcodeScannerOpen,
            NutritionPresentationMapper.FromCatalogItem,
            setProcessing: isProcessing => { if (accountRevision == _accountRevision) IsProcessingBarcode = isProcessing; },
            setStatus: statusText => { if (accountRevision == _accountRevision) BarcodeScanStatus = statusText; });

        if (accountRevision != _accountRevision) return;
        IsTypingBarcode = attempt.StaysWithDigits;
        if (attempt.Draft is { } draft)
        {
            ShowScannedForm(draft, attempt.StatusText ?? string.Empty);
            return;
        }

        if (attempt.Food is not { } food)
            return;

        FoodSearchResults = [];
        var item = CreateFoodSearchResultItem(food);
        item.Package = attempt.Package?.ToPersonalFood();
        SelectFoodResult(item);
        AddFoodMessage = UiTextCatalog.Format(
            BarcodeScanCoordinator.StatusFoundInCatalogFormatKey, food.Name,
            Math.Round(food.Calories!.Value * ServingGrams(food) / ReferenceGrams));
    }

    private const float ReferenceGrams = 100f;

    private static float ServingGrams(FoodCatalogItem food) =>
        FoodPortionMassRule.TryConvertMassToGrams(food.ServingSize ?? ReferenceGrams, food.ServingSizeUnit, out var grams)
            ? grams : ReferenceGrams;

    /// <summary>Opens the custom-food form for a package that cannot be looked up now; a valid code typed here is kept.</summary>
    [RelayCommand]
    private void EnterScannedFoodByHand()
    {
        if (IsBusy || !IsBarcodeScannerOpen) return;
        BarcodeScan.NextRevision();
        var barcode = MuscleCuties.Core.Domain.Nutrition.Barcode.Create(BarcodeInputText);
        ShowScannedForm(new ScannedFoodDraft(barcode.IsValid ? barcode.NormalizedValue : string.Empty, null), string.Empty);
    }

    /// <summary>Opens the custom-food form with the code kept and the known label values per 100 g filled in.</summary>
    private void ShowScannedForm(ScannedFoodDraft draft, string note)
    {
        SelectFoodSource(MealFoodSource.Custom);
        ClearCustomFoodForm();
        CustomFoodName = draft.Label?.Name ?? string.Empty;
        CustomFoodCompanySource = draft.Label?.Brand ?? string.Empty;
        CustomFoodCalories = Known(draft.Label?.Calories);
        CustomFoodProtein = Known(draft.Label?.Protein);
        CustomFoodCarbs = Known(draft.Label?.Carbs);
        CustomFoodFats = Known(draft.Label?.Fats);
        _scannedDraft = draft.Barcode.Length > 0 ? draft : null;
        AddFoodMessage = note;

        static string Known(float? value) => value is { } known ? DisplayFormat.Decimal2(known) : string.Empty;
    }
}
