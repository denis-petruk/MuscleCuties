using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using BarcodeModel = MuscleCuties.Core.Domain.Nutrition.Barcode;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>The barcode step of the add-food sheet: camera or typed digits, then the found food's amount, or the form with
/// the code kept when the package is new. No answer leaves her without a next step.</summary>
public partial class FoodLogViewModel : IBarcodeEntry
{
    private const float ReferenceGrams = 100f;

    private BarcodeScanCoordinator? _barcodeScan;
    // The package behind the open form; its label is what she confirmed, always per 100 g.
    private ScannedFoodDraft? _package;
    private string? _eatenGramsText;

    /// <summary>True while she fills in a label per 100 g. How much she ate is asked next.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMealPicker), nameof(EditModalTitle), nameof(SaveActionText))]
    private bool _isLabelForm;

    /// <summary>The meal is asked with the amount, not with the label.</summary>
    public bool ShowsMealPicker => !IsMealContextLocked && !IsLabelForm;
    /// <summary>A label leads on to the amount; everything else is saved.</summary>
    public string SaveActionText => UiTextCatalog.Get(IsLabelForm ? "Common_Continue" : "Common_Save");

    [ObservableProperty] private string _barcodeInputText = string.Empty;
    [ObservableProperty] private string _barcodeScanStatus = string.Empty;
    [ObservableProperty] private bool _isProcessingBarcode;

    /// <summary>True when the camera is switched off for the app; the panel then leads to Settings.</summary>
    [ObservableProperty] private bool _isCameraDenied;

    /// <summary>False on a device without a camera; the panel then offers only the digits.</summary>
    [ObservableProperty] private bool _hasCamera = true;

    /// <summary>True once the camera is out of the way and the digits are to be typed.</summary>
    [ObservableProperty] private bool _isTypingBarcode;

    /// <summary>However the digits are left, their keyboard goes with them and does not come back with the page.</summary>
    partial void OnIsBarcodeScannerVisibleChanged(bool value)
    {
        if (!value) IsTypingBarcode = false;
    }

    /// <summary>Why the form is open after a scan, shown above its fields.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScannedFoodNote))]
    private string _scannedFoodNote = string.Empty;

    /// <summary>Who the shown label values come from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScannedFoodSource))]
    private string _scannedFoodSourceText = string.Empty;

    /// <summary>True when the form explains the scan.</summary>
    public bool HasScannedFoodNote => ScannedFoodNote.Length > 0;
    /// <summary>True when the label values have a source to name.</summary>
    public bool HasScannedFoodSource => ScannedFoodSourceText.Length > 0;

    /// <summary>The scan coordinator, created on first use so the diary never touches the camera unless asked to.</summary>
    private BarcodeScanCoordinator BarcodeScan =>
        _barcodeScan ??= new BarcodeScanCoordinator(_barcodeHardwareService);

    /// <summary>True when the scanner sheet is open.</summary>
    private bool IsBarcodeScannerOpen => IsBarcodeScannerVisible && IsEditModalVisible;

    /// <summary>Opens the camera at once. Without one, or when she prefers it, the digits are typed.</summary>
    [RelayCommand]
    public async Task OpenBarcodeScannerAsync()
    {
        if (IsWriting) return;
        BarcodeScan.Cancel();
        BarcodeScan.NextRevision();
        BarcodeInputText = string.Empty;
        HasCamera = BarcodeScan.HasCamera;
        BarcodeScanStatus = string.Empty;
        IsCameraDenied = IsTypingBarcode = false;
        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
        IsBarcodeScannerVisible = true;
        CancelFoodSearch();

        if (HasCamera) await ScanAsync(explainsCamera: false);
        else IsTypingBarcode = true;
    }

    /// <summary>Starts the camera scan.</summary>
    [RelayCommand]
    public Task ScanBarcodeWithCameraAsync() => ScanAsync(explainsCamera: true);

