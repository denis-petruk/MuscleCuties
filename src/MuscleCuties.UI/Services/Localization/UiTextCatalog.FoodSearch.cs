namespace MuscleCuties.UI.Services.Localization;

/// <summary>Texts of the food diary's search.</summary>
public static partial class UiTextCatalog
{
    /// <summary>Registers the food search strings.</summary>
    static partial void RegisterFoodSearchStrings()
    {
        English["Nutrition_FoodSearch_Placeholder"] = "Search foods";
        English["Nutrition_FoodSearch_NoMatchFormat"] = "No match for \"{0}\". Search more foods or add it manually.";
        English["Nutrition_FoodSearch_LoggedFormat"] = "You logged {0}";
        English["Nutrition_FoodSearch_Searching"] = "Looking for more foods…";
        English["Nutrition_FoodSearch_NothingMore"] = "No other foods found.";
        English["Nutrition_FoodSearch_Offline"] = "More foods need a connection. The foods above work offline.";
        English["Nutrition_FoodSearch_More"] = "Search more foods";
        English["Nutrition_FoodSearch_AddSelectedFormat"] = "Add selected ({0}), {1}";
        English["Nutrition_FoodSearch_TotalsA11yFormat"] = "{0}. Protein {1}, carbs {2}, fat {3}";
        English["Nutrition_FoodSearch_PickHint"] = "Opens the amount";
        English["Nutrition_FoodSearch_LogNowFormat"] = "Log {0} now";
        English["Nutrition_FoodSearch_AmountGrams"] = "Amount, g";
        English["Nutrition_FoodSearch_EditDetails"] = "Edit name and nutrients";
        English["Nutrition_LoggedNote_Format"] = "{0} · {1} kcal";
        English["Nutrition_LoggedNote_MealFormat"] = "{0} logged";
        English["Nutrition_FoodSearch_SelectSeveral"] = "Select several";
        English["Nutrition_LoggedNote_FoodFormat"] = "{0}, {1} {2}";
        English["Nutrition_LoggedNote_FoodsOneFormat"] = "{0} food";
        English["Nutrition_LoggedNote_FoodsFewFormat"] = "{0} foods";
        English["Nutrition_LoggedNote_FoodsManyFormat"] = "{0} foods";
        English["Nutrition_FoodLog_CaloriesSummaryFormat"] = "{0} / {1} kcal";
        English["Nutrition_FoodLog_ServingsFormat"] = "{0} serv";
        English["Nutrition_LoggedNote_FailedFormat"] = "Not added: {0}";
        English["Nutrition_LoggedNote_Dismiss"] = "Dismiss";
        English["Nutrition_LoggedNote_MealsOneFormat"] = "{0} meal";
        English["Nutrition_LoggedNote_MealsFewFormat"] = "{0} meals";
        English["Nutrition_LoggedNote_MealsManyFormat"] = "{0} meals";
        English["Nutrition_FoodLog_ProteinFormat"] = "{0} g protein";
        English["Nutrition_AddMeal_SaveFormat"] = "Add · {0} kcal";
        English["Nutrition_AddMeal_ServingUnit"] = "serv.";
        English["Nutrition_AddMeal_AmountA11yFormat"] = "Amount of {0}, {1}";
        English["Nutrition_AddMeal_LessA11yFormat"] = "Less {0}";
        English["Nutrition_AddMeal_MoreA11yFormat"] = "More {0}";
        English["Nutrition_AddMeal_RemoveA11yFormat"] = "Remove {0}";
        English["Nutrition_Source_OpenFoodFacts"] = "Open Food Facts";
        English["Nutrition_Barcode_SourceOpenFoodFacts"] = "Label data: Open Food Facts";
        English["Nutrition_Barcode_SourceOpenFoodFactsMl"] = "Label data: Open Food Facts. 1 ml counts as 1 g.";
        English["Nutrition_Barcode_StatusOutsideUnavailable"] = "Barcode {0} is not in our foods, and the product database did not answer. Try again, or enter the food by hand.";
        English["Nutrition_Barcode_EnterByHand"] = "Add without a barcode";
        English["Nutrition_Barcode_LabelTitle"] = "From the label";
        English["Nutrition_Barcode_LabelPer100"] = "Copy the values for 100 g. Next, tell us how much you ate.";
        English["Nutrition_Barcode_StatusNoCamera"] = "This device has no camera. Type the digits below.";
        English["Nutrition_AddFood_ByHand"] = "Add my own food";
        English["Nutrition_AddFood_More"] = "Other ways";
        English["Nutrition_AddFood_MoreHint"] = "Shows your own food, quick add and recipes";
        English["Nutrition_Barcode_CameraHint"] = "Point at the barcode";
        English["Nutrition_Barcode_Find"] = "Find food";
        English["Nutrition_Barcode_TurnOnCamera"] = "Turn on camera";
        English["Nutrition_Barcode_TypeDigits"] = "Type the digits";
        English["Nutrition_Barcode_Torch"] = "Light";
        English["Nutrition_Barcode_CloseCamera"] = "Close the camera";
        English["Nutrition_FoodSearch_AmountSourceFormat"] = "{0} · {1}";
        English["Nutrition_Voice_OnlineTitle"] = "Use Apple's online recognition?";
        English["Nutrition_Voice_OnlineBody"] = "Your phone cannot recognize this language offline. If you agree, Apple gets the recordings of your food phrases until you close the app. We do not keep them.";
        English["Nutrition_Voice_OnlineAccept"] = "Yes, use it";
        English["Nutrition_Voice_OnlineDecline"] = "No, I will type";
        English["Nutrition_Voice_YouSaidFormat"] = "You said \"{0}\"";
        English["Nutrition_Voice_CheckAmountFormat"] = "Check the amount: {0}.";
        English["Nutrition_Voice_NotFoundFormat"] = "Not found yet: {0}. Try another word or look for more foods.";
    }
}
