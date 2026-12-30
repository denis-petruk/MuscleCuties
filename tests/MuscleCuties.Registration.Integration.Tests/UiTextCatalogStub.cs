namespace MuscleCuties.UI.Services.Localization;

// The linked view model only needs localization when reporting a failure.
internal static class UiTextCatalog
{
    public static string Get(string key) => key;

    // DisplayFormat (linked for the injury date text) formats through these; the stub returns the key.
    public static string Format(string key, params object?[] args) => key;

    public static string FormatPlural(string baseKey, int count) => baseKey;
}
