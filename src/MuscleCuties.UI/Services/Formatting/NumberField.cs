namespace MuscleCuties.UI.Services.Formatting;

/// <summary>What typing does in a field with the number keyboard.</summary>
public static class NumberField
{
    /// <summary>True for a field that holds one amount: a tap selects it, so typing replaces it. A code is typed digit
    /// by digit and keeps what is already there.</summary>
    public static bool IsReplacedByTyping(bool hasNumberKeyboard, string? automationId) =>
        hasNumberKeyboard && automationId is not ("OtpEntry" or "RecoveryOtpEntry" or "FoodBarcodeEntry");
}
