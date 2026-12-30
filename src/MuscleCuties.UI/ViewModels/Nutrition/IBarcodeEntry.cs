using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MuscleCuties.UI.ViewModels.Nutrition;

/// <summary>What the one barcode form needs from the diary sheet or from the meal editor.</summary>
public interface IBarcodeEntry : INotifyPropertyChanged
{
    /// <summary>The typed or scanned digits.</summary>
    string BarcodeInputText { get; set; }
    /// <summary>What happened to the last code; empty while there is nothing to say.</summary>
    string BarcodeScanStatus { get; }
    /// <summary>True while a code is looked up.</summary>
    bool IsProcessingBarcode { get; }
    /// <summary>True when the device has a camera.</summary>
    bool HasCamera { get; }
    /// <summary>True when the camera is switched off for the app.</summary>
    bool IsCameraDenied { get; }
    /// <summary>True once the camera is out of the way and the digits are to be typed.</summary>
    bool IsTypingBarcode { get; }
    /// <summary>Opens the camera.</summary>
    IAsyncRelayCommand ScanBarcodeWithCameraCommand { get; }
    /// <summary>Looks up the typed digits.</summary>
    IAsyncRelayCommand<string?> LookupBarcodeCommand { get; }
    /// <summary>Opens the label form with the code kept.</summary>
    IRelayCommand EnterScannedFoodByHandCommand { get; }
}
