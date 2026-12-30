namespace MuscleCuties.UI.Services.Nutrition;

/// <summary>Short, explicitly started speech capture. It has no access to diary writes.</summary>
public interface IFoodSearchDictation
{
    /// <summary>Listens to one phrase.</summary>
    /// <param name="allowsOnline">True only after she agreed that Apple's servers may hear the phrase; used when the phone
    /// does not know the language.</param>
    /// <param name="finish">Ends the phrase and keeps what was heard.</param>
    /// <param name="cancellationToken">Drops the phrase.</param>
    Task<FoodSearchDictationResult> ListenAsync(bool allowsOnline, CancellationToken finish, CancellationToken cancellationToken);
}

public enum FoodSearchDictationOutcome
{
    Recognized,
    Unavailable,
    Denied,
    NoSpeech,
    Canceled,
    /// <summary>The phone does not know the language; Apple's servers do, but only if she agrees.</summary>
    NeedsOnlineConsent
}

public readonly record struct FoodSearchDictationResult(FoodSearchDictationOutcome Outcome, string? Transcript = null)
{
    /// <summary>The heard phrase, only while the search that started the capture is unchanged.</summary>
    public string? DraftFor(string initialQuery, string currentQuery, bool isCurrent) =>
        Outcome == FoodSearchDictationOutcome.Recognized &&
        isCurrent && string.Equals(initialQuery, currentQuery, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(Transcript)
            ? Transcript.Trim()
            : null;
}