    /// <summary>Reads one code. A camera that does not open says why only when she asked for it by name.</summary>
    private async Task ScanAsync(bool explainsCamera)
    {
        if (IsWriting || IsProcessingBarcode || !IsBarcodeScannerVisible) return;

        IsTypingBarcode = false;
        var scan = await BarcodeScan.ScanAsync(() => IsBarcodeScannerOpen);
        if (scan.BarcodeText is { } barcodeText)
        {
            IsCameraDenied = false;
            BarcodeInputText = barcodeText;
            await LookupBarcodeInternalAsync(barcodeText, scan.Symbology, scan.Revision);
            return;
        }

        if (scan.StatusText is not { } statusText) return;
        if (scan.IsClosed)
        {
            CloseBarcodeScanner();
            return;
        }
        IsCameraDenied = scan.IsCameraDenied;
        BarcodeScanStatus = scan.SaysWhy || (explainsCamera && !scan.WantsDigits) ? statusText : string.Empty;
        IsTypingBarcode = true;
    }

    /// <summary>Returns to the foods after the camera was closed.</summary>
    private void CloseBarcodeScanner()
    {
        if (IsWriting) return;
        BarcodeScan.Cancel();
        BarcodeScan.NextRevision();
        IsBarcodeScannerVisible = false;
        IsFastLoggingVisible = true;
        BarcodeScanStatus = string.Empty;
    }

    /// <summary>Looks up the given or last scanned barcode.</summary>
    [RelayCommand]
    public async Task LookupBarcodeAsync(string? barcodeString = null)
    {
        if (IsProcessingBarcode) return;
        var sessionRevision = BarcodeScan.NextRevision();
        await LookupBarcodeInternalAsync(barcodeString, BarcodeSymbology.Auto, sessionRevision);
    }

    /// <summary>Opens the form for a package that cannot be looked up now; a valid code typed here is kept with the food.</summary>
    [RelayCommand]
    private void EnterScannedFoodByHand()
    {
        if (IsWriting || !IsBarcodeScannerVisible) return;
        BarcodeScan.Cancel();
        BarcodeScan.NextRevision();
        var barcode = BarcodeModel.Create(BarcodeInputText);
        ShowScannedForm(new ScannedFoodDraft(barcode.IsValid ? barcode.NormalizedValue : string.Empty, null), string.Empty);
    }

    /// <summary>Looks the barcode up and shows the food it finds.</summary>
    private async Task LookupBarcodeInternalAsync(
        string? barcodeString,
        BarcodeSymbology symbology,
        int expectedSessionRevision)
    {
        if (IsWriting || IsProcessingBarcode || _barcodeUseCase is null) return;

        var attempt = await BarcodeScan.LookupAsync(
            _barcodeUseCase,
            barcodeString,
            BarcodeInputText,
            symbology,
            expectedSessionRevision,
            () => IsBarcodeScannerOpen,
            NutritionPresentationMapper.FromCatalogItem,
            setProcessing: isProcessing => IsProcessingBarcode = isProcessing,
            setStatus: statusText => BarcodeScanStatus = statusText);

        IsTypingBarcode = attempt.StaysWithDigits;
        if (attempt.Draft is { } draft)
            ShowScannedForm(draft, attempt.StatusText ?? string.Empty);
        else if (attempt.Food is { } food)
            ShowScannedFood(food, attempt.Package);
    }

    /// <summary>Shows the amount of a found food, starting with one serving. Its label is per 100 g, so the totals follow
    /// the amount.</summary>
    private void ShowScannedFood(FoodCatalogItem food, ScannedFoodDraft? package)
    {
        StopPortionScaling();
        LinkCatalogFood(null, null);
        _package = package;
        _quickDraft = null;
        SetIngredients([]);
        EditingItemName = food.Name;
        ResetToReferenceAmount();
        LoadPlainNutrition(Math.Max(0.0, food.Calories!.Value), Math.Max(0.0, food.Protein!.Value),
            Math.Max(0.0, food.Carbs!.Value), Math.Max(0.0, food.Fats!.Value));
        StartPortionScaling(showPortionEditor: true);
        if (FoodPortionMassRule.TryConvertMassToGrams(food.ServingSize ?? ReferenceGrams, food.ServingSizeUnit, out var serving))
            PortionGramsText = DisplayFormat.Decimal2(serving);
        EditingFoodPicture = FoodTileArt.ForProduct(null, food.Name, food.Category);
        ScannedFoodSourceText = SourceTextFor(
            food.SourceSummary == FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, package?.Label?.IsSoldInMillilitres == true);

        ShowFoodForm();
    }

