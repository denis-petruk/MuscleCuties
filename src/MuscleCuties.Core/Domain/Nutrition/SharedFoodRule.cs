using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MuscleCuties.Core.Domain.Nutrition;

/// <summary>Decides whether a food someone typed may be shown to everyone. A refused food is still saved for its owner.</summary>
public static partial class SharedFoodRule
{
    public const int ReportsToHide = 3;

    /// <summary>The start of a shared food's key; the rest is a GUID that says nothing about who added it.</summary>
    public const string KeyPrefix = "shared:";

    public const string NumbersRefusal = "numbers";
    public const string TextRefusal = "text";
    public const string KnownBarcodeRefusal = "known_barcode";
    public const string LabelDataRefusal = "label_data";

    private static readonly string[] ShopEan8Prefixes = ["0", "2"];
    private static readonly string[] ShopEan13Prefixes = ["2", "02", "04"];
    private const int MaximumNameLength = 120;
    private const int MaximumBrandLength = 80;
    private const double MaximumCalories = 930;
    private const double MaximumMacroGrams = 105;
    private const double EnergyToleranceShare = 0.2;
    private const double EnergyToleranceCalories = 25;

    /// <summary>Why the food must stay private, or null when it may be shared. The values are per 100 g.</summary>
    public static string? Refusal(string name, string? brand, double calories, double protein, double carbs, double fats)
    {
        if (!IsPublicText(name, MaximumNameLength) || (brand is not null && !IsPublicText(brand, MaximumBrandLength)))
            return TextRefusal;

        var energy = protein * 4 + carbs * 4 + fats * 9;
        var tolerance = Math.Max(EnergyToleranceCalories, Math.Max(energy, calories) * EnergyToleranceShare);
        return calories <= MaximumCalories && protein + carbs + fats <= MaximumMacroGrams &&
               Math.Abs(calories - energy) <= tolerance
            ? null
            : NumbersRefusal;
    }

    /// <summary>
    ///     The number a product carries in every shop, or null. Free-form Code 128, bare six-digit codes and the ranges
    ///     shops number themselves can be a scale label or a membership card, so they never leave her own foods.
    /// </summary>
    public static long? PublicProductNumber(Barcode? barcode)
    {
        if (barcode is not { IsValid: true, Format: not (BarcodeFormat.Code128 or BarcodeFormat.Unknown) } ||
            barcode.RawValue.Length == Barcode.UpcECompressedLength)
            return null;
        var number = barcode.NormalizedValue;
        var shopRanges = number.Length == Barcode.Ean8Length ? ShopEan8Prefixes : ShopEan13Prefixes;
        return shopRanges.Any(prefix => number.StartsWith(prefix, StringComparison.Ordinal)) ||
               !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? null
            : value;
    }

    /// <summary>True for text without a link, an email, a phone number or invisible characters.</summary>
    private static bool IsPublicText(string text, int maximumLength)
    {
        if (text.Length > maximumLength || HiddenCharacter().IsMatch(text))
            return false;
        // Full-width letters and digits read the same to a person, so they are folded before the check.
        var folded = text.Normalize(NormalizationForm.FormKC);
        return folded.Any(char.IsLetter) && !Contact().IsMatch(folded);
    }

    [GeneratedRegex(@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenCharacter();

    /// <summary>A link, an at sign, a web address by its ending, or seven digits in a row with or without separators.</summary>
    [GeneratedRegex(
        @"://|@|\bwww\.|\bt\.me\b|[\p{L}\d-]\.(?:com|net|org|info|biz|ru|kz|by|ua|su|рф|қаз|ca|us|uk|eu|io|me|app|shop|store|online|site|link|ly)\b|\d(?:[\s().+/_\p{Pd}]*\d){6}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Contact();
}
