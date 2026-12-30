using System.ComponentModel;
using System.Diagnostics;
using MuscleCuties.UI.Controls.Shared;
using MuscleCuties.UI.Pages;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;

namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>The add and edit sheet of the diary and of Nutrition: food search with dictation, and the forms that can replace it.</summary>
public partial class FoodLogEntrySheet : AnimatedModalView
{
    private FoodLogViewModel? _viewModel;
    private CancellationTokenSource? _speechCapture;
    private CancellationTokenSource? _speechFinish;
    // Her yes to Apple's online recognition, until the app closes.
    private static bool _allowsOnlineSpeech;

    /// <summary>Initializes the sheet declared in its XAML.</summary>
    public FoodLogEntrySheet()
    {
        InitializeComponent();
    }

    /// <summary>Listens to spoken food names; the page provides it.</summary>
    public IFoodSearchDictation? Dictation { get; set; }

    /// <summary>Fits the sheet to the page's height.</summary>
    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        BottomSheetSizing.Apply(EditSheetSurface, height);
    }

    /// <summary>Follows the diary's view model.</summary>
    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (ReferenceEquals(_viewModel, BindingContext))
            return;
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = BindingContext as FoodLogViewModel;
        if (_viewModel is null)
            return;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        LoadVisibleForms();
    }

    /// <summary>Reacts to the sheet opening, closing or changing its form.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(FoodLogViewModel.IsEditModalVisible) or
            nameof(FoodLogViewModel.IsFastLoggingVisible) or
            nameof(FoodLogViewModel.IsRecipeBuilderVisible) or
            nameof(FoodLogViewModel.IsQuickAddCaloriesVisible) or
            nameof(FoodLogViewModel.IsBarcodeScannerVisible) or
            nameof(FoodLogViewModel.IsManualEditorVisible)))
            return;

        if (!IsVoiceSearchOpen)
            CancelVoice();
        // The flags change one by one; the form is read after the last of them.
        Dispatcher.Dispatch(ShowActiveSection);
    }

    /// <summary>Puts the form that replaced the food list at the top of the sheet, without the search keyboard.</summary>
    private void ShowActiveSection()
    {
        if (_viewModel is not { } viewModel)
            return;
        if (!viewModel.IsFastLoggingVisible)
            EditFoodSearchEntry.Unfocus();
        LoadVisibleForms();
        _ = EditModalScroll.ScrollToAsync(0, 0, false);
    }

    /// <summary>Builds a form the first time it is needed.</summary>
    private async void LoadVisibleForms()
    {
        if (_viewModel is not { IsEditModalVisible: true } viewModel)
            return;
        try
        {
            await RecipeBuilder.LoadIfNeededAsync(viewModel.IsRecipeBuilderVisible);
            await QuickCalories.LoadIfNeededAsync(viewModel.IsQuickAddCaloriesVisible);
            await BarcodeLookup.LoadIfNeededAsync(viewModel.IsBarcodeScannerVisible);
            await ManualEditor.LoadIfNeededAsync(viewModel.IsManualEditorVisible);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] A form could not be built ({ex.GetType().Name}).");
        }
    }

    private bool IsVoiceSearchOpen => _viewModel is { IsEditModalVisible: true, IsFastLoggingVisible: true };

    private async void OnFoodSearchVoiceTapped(object? sender, TappedEventArgs e)
    {
        if (_speechCapture is not null)
        {
            _speechFinish?.Cancel();
            return;
        }
        if (!IsVoiceSearchOpen || Dictation is not { } dictation || _viewModel is not { } viewModel || Window?.Page is not { } page)
            return;

        using var capture = new CancellationTokenSource();
        using var finish = new CancellationTokenSource();
        _speechCapture = capture;
        _speechFinish = finish;
        var initial = viewModel.FoodSearchQuery;
        ShowVoiceButtonState(isListening: true);
        ShowFoodSearchVoiceStatus("Nutrition_Voice_Listening");
        try
        {
            var result = await dictation.ListenAsync(_allowsOnlineSpeech, finish.Token, capture.Token);
            if (result.Outcome == FoodSearchDictationOutcome.NeedsOnlineConsent && !capture.IsCancellationRequested)
            {
                ShowFoodSearchVoiceStatus(null);
                _allowsOnlineSpeech = await page.DisplayAlertAsync(
                    UiTextCatalog.Get("Nutrition_Voice_OnlineTitle"),
                    UiTextCatalog.Get("Nutrition_Voice_OnlineBody"),
                    UiTextCatalog.Get("Nutrition_Voice_OnlineAccept"),
                    UiTextCatalog.Get("Nutrition_Voice_OnlineDecline"));
                if (!_allowsOnlineSpeech || capture.IsCancellationRequested || !IsVoiceSearchOpen)
                    return;
                ShowFoodSearchVoiceStatus("Nutrition_Voice_Listening");
                result = await dictation.ListenAsync(allowsOnline: true, finish.Token, capture.Token);
            }

            if (capture.IsCancellationRequested || !IsVoiceSearchOpen)
                return;

            if (result.DraftFor(initial, viewModel.FoodSearchQuery, IsVoiceSearchOpen) is { } draft)
            {
                ShowFoodSearchVoiceStatus(null);
                EditFoodSearchEntry.Unfocus();
                viewModel.ShowSpokenFoods(draft);
                return;
            }

            ShowFoodSearchVoiceStatus(result.Outcome switch
            {
                FoodSearchDictationOutcome.Denied => "Nutrition_Voice_Denied",
                FoodSearchDictationOutcome.Unavailable => "Nutrition_Voice_Unavailable",
                FoodSearchDictationOutcome.NoSpeech => "Nutrition_Voice_NoSpeech",
                _ => null
            });
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[FoodLog] Voice input failed ({ex.GetType().Name}).");
            ShowFoodSearchVoiceStatus("Nutrition_Voice_Unavailable");
        }
        finally
        {
            _speechFinish = null;
            _speechCapture = null;
            ShowVoiceButtonState(isListening: false);
        }
    }

    /// <summary>Tells by colour and by name whether the microphone listens, because the button has no text.</summary>
    private void ShowVoiceButtonState(bool isListening)
    {
        SemanticProperties.SetDescription(FoodSearchVoiceButton,
            UiTextCatalog.Get(isListening ? "Nutrition_Voice_Cancel" : "Nutrition_Voice_Start"));
        FoodSearchVoiceButton.SetDynamicResource(BackgroundColorProperty, isListening ? "AdaptiveEdge" : "Transparent");
    }

    /// <summary>Stops listening, for example when the page is left.</summary>
    public void CancelVoice()
    {
        _speechCapture?.Cancel();
        ShowFoodSearchVoiceStatus(null);
    }

    private void ShowFoodSearchVoiceStatus(string? key)
    {
        FoodSearchVoiceStatus.Text = key is null ? string.Empty : UiTextCatalog.Get(key);
        FoodSearchVoiceStatus.IsVisible = key is not null;
        if (key is not null)
            SemanticScreenReader.Default.Announce(FoodSearchVoiceStatus.Text);
    }
}