    /// <summary>Opens the label form with the code kept and the known values filled in; the rest stays empty.</summary>
    private void ShowScannedForm(ScannedFoodDraft draft, string note)
    {
        LinkCatalogFood(null, null);
        _package = draft;
        _quickDraft = null;
        SetIngredients([]);
        ShowLabelForm();
        ScannedFoodNote = note;
        ScannedFoodSourceText = SourceTextFor(draft.IsOpenFoodFacts, draft.Label?.IsSoldInMillilitres == true);
        ShowFoodForm();
    }

    /// <summary>Shows the package's label. Every number in this form is for 100 g.</summary>
    private void ShowLabelForm()
    {
        StopPortionScaling();
        var label = _package?.Label;
        EditingItemName = label?.Name ?? label?.Brand ?? string.Empty;
        ResetToReferenceAmount();
        ClearPlainNutrition();
        PlainCaloriesText = Known(label?.Calories);
        PlainProteinText = Known(label?.Protein);
        PlainCarbsText = Known(label?.Carbs);
        PlainFatText = Known(label?.Fats);
        IsLabelForm = true;

        static string Known(float? value) => value is { } known ? DisplayFormat.Decimal2(known) : string.Empty;
    }

    /// <summary>Keeps the label as she confirmed it and asks how much of it she ate.</summary>
    private void ContinueToAmount()
    {
        if (_package is not { } package) return;
        var label = (package.Label ?? new PackagedFoodLabel(null, null)) with
        {
            Name = EditingItemName.Trim(),
            Calories = Typed(PlainCaloriesText),
            Protein = Typed(PlainProteinText),
            Carbs = Typed(PlainCarbsText),
            Fats = Typed(PlainFatText)
        };
        _package = package with { Label = label };
        IsLabelForm = false;
        ScannedFoodNote = string.Empty;
        ResetToReferenceAmount();
        LoadPlainNutrition(label.Calories ?? 0, label.Protein ?? 0, label.Carbs ?? 0, label.Fats ?? 0);
        StartPortionScaling(showPortionEditor: true);
        PortionGramsText = _eatenGramsText ?? DisplayFormat.Decimal2(label.ServingGrams ?? ReferenceGrams);
        EditingFoodPicture = FoodTileArt.ForExternalFood(EditingItemName);

        static float? Typed(string text) => TryReadNutrient(text, out var value) ? (float)value : null;
    }

    private void ResetToReferenceAmount()
    {
        EditingServingSize = ReferenceGrams;
        EditingServingUnit = GramsUnit;
        EditingServingsCount = DefaultQuickAddServingsCount;
    }

    private void ShowFoodForm()
    {
        BarcodeScanStatus = string.Empty;
        IsBarcodeScannerVisible = false;
        IsFastLoggingVisible = false;
        IsQuickAddCaloriesVisible = false;
    }

    private static string SourceTextFor(bool isOpenFoodFacts, bool isSoldInMillilitres) =>
        !isOpenFoodFacts ? string.Empty
        : UiTextCatalog.Get(isSoldInMillilitres ? "Nutrition_Barcode_SourceOpenFoodFactsMl" : "Nutrition_Barcode_SourceOpenFoodFacts");

    /// <summary>Forgets the scan when the editor turns to another food.</summary>
    private void ClearScannedFood()
    {
        _package = null;
        _eatenGramsText = null;
        IsLabelForm = false;
        ScannedFoodNote = string.Empty;
        ScannedFoodSourceText = string.Empty;
    }

    /// <summary>Keeps the package's food after it is in the diary. Without it only the next scan asks for the label again.</summary>
    private async Task RememberScannedFoodAsync(CreateCustomFoodRequest food)
    {
        try
        {
            await _overviewUseCase!.CreateCustomFoodAsync(food);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] The scanned food was not kept ({ex.GetType().Name}).");
        }
    }
}
