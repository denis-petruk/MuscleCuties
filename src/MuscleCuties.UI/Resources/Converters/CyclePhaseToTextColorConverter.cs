using Microsoft.Maui.Controls;
using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Resources.Converters;

/// <summary>Phase text colour, cached per phase and theme and cleared on a theme change.</summary>
public class CyclePhaseToTextColorConverter : IValueConverter
{
    // Cache colors per (phase, isDark, onPastel). 4 phases + 1 default × 2 themes × 2 tones = 20 entries max.
    private static readonly Dictionary<(CyclePhase?, bool, bool), Color> _cache = new();

    /// <summary>Registers the phase text colours the converter resolves.</summary>
    static CyclePhaseToTextColorConverter()
    {
        AppThemeResources.RegisterCacheClearer(_cache.Clear);
    }

    /// <summary>Text colour for the phase, or the neutral primary text colour when there is no phase.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var phase = value is CyclePhase p ? (CyclePhase?)p : null;

        // "onPastel" asks for the ink of a pale phase fill, which keeps the light phase tone in both
        // appearances because the fill itself has no dark variant.
        var onPastel = string.Equals(parameter as string, "onPastel", StringComparison.Ordinal);
        var key = (phase, AppThemeResources.IsDark, onPastel);

        if (_cache.TryGetValue(key, out var cached))
            return cached;
        var color = phase is { } known
            ? onPastel
                ? AppThemeResources.GetCyclePhasePastelTextColor(known)
                : AppThemeResources.GetCyclePhaseColor(known, textTone: true)
            : AppThemeResources.GetColor("TextPrimary", "TextPrimaryDark");

        _cache[key] = color;
        return color;
    }

    /// <summary>Not supported: a colour cannot become a phase.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotSupportedException(
            $"{nameof(CyclePhaseToTextColorConverter)} does not support reverse conversion.");
    }
}
