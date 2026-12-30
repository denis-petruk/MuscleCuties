namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>Stands in for the app shell in workout view models; tests have no window to ask in.</summary>
internal sealed class Shell
{
    public static Shell? Current => null;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "Mirrors the MAUI instance member.")]
    public Task<string?> DisplayActionSheetAsync(string title, string cancel, string? destruction, params string[] buttons) =>
        Task.FromResult<string?>(cancel);
}
