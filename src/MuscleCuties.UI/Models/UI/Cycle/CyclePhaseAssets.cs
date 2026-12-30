using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;
using FlowIntensity = MuscleCuties.UseCases.Features.Cycle.Contracts.FlowIntensityDto;
using SymptomType = MuscleCuties.UseCases.Features.Cycle.Contracts.SymptomTypeDto;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>File names for the four phase illustrations and their animations, and the phase to asset</summary>
/// mapping every cycle surface uses, so no screen spells an asset path itself.</summary>
public static class CyclePhaseAssets
{
    public const string Menstrual = "phase_menstrual.png";
    public const string Follicular = "phase_follicular.png";
    public const string Ovulatory = "phase_ovulatory.png";
    public const string Luteal = "phase_luteal.png";
    // No phase yet: a warm mascot instead of the follicular plant, so an empty cycle surface does
    // not borrow a phase's green and read as a fifth, unexplained phase colour.
    public const string Unknown = "mascot_photo_heart.png";
    public const string MenstrualAnimation = "Animations/Cycle/phase_menstrual_blood_drops.json";
    public const string FollicularAnimation = "Animations/Cycle/phase_follicular_plant.json";
    public const string OvulatoryAnimation = "Animations/Cycle/phase_ovulatory_sun.json";
    public const string LutealAnimation = "Animations/Cycle/phase_luteal_moon.json";

    /// <summary>The shared adaptive asset keys published as <c>AdaptiveAssetKey</c>.</summary>
    public const string NeutralAssetKey = "neutral";
    public const string RoseAssetKey = "rose";
    public const string SageAssetKey = "sage";
    public const string HoneyAssetKey = "honey";
    public const string PlumAssetKey = "plum";

    /// <summary>The shared adaptive asset key for a phase; unknown maps to neutral.</summary>
    public static string GetAssetKey(CyclePhase phase)
    {
        return phase switch
        {
            CyclePhase.Menstrual => RoseAssetKey,
            CyclePhase.Follicular => SageAssetKey,
            CyclePhase.Ovulatory => HoneyAssetKey,
            CyclePhase.Luteal => PlumAssetKey,
            _ => NeutralAssetKey
        };
    }

    /// <summary>The asset key for the visible context; hidden or unknown resolves to neutral artwork.</summary>
    public static string ResolveAssetKey(bool isVisible, CyclePhase phase)
    {
        return isVisible ? GetAssetKey(phase) : NeutralAssetKey;
    }

    /// <summary>The static illustration for a shared asset key; anything else is the neutral mascot.</summary>
    public static string GetIconSourceForKey(string? assetKey)
    {
        return assetKey switch
        {
            RoseAssetKey => Menstrual,
            SageAssetKey => Follicular,
            HoneyAssetKey => Ovulatory,
            PlumAssetKey => Luteal,
            _ => Unknown
        };
    }

    /// <summary>The static illustration for a phase. An unknown phase falls back to the neutral mascot</summary>
    /// art instead of rendering nothing or borrowing a phase's colour.</summary>
    public static string GetIconSource(CyclePhase phase)
    {
        return GetIconSourceForKey(GetAssetKey(phase));
    }

    /// <summary>The static illustration for the visible context; hidden or unknown uses neutral artwork.</summary>
    public static string GetVisibleIconSource(bool isVisible, CyclePhase phase)
    {
        return GetIconSourceForKey(ResolveAssetKey(isVisible, phase));
    }

    /// <summary>The artwork shown for a phase. The bundled animation files are metadata stubs, so
    /// every surface uses the still illustration until real Lottie artwork replaces them.</summary>
    public static string GetVisualSource(CyclePhase phase)
    {
        return GetIconSource(phase);
    }

    /// <summary>The artwork shown for the visible context; hidden or unknown uses neutral artwork.</summary>
    public static string GetVisibleVisualSource(bool isVisible, CyclePhase phase)
    {
        return GetVisibleIconSource(isVisible, phase);
    }

    /// <summary>No bundled Lottie artwork yet; the static illustration is the visual.</summary>
    public static bool UsesAnimatedVisual(CyclePhase phase)
    {
        return false;
    }
}
