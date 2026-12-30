namespace MuscleCuties.UI.Services.Localization;

/// <summary>Texts of the food diary's search.</summary>
internal static partial class RussianUiText
{
    /// <summary>Registers the food search strings.</summary>
    static partial void RegisterFoodSearchStrings()
    {
        Values["Nutrition_FoodSearch_Placeholder"] = "Поиск продуктов";
        Values["Nutrition_FoodSearch_NoMatchFormat"] = "По запросу «{0}» ничего нет. Поищите в большой базе или добавьте вручную.";
        Values["Nutrition_FoodSearch_LoggedFormat"] = "Вы записывали: {0}";
        Values["Nutrition_FoodSearch_Searching"] = "Ищем другие продукты…";
        Values["Nutrition_FoodSearch_NothingMore"] = "Других продуктов не нашлось.";
        Values["Nutrition_FoodSearch_Offline"] = "Для поиска в большой базе нужен интернет. Продукты из списка доступны без него.";
        Values["Nutrition_FoodSearch_More"] = "Искать в большой базе";
        Values["Nutrition_FoodSearch_AddSelectedFormat"] = "Добавить выбранные ({0}), {1}";
        Values["Nutrition_FoodSearch_TotalsA11yFormat"] = "{0}. Белки {1}, углеводы {2}, жиры {3}";
        Values["Nutrition_FoodSearch_PickHint"] = "Открывает порцию";
        Values["Nutrition_FoodSearch_LogNowFormat"] = "Записать сразу: {0}";
        Values["Nutrition_FoodSearch_AmountGrams"] = "Количество, г";
        Values["Nutrition_FoodSearch_EditDetails"] = "Изменить название и состав";
        Values["Nutrition_LoggedNote_Format"] = "{0} · {1} ккал";
        Values["Nutrition_LoggedNote_MealFormat"] = "{0} записан";
        Values["Nutrition_FoodSearch_SelectSeveral"] = "Выбрать несколько";
        Values["Nutrition_LoggedNote_FoodFormat"] = "{0}, {1} {2}";
        Values["Nutrition_LoggedNote_FoodsOneFormat"] = "{0} продукт";
        Values["Nutrition_LoggedNote_FoodsFewFormat"] = "{0} продукта";
        Values["Nutrition_LoggedNote_FoodsManyFormat"] = "{0} продуктов";
        Values["Nutrition_FoodLog_CaloriesSummaryFormat"] = "{0} / {1} ккал";
        Values["Nutrition_FoodLog_ServingsFormat"] = "{0} порц.";
        Values["Nutrition_LoggedNote_FailedFormat"] = "Не добавлено: {0}";
        Values["Nutrition_LoggedNote_Dismiss"] = "Скрыть";
        Values["Nutrition_LoggedNote_MealsOneFormat"] = "{0} приём пищи";
        Values["Nutrition_LoggedNote_MealsFewFormat"] = "{0} приёма пищи";
        Values["Nutrition_LoggedNote_MealsManyFormat"] = "{0} приёмов пищи";
        Values["Nutrition_FoodLog_ProteinFormat"] = "{0} г белка";
        Values["Nutrition_AddMeal_SaveFormat"] = "Добавить · {0} ккал";
        Values["Nutrition_AddMeal_ServingUnit"] = "порц.";
        Values["Nutrition_AddMeal_AmountA11yFormat"] = "Количество: {0}, {1}";
        Values["Nutrition_AddMeal_LessA11yFormat"] = "Меньше: {0}";
        Values["Nutrition_AddMeal_MoreA11yFormat"] = "Больше: {0}";
        Values["Nutrition_AddMeal_RemoveA11yFormat"] = "Убрать: {0}";
        Values["Nutrition_Source_OpenFoodFacts"] = "Open Food Facts";
        Values["Nutrition_Barcode_SourceOpenFoodFacts"] = "Данные этикетки: Open Food Facts";
        Values["Nutrition_Barcode_SourceOpenFoodFactsMl"] = "Данные этикетки: Open Food Facts. 1 мл считаем за 1 г.";
        Values["Nutrition_Barcode_StatusOutsideUnavailable"] = "Штрихкода {0} нет среди наших продуктов, а база товаров не ответила. Попробуйте ещё раз или введите продукт вручную.";
        Values["Nutrition_Barcode_EnterByHand"] = "Добавить без штрихкода";
        Values["Nutrition_Barcode_LabelTitle"] = "Данные с этикетки";
        Values["Nutrition_Barcode_LabelPer100"] = "Перенесите значения на 100 г. Дальше укажете, сколько съели.";
        Values["Nutrition_Barcode_StatusNoCamera"] = "На этом устройстве нет камеры. Введите цифры ниже.";
        Values["Nutrition_AddFood_ByHand"] = "Добавить свой продукт";
        Values["Nutrition_AddFood_More"] = "Другие способы";
        Values["Nutrition_AddFood_MoreHint"] = "Показывает свой продукт, быстрое добавление и рецепты";
        Values["Nutrition_Barcode_CameraHint"] = "Наведите на штрихкод";
        Values["Nutrition_Barcode_Find"] = "Найти продукт";
        Values["Nutrition_Barcode_TurnOnCamera"] = "Включить камеру";
        Values["Nutrition_Barcode_TypeDigits"] = "Ввести цифры";
        Values["Nutrition_Barcode_Torch"] = "Фонарик";
        Values["Nutrition_Barcode_CloseCamera"] = "Закрыть камеру";
        Values["Nutrition_FoodSearch_AmountSourceFormat"] = "{0} · {1}";
        Values["Nutrition_Voice_OnlineTitle"] = "Распознать речь через Apple?";
        Values["Nutrition_Voice_OnlineBody"] = "Телефон не распознаёт этот язык без сети. Если вы согласны, записи ваших фраз о еде будет получать Apple, пока вы не закроете приложение. Мы их не храним.";
        Values["Nutrition_Voice_OnlineAccept"] = "Да, распознать";
        Values["Nutrition_Voice_OnlineDecline"] = "Нет, напишу текстом";
        Values["Nutrition_Voice_YouSaidFormat"] = "Вы сказали: «{0}»";
        Values["Nutrition_Voice_CheckAmountFormat"] = "Проверьте количество: {0}.";
        Values["Nutrition_Voice_NotFoundFormat"] = "Пока не нашли: {0}. Попробуйте другое слово или поищите ещё.";
    }
}
