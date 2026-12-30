using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.UI.ViewModels.Workout;

/// <summary>One planned training day shown before the first plan exists.</summary>
public sealed record FirstSetupDay(string Day, string Detail);

/// <summary>One checked change she can apply with a tap.</summary>
public sealed record FirstSetupOption(string Text, RollingSetupOptionDto Change);

/// <summary>The words for an account that has no plan yet: what to change, and what already works.</summary>
public static class FirstSetupCopy
{
    /// <summary>True when the first plan was refused, which is a setup step and not a rest day or a review.</summary>
    public static bool IsNeeded(RollingPlanResolutionResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return response.PlanId is null && !response.Retryable && !response.RequiresSafetyReview &&
            string.Equals(response.Outcome, RollingPlanResolutionOutcome.Unsolved, StringComparison.Ordinal) &&
            response.DiagnosticCode == RollingPlanDiagnosticCode.Unsolved;
    }

    /// <summary>True when there is nothing she can change: strength plans have no reviewed minimums yet.</summary>
    public static bool IsNotOpenYet(RollingPlanSetupDto? setup) => setup?.Need == RollingSetupNeed.NotOpenYet;

    public static string TitleKey(RollingPlanSetupDto? setup) => IsNotOpenYet(setup)
        ? "Workout_FirstSetup_NotOpenTitle" : "Workout_FirstSetup_Title";

    public static string BodyKey(RollingPlanSetupDto? setup) => setup?.Need switch
    {
        RollingSetupNeed.NotOpenYet => "Workout_FirstSetup_NotOpenBody",
        RollingSetupNeed.Equipment => "Workout_FirstSetup_EquipmentBody",
        RollingSetupNeed.Time => "Workout_FirstSetup_TimeBody",
        RollingSetupNeed.Choices => "Workout_FirstSetup_ChoicesBody",
        _ => "Workout_FirstSetup_Body"
    };

    public static string ActionKey(RollingPlanSetupDto? setup) => IsNotOpenYet(setup)
        ? "Workout_FirstSetup_NotOpenAction" : "Workout_FirstSetup_Action";

    public static IReadOnlyList<FirstSetupOption> Options(RollingPlanSetupDto? setup) =>
        setup?.Options.Select(option => new FirstSetupOption(OptionText(option, setup.SessionMinutes), option)).ToArray()
        ?? [];

    public static IReadOnlyList<FirstSetupDay> Days(RollingPlanSetupDto? setup) =>
        setup?.Weekdays.Select(day => new FirstSetupDay(DayName(day),
            UiTextCatalog.Format("Workout_FirstSetup_MinutesFormat", setup.SessionMinutes))).ToArray() ?? [];

    private static string OptionText(RollingSetupOptionDto option, int currentMinutes)
    {
        if (option.KeepsEquipment)
            return UiTextCatalog.Format("Workout_FirstSetup_LongerFormat", option.SessionMinutes);
        var text = UiTextCatalog.Get(option switch
        {
            { EquipmentLevel: "FullGym" } => "Workout_FirstSetup_OptionGym",
            { HasBands: true, HasConfirmedBandAnchor: true } => "Workout_FirstSetup_OptionBand",
            _ => "Workout_FirstSetup_OptionDumbbells"
        });
        return option.SessionMinutes == currentMinutes
            ? text
            : UiTextCatalog.Format("Workout_FirstSetup_OptionLongerFormat", text, option.SessionMinutes);
    }

    private static string DayName(DayOfWeek day)
    {
        var name = CultureInfo.CurrentCulture.DateTimeFormat.GetDayName(day);
        return name.Length == 0 ? name : char.ToUpper(name[0], CultureInfo.CurrentCulture) + name[1..];
    }
}
