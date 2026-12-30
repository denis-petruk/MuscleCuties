using System.Globalization;
using MuscleCuties.Core.Domain.Profile;

namespace MuscleCuties.UI.Services.Units;

/// <summary>
/// F06: the presentation seam for the saved measurement system. Conversions stay in Core
/// (<see cref="MeasurementUnits"/>); this type adds the localized unit label so a view model can
/// format a value without importing Core.Domain or hardcoding a unit symbol.
/// </summary>
public static class UnitsFormatter
{
    /// <summary>Whether a stored unit code is metric; each measure is chosen on its own. An unknown or
    /// missing code follows the fallback.</summary>
    public static bool IsMetric(string? unit, bool fallback) => unit?.Trim().ToLowerInvariant() switch
    {
        "kg" or "cm" or "km" => true,
        "lb" or "lbs" or "stone" or "in" or "mi" => false,
        _ => fallback
    };

    /// <summary>The weight in the unit system's unit.</summary>
    public static double ToDisplayWeight(double kilograms, bool useMetricSystem) =>
        MeasurementUnits.ToDisplayWeight(kilograms, useMetricSystem);

    /// <summary>The height in the unit system's unit.</summary>
    public static double ToDisplayHeight(double centimetres, bool useMetricSystem) =>
        MeasurementUnits.ToDisplayHeight(centimetres, useMetricSystem);

    /// <summary>The distance in the unit system's unit.</summary>
    public static double ToDisplayDistance(double kilometres, bool useMetricSystem) =>
        MeasurementUnits.ToDisplayDistance(kilometres, useMetricSystem);

    /// <summary>The weight in kilograms from the displayed value.</summary>
    public static double FromDisplayWeight(double value, bool useMetricSystem) =>
        MeasurementUnits.FromDisplayWeight(value, useMetricSystem);

    /// <summary>The height in centimetres from the displayed value.</summary>
    public static double FromDisplayHeight(double value, bool useMetricSystem) =>
        MeasurementUnits.FromDisplayHeight(value, useMetricSystem);

    /// <summary>The pace converted to seconds per mile.</summary>
    public static double SecondsPerKilometreToSecondsPerMile(double secondsPerKilometre) =>
        MeasurementUnits.SecondsPerKilometreToSecondsPerMile(secondsPerKilometre);

    /// <summary>Formats a weight in the chosen system with a fixed number of decimals and its localized unit.</summary>
    public static string FormatWeight(
        double kilograms,
        bool useMetricSystem,
        int decimalPlaces = 1,
        IFormatProvider? provider = null) =>
        $"{FormatNumber(ToDisplayWeight(kilograms, useMetricSystem), decimalPlaces, provider)} " +
        WeightUnitLabel(useMetricSystem);

    /// <summary>Formats a distance in the chosen system with a fixed number of decimals and its localized unit.</summary>
    public static string FormatDistance(
        double kilometres,
        bool useMetricSystem,
        int decimalPlaces = 1,
        IFormatProvider? provider = null) =>
        $"{FormatNumber(ToDisplayDistance(kilometres, useMetricSystem), decimalPlaces, provider)} " +
        DistanceUnitLabel(useMetricSystem);

    private static string FormatNumber(double value, int decimalPlaces, IFormatProvider? provider)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimalPlaces);
        var format = decimalPlaces == 0 ? "0" : "0." + new string('0', decimalPlaces);
        return value.ToString(format, provider ?? CultureInfo.CurrentCulture);
    }

    /// <summary>The weight unit's label.</summary>
    public static string WeightUnitLabel(bool useMetricSystem) =>
        UiTextCatalog.Get(useMetricSystem ? "Common_Unit_Kg" : "Common_Unit_Lb");

    /// <summary>The height unit's label.</summary>
    public static string HeightUnitLabel(bool useMetricSystem) =>
        UiTextCatalog.Get(useMetricSystem ? "Common_Unit_Cm" : "Common_Unit_In");

    /// <summary>The distance unit's label.</summary>
    public static string DistanceUnitLabel(bool useMetricSystem) =>
        UiTextCatalog.Get(useMetricSystem ? "Common_Unit_Km" : "Common_Unit_Mi");

    /// <summary>The pace unit's label.</summary>
    public static string PaceUnitLabel(bool useMetricSystem) => $"/{DistanceUnitLabel(useMetricSystem)}";
}
