namespace MuscleCuties.UI.Services.Localization;

/// <summary>Hydration copy: water amounts, presets and reminder wording.</summary>
public static partial class UiTextCatalog
{
    /// <summary>Registers the hydration strings.</summary>
    static partial void RegisterHydrationStrings()
    {
        English["Nutrition_Hydration_EntryAmount"] = "{0:N0} ml";
        English["Nutrition_Hydration_ChipFormat"] = "+{0:N0} ml";
        English["Nutrition_Hydration_AddTitle"] = "Add water";
        English["Nutrition_Hydration_RemoveEntry"] = "Remove";
        English["Nutrition_Hydration_SaveNamed"] = "Save as a named amount";
        English["Nutrition_Hydration_Manage"] = "Saved amounts";
        English["Nutrition_Hydration_Preset"] = "{0} · {1:N0} ml";
        English["Nutrition_Hydration_RequestFailed"] = "Could not update your water log. Try again.";
        English["Nutrition_Hydration_LegacyTotalConflict"] = "An older app version changed this day’s water total. That total is preserved. Contact support for help editing individual entries.";
        English["Nutrition_Hydration_Conflict"] = "Your water log or preferences changed. Reload before making another change.";
        English["Nutrition_Hydration_InvalidAmount"] = "Enter a whole number of millilitres from 1 to 10,000.";
        English["Nutrition_Hydration_InvalidPreset"] = "Choose a short, unique name and check how many amounts are saved.";
        English["Nutrition_Hydration_InvalidReminder"] = "Choose distinct reminder times outside the quiet hours.";
        English["Nutrition_Hydration_ShowDetails"] = "Water details";
        English["Nutrition_Hydration_HideDetails"] = "Hide water details";
        English["Nutrition_Hydration_LoggedWater"] = "Water entries";
        English["Nutrition_Hydration_ChooseEntry"] = "Select a water entry";
        English["Nutrition_Hydration_Amount"] = "Amount in millilitres";
        English["Nutrition_Hydration_CorrectEntry"] = "Save corrected amount";
        English["Nutrition_Hydration_UndoEntry"] = "Undo this entry";
        English["Nutrition_Hydration_Presets"] = "Saved amounts";
        English["Nutrition_Hydration_ChoosePreset"] = "Select a saved amount";
        English["Nutrition_Hydration_LogPreset"] = "Log selected amount";
        English["Nutrition_Hydration_UseDefaults"] = "Use suggested amounts";
        English["Nutrition_Hydration_NewPreset"] = "Create another amount";
        English["Nutrition_Hydration_PresetName"] = "Name for this amount";
        English["Nutrition_Hydration_SavePreset"] = "Save named amount";
        English["Nutrition_Hydration_MovePresetUp"] = "Move up";
        English["Nutrition_Hydration_MovePresetDown"] = "Move down";
        English["Nutrition_Hydration_DeletePreset"] = "Delete saved amount";
        English["Nutrition_Hydration_ReminderPreferences"] = "Water reminder preferences";
        English["Nutrition_Hydration_ReminderDelivery"] = "Reminder times are saved to your account. Turn water reminders on under Profile, Privacy.";
        English["Nutrition_Hydration_UseReminderPreferences"] = "Set reminder times";
        English["Nutrition_Hydration_ReminderTimes"] = "Reminder times";
        English["Nutrition_Hydration_ReminderTime"] = "Water reminder time";
        English["Nutrition_Hydration_RemoveReminderTime"] = "Remove this time";
        English["Nutrition_Hydration_AddReminderTime"] = "Add a reminder time";
        English["Nutrition_Hydration_QuietStart"] = "Quiet hours start";
        English["Nutrition_Hydration_QuietEnd"] = "Quiet hours end";
        English["Nutrition_Hydration_SaveReminderPreferences"] = "Save reminder preferences";
        English["Nutrition_Hydration_ReminderPreferencesSaved"] = "Water reminder preferences saved.";
        English["Nutrition_Hydration_PresetsSaved"] = "Saved amounts updated.";
        English["Nutrition_Hydration_NoEntries"] = "No individual water entries for this date.";
        English["Nutrition_Hydration_NoSavedAmounts"] = "No saved amounts yet. Create one below.";
    }
}
