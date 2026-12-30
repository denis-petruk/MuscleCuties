using MuscleCuties.UI.ViewModels.Auth;

namespace MuscleCuties.UI.Pages.Auth;

/// <summary>
///     Email verification page that submits the one-time code issued at registration or recovery.
/// </summary>
public partial class OtpVerificationPage : ContentPage
{
    private readonly OtpVerificationViewModel _viewModel;
    private readonly Border[] _slots;

    /// <summary>Initializes the page and its view model.</summary>
    public OtpVerificationPage(OtpVerificationViewModel viewModel)
    {
        var started = Stopwatch.GetTimestamp();
        this.InitializeWithTiming(InitializeComponent);
        _viewModel = viewModel;
        _slots = [OtpSlot1, OtpSlot2, OtpSlot3, OtpSlot4, OtpSlot5, OtpSlot6];
        this.BindWithTiming(viewModel, started);
    }

    /// <summary>Starts the view model's work when the page appears.</summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(75), () =>
        {
            OtpEntry.Focus();
            // Focusing the hidden entry makes iOS scroll the page to keep it above the keyboard;
            // restore the top so the hero and title stay visible on entry.
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(700), () =>
            {
                if (OtpScroll.Handler is not null)
                    _ = OtpScroll.ScrollToAsync(0, 0, false);
            });
        });
    }

    /// <summary>Marks the box the next digit goes to while the code field has focus; the native caret is hidden.</summary>
    private void OnOtpFocusChanged(object? sender, FocusEventArgs e) => ShowActiveSlot(e.IsFocused);

    /// <summary>Moves the marked box and submits a complete code once; the button stays for a retry.</summary>
    private void OnOtpTextChanged(object? sender, TextChangedEventArgs e)
    {
        ShowActiveSlot(OtpEntry.IsFocused);
        // After this event the binding and the digit clean-up have settled.
        Dispatcher.Dispatch(() => _ = _viewModel.SubmitCompleteCodeAsync());
    }

    private void ShowActiveSlot(bool isFocused)
    {
        if (_slots is null)
            return;

        var active = isFocused ? Math.Min(_viewModel.OtpCode.Length, _slots.Length - 1) : -1;
        for (var index = 0; index < _slots.Length; index++)
        {
            _slots[index].SetDynamicResource(Border.StrokeProperty,
                index == active ? "AdaptiveAccent" : "AdaptiveInputEdge");
            _slots[index].StrokeThickness = index == active ? 2 : 1;
        }
    }

    /// <summary>Opens the system Mail app from the Open Mail row; the page stays put when the device has no handler.</summary>
    private async void OnOpenMailTapped(object? sender, TappedEventArgs e)
    {
        try
        {
            await Launcher.Default.OpenAsync(new Uri("message://"));
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[OtpVerificationPage] Open Mail failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Pauses the view model when the page goes away.</summary>
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _viewModel.Dispose();
    }
}
