using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>What the person chose after the symptom notice.</summary>
internal enum SymptomStartChoice
{
    Start,
    Rest,
    NotNow
}

/// <summary>Asks once, before the start, whether to train or rest on a day with a logged symptom.</summary>
internal static class SymptomStartPrompt
{
    /// <summary>Without a shell there is nobody to ask, so the start goes on as the person requested.</summary>
    public static async Task<SymptomStartChoice> AskAsync()
    {
        if (Shell.Current is not { } shell) return SymptomStartChoice.Start;
        var start = UiTextCatalog.Get("Workout_SymptomPrompt_Start");
        var rest = UiTextCatalog.Get("Workout_SymptomPrompt_Rest");
        var selected = await shell.DisplayActionSheetAsync(UiTextCatalog.Get("Workout_SymptomPrompt_Title"),
            UiTextCatalog.Get("Workout_SymptomPrompt_NotNow"), null, start, rest);
        return selected == start ? SymptomStartChoice.Start
            : selected == rest ? SymptomStartChoice.Rest
            : SymptomStartChoice.NotNow;
    }
}
