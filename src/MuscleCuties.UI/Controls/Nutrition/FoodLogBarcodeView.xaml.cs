using System.ComponentModel;
using MuscleCuties.UI.ViewModels.Nutrition;

namespace MuscleCuties.UI.Controls.Nutrition;

/// <summary>The barcode digits of the add-food sheet and of the meal editor.</summary>
public partial class FoodLogBarcodeView : ContentView
{
    private IBarcodeEntry? _entry;

    /// <summary>Initializes the view declared in its XAML.</summary>
    public FoodLogBarcodeView()
    {
        InitializeComponent();
        Loaded += (_, _) => FollowTyping();
    }

    /// <summary>Follows the page that owns the form.</summary>
    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (ReferenceEquals(_entry, BindingContext)) return;
        if (_entry is not null) _entry.PropertyChanged -= OnEntryChanged;
        _entry = BindingContext as IBarcodeEntry;
        if (_entry is not null) _entry.PropertyChanged += OnEntryChanged;
        FollowTyping();
    }

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IBarcodeEntry.IsTypingBarcode)) FollowTyping();
    }

    /// <summary>The number keyboard opens by itself when the digits are asked for, and leaves with them.</summary>
    private void FollowTyping()
    {
        if (_entry is not { } entry || !IsLoaded) return;
        Dispatcher.Dispatch(() =>
        {
            if (entry.IsTypingBarcode) Digits.Focus();
            else Digits.Unfocus();
        });
    }

    /// <summary>Opens the camera, or the app's page in Settings when the camera is switched off for the app.</summary>
    private void OnTurnOnCameraClicked(object? sender, EventArgs e)
    {
        if (_entry is not { } entry) return;
        if (entry.IsCameraDenied) AppInfo.Current.ShowSettingsUI();
        else entry.ScanBarcodeWithCameraCommand.Execute(null);
    }
}
