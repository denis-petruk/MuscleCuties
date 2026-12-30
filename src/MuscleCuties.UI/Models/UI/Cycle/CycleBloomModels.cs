using CyclePhase = MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto;

namespace MuscleCuties.UI.Models.UI.Cycle;

/// <summary>One day dot around the B13 phase orbit: its cycle day, its phase and whether it is today.</summary>
public sealed record CycleOrbitDay(int Day, CyclePhase Phase, bool IsCurrent);

/// <summary>A day whose entry was just saved, or taken out. Every save is a new object, so the same day answers again.</summary>
public sealed class CycleDayAnswer(DateTime date, bool isRemoved = false)
{
    /// <summary>The day the entry belongs to.</summary>
    public DateTime Date { get; } = date.Date;
    /// <summary>True when the entry was removed.</summary>
    public bool IsRemoved { get; } = isRemoved;
}

/// <summary>One labelled phase in the B13 and B14 phase key. Colour never stands alone: the name and the day
/// window always accompany it.</summary>
public sealed class CyclePhaseKeyItem
{
    /// <summary>The phase this key entry describes.</summary>
    public CyclePhase Phase { get; init; }
    /// <summary>The localized phase name.</summary>
    public string Name { get; init; } = string.Empty;
    /// <summary>"Today" for the current phase, or the day window such as "Day 6–13"; empty when timing is unknown.</summary>
    public string Window { get; init; } = string.Empty;
    /// <summary>Highlights the phase today is in.</summary>
    public bool IsCurrent { get; init; }
    /// <summary>The bundled phase illustration for the key.</summary>
    public string IconSource { get; init; } = string.Empty;
    /// <summary>The localized VoiceOver text for the key entry.</summary>
    public string AccessibilityText { get; init; } = string.Empty;
}

/// <summary>One logged flow or symptom entry that stays listed on Cycle while phase details are hidden. It carries
/// no phase name, prediction or cycle day.</summary>
public sealed record CycleLoggedEntryItem(DateTime Date, string DateText, string DetailText)
{
    /// <summary>The localized VoiceOver text for the row.</summary>
    public string AccessibilityText => $"{DateText.TrimEnd('.')}. {DetailText}";
}

/// <summary>One completed cycle in the Past cycles sheet: when it started and how long it was.</summary>
public sealed record CycleHistoryRowItem(string StartText, string LengthText)
{
    /// <summary>The localized VoiceOver text for the row.</summary>
    public string AccessibilityText => $"{StartText}, {LengthText}";
}
