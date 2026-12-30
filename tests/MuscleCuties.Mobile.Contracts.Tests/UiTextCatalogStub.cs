namespace MuscleCuties.UI.Services.Localization
{
    internal static class LocalizationService
    {
        public const string RussianLanguageCode = "ru";
        public static string ActiveLanguage => "en";
    }
    // The linked view model only needs localization when reporting a failure.
    internal static class UiTextCatalog
    {
        public static string Get(string key) => key switch
        {
            "Common_Unit_Kg" => "kg",
            "Common_Unit_Km" => "km",
            "Common_Unit_Lb" => "lb",
            "Common_Unit_Mi" => "mi",
            "Nutrition_Unit_GramsShort" => "g",
            _ => key
        };

        public static bool HasKey(string key) => key.StartsWith("Workout_", StringComparison.Ordinal);

        public static string Format(string key, params object[] args) => $"{key}:{string.Join(',', args)}";

        public static string FormatPlural(string baseKey, int count) => Format(baseKey, count);

        public static string TranslateRuntimeText(string text) => text switch
        {
            "Hack Squat" => "Гакк-присед",
            "Machine Hip Thrust" => "Ягодичный мост в тренажёре",
            _ => text
        };
    }
}

namespace MuscleCuties.UI.ViewModels.Workout
{
    internal static class MainThread
    {
        public static void BeginInvokeOnMainThread(Action action) => action();

        public static Task InvokeOnMainThreadAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}

namespace Microsoft.Maui.Devices
{
    public enum HapticFeedbackType { Click, LongPress }

    public interface IHapticFeedback
    {
        bool IsSupported { get; }
        void Perform(HapticFeedbackType type);
    }
}

namespace Microsoft.Maui.Graphics
{
    public sealed class Color;
}

namespace Microsoft.Maui.ApplicationModel
{
    internal static class MainThread
    {
        public static bool IsMainThread => true;

        public static void BeginInvokeOnMainThread(Action action) => action();

        public static Task InvokeOnMainThreadAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }

        public static Task<T> InvokeOnMainThreadAsync<T>(Func<T> func) => Task.FromResult(func());
    }
}

namespace MuscleCuties.UI.Resources.Styles
{
    internal enum AdaptivePhaseState { Neutral, Menstrual, Follicular, Ovulatory, Luteal }

    internal enum AdaptiveAppearance { Day, Dusk }

    internal readonly record struct AdaptiveThemeTokens(
        AdaptivePhaseState State,
        AdaptiveAppearance Appearance,
        Microsoft.Maui.Graphics.Color Action,
        Microsoft.Maui.Graphics.Color Canvas,
        Microsoft.Maui.Graphics.Color Surface,
        Microsoft.Maui.Graphics.Color Ink,
        Microsoft.Maui.Graphics.Color OnAction,
        Microsoft.Maui.Graphics.Color Edge,
        Microsoft.Maui.Graphics.Color Highlight,
        string AssetKey);

    internal static class AppThemeResources
    {
        public static T GetRequired<T>(string key) where T : new() => new();

        public static Microsoft.Maui.Graphics.Color GetColor(string key, Microsoft.Maui.Graphics.Color? fallback = null) =>
            fallback ?? new();

        public static double GetDouble(string key, double fallback = 0) => fallback;

        public static AdaptiveThemeTokens GetAdaptiveTokens(
            MuscleCuties.UseCases.Features.Cycle.Contracts.CyclePhaseDto phase, bool isDark) => default;

        public static AdaptiveThemeTokens GetAdaptiveTokens(AdaptiveAppearance appearance) => default;
    }
}

// The linked Train view model uses these native page types only for route names.
namespace MuscleCuties.UI.Pages.Profile { internal sealed class ProfileWorkoutPreferencesPage; }
namespace MuscleCuties.UI.Pages.Workout { internal sealed class WorkoutHistoryPage; }

namespace MuscleCuties.UI.ViewModels.Profile
{
    internal static class Clipboard
    {
        public static ClipboardStub Default { get; } = new();
    }

    internal sealed class ClipboardStub
    {
        public string Text { get; private set; } = string.Empty;

        public Task SetTextAsync(string text)
        {
            Text = text;
            return Task.CompletedTask;
        }
    }

    internal static class ProfileDiscardPrompt
    {
        public static bool Discard { get; set; } = true;

        public static Task<bool> ConfirmAsync() => Task.FromResult(Discard);
    }
}
