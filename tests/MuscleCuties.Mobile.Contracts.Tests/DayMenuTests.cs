using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.UI.Models.UI.Nutrition;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using Xunit;
using MealType = MuscleCuties.Core.Models.Enums.Nutrition.MealType;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Today's menu on the Nutrition page: its states, its honest line, the dish sheet and what Add meal offers.</summary>
public sealed class DayMenuTests
{
    private static readonly Guid AccountId = Guid.Parse("5d1f5a57-6f0e-4b43-9a55-0c5f6b2b8d10");

    [Fact]
    public async Task TheMenuListsFourDishesWithTimeCaloriesProteinAndSide()
    {
        using var vm = await LoadedAsync(new Server());

        Assert.True(vm.HasDayMenu);
        // The next open meal leads the menu; the four slots are all there, each once.
        Assert.Equal([MealType.Breakfast, MealType.Lunch, MealType.Dinner, MealType.Snack],
            vm.DayMenuRows.Select(row => row.MealType).OrderBy(slot => slot));
        Assert.Equal(vm.NextPlannedMeal!.MealType, vm.DayMenuRows[0].MealType);
        Assert.All(vm.DayMenuRows, row =>
        {
            Assert.True(row.CanLog);
            Assert.Contains("600", row.DetailText);
            Assert.Contains("35", row.DetailText);
            Assert.Contains("25", row.DetailText);
            Assert.Contains("Skyr with berries", row.SideText);
        });
        Assert.False(vm.ShowNoMealsCard);
        Assert.False(vm.ShowMealsTitle);
        Assert.Contains("2,400,2,410", vm.DayMenuTruthText);
        Assert.Contains("Nutrition_DayMenu_FloorMet", vm.DayMenuTruthText);
    }

    [Fact]
    public async Task ALoggedDishIsDoneInTheSameListAndCanBeTakenOut()
    {
        using var vm = await LoadedAsync(new Server());

        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));
        await WaitUntilAsync(() => Row(vm, MealType.Lunch).CanUndo);
        await Task.Delay(600);

        Assert.Equal(4, vm.DayMenuRows.Count);
        Assert.Equal(3, vm.DayMenuRows.Count(row => row.CanLog));
        Assert.Empty(vm.MealsOutsideMenu);
        Assert.Contains("2,400,2,410", vm.DayMenuTruthText);

        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));
        await WaitUntilAsync(() => Row(vm, MealType.Lunch).CanLog);
        Assert.Equal(4, vm.DayMenuRows.Count(row => row.CanLog));
    }

    [Fact]
    public async Task AMealFromTheDiaryTakesTheSlotAndTheLineCountsWhatWasEaten()
    {
        var server = new Server { Eaten = ("Lunch", "Pizza slice", 900f) };
        using var vm = await LoadedAsync(server);

        var lunch = Assert.Single(vm.DayMenuRows, row => row.MealType == MealType.Lunch);
        Assert.True(lunch.IsDone);
        Assert.Equal("Pizza slice", lunch.Title);
        Assert.False(lunch.CanUndo);
        // 900 eaten and three open dishes of 600; iron is 0 eaten plus three times 5 of 18.
        Assert.Contains("2,700,2,410", vm.DayMenuTruthText);
        Assert.Contains("Nutrition_DayMenu_LowestFormat:Iron,83", vm.DayMenuTruthText);
    }

    [Fact]
    public async Task ASmallExtraStandsAfterThePlannedMealsAsAlsoEaten()
    {
        using var vm = await LoadedAsync(new Server { Eaten = ("Breakfast", "Chicken breast", 120f), IsExtra = true });

        // The open planned meals lead the menu; the eaten extra stands at the bottom.
        Assert.Equal(5, vm.DayMenuRows.Count);
        Assert.Equal(4, vm.DayMenuRows.TakeWhile(row => row.CanLog).Count());
        Assert.True(vm.DayMenuRows[^1].IsDone);
        Assert.Equal("Chicken breast", vm.DayMenuRows[^1].Title);
        Assert.Equal("Nutrition_DayMenu_AlsoEaten", vm.DayMenuRows[^1].MealTypeLabel);
        Assert.StartsWith("Nutrition_DayMenu_AlsoEaten", vm.DayMenuRows[^1].AccessibilityText);
        Assert.NotEqual("Nutrition_DayMenu_AlsoEaten", vm.DayMenuRows[0].MealTypeLabel);
    }

    [Fact]
    public async Task AShortfallNamesTheLowestNutrientAndItsShare()
    {
        using var vm = await LoadedAsync(new Server { Iron = 13f });

        Assert.Contains("Nutrition_DayMenu_LowestFormat:Iron,72", vm.DayMenuTruthText);
        Assert.DoesNotContain("FloorMet", vm.DayMenuTruthText);
    }

    [Fact]
    public async Task ANutrientWithoutDataCountsAsZeroAndIsNeverReportedAsReached()
    {
        // The dishes add up to 1 of 15 mcg; what the food data lacks adds nothing.
        using var vm = await LoadedAsync(new Server { Unknown = ["Vitamin D"] });

        Assert.Contains("Nutrition_DayMenu_LowestFormat:Vitamin D,6", vm.DayMenuTruthText);
        Assert.DoesNotContain("FloorMet", vm.DayMenuTruthText);
        Assert.Equal("Nutrition_DayPlan_NoDataUnnamedFormat:Vitamin D", vm.DayPlanUnknownNote);
    }

    [Fact]
    public void TheWholeDayNoteNamesTheFoodAndOnlyWhatItLacks()
    {
        var foods = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.EmbeddedFoods;
        const int vitaminD = (int)MuscleCuties.Core.Models.Nutrition.Planning.PlanNutrient.VitaminD;
        const int iron = (int)MuscleCuties.Core.Models.Nutrition.Planning.PlanNutrient.Iron;
        var without = foods.First(food => food.Per100g[vitaminD] is null && food.Per100g[iron] is not null);
        var complete = foods.First(food => food.Per100g[vitaminD] is not null && food.Per100g[iron] is not null);

        Assert.Equal($"Nutrition_DayPlan_NoDataFormat:{PlanFoodLookup.KitchenName(without)},Vitamin D",
            DayPlanDataNote.Describe([Dish(without.Name, complete.Name)], ["Vitamin D", "Iron"]));
    }

    [Fact]
    public async Task TheDaySheetAddsUpToTheSameNumbersAsThePage()
    {
        using var vm = await LoadedAsync(new Server { Iron = 16.4f });
        vm.StartDayPlanCommand.Execute(null);

        Assert.True(vm.IsDaySheetVisible);
        Assert.StartsWith(vm.DayMenuTotalText, vm.DayMenuTruthText);
        Assert.Contains("2,400,2,410", vm.DayMenuTotalText);
        // The weakest nutrient leads the list with the percent that the page names.
        Assert.Equal(["Iron", "Vitamin D"], vm.DayNutrientRows.Select(row => row.Name));
        Assert.EndsWith(":91", vm.DayNutrientRows[0].ValueText);
        Assert.Contains("Nutrition_DayMenu_LowestFormat:Iron,91", vm.DayMenuTruthText);
        Assert.All(vm.DayNutrientRows, row => Assert.Equal(0f, row.EatenShare));
        // Nothing is eaten yet, so every bar has one shade and needs no legend.
        Assert.False(vm.ShowsDayLegend);

        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));
        await WaitUntilAsync(() => Row(vm, MealType.Lunch).CanUndo);

        // Logging a planned dish moves its 5 of 18 mg from planned to eaten; the day stays the same.
        Assert.Contains("2,400,2,410", vm.DayMenuTotalText);
        Assert.EndsWith(":91", vm.DayNutrientRows[0].ValueText);
        Assert.True(vm.DayNutrientRows[0].EatenShare > 0f);
        Assert.True(vm.ShowsDayLegend);
        Assert.Equal(16.4f / 18f, vm.DayNutrientRows[0].EatenShare + vm.DayNutrientRows[0].PlannedShare, 0.001f);
        vm.CloseDaySheetCommand.Execute(null);
        Assert.False(vm.IsDaySheetVisible);
    }

    [Fact]
    public async Task ANewMenuReplacesOpenDishesAndLeavesTheEatenOne()
    {
        using var vm = await LoadedAsync(new Server());
        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Breakfast));
        await WaitUntilAsync(() => Row(vm, MealType.Breakfast).CanUndo);
        var before = vm.DayPlanMeals.ToDictionary(item => item.MealType, item => item.Suggestion!.RecipeId);
        Assert.False(vm.CanChooseBreakfast);
        Assert.True(vm.CanMakeNewMenu);

        vm.MakeNewMenuCommand.Execute(null);

        await WaitUntilAsync(() => vm.CanMakeNewMenu && vm.DayPlanMeals.All(item =>
            item.MealType == MealType.Breakfast || item.Suggestion!.RecipeId != before[item.MealType]));
        var breakfast = vm.DayPlanMeals.Single(item => item.MealType == MealType.Breakfast);
        Assert.True(breakfast.IsAlreadyLogged);
        Assert.Equal(before[MealType.Breakfast], breakfast.Suggestion!.RecipeId);
    }

    [Fact]
    public void ALoggedDishOrFoodSpeaksTheAppLanguageAndOwnWordsStay()
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        var dish = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded.Recipes.First(recipe => recipe.Name.Contains(" and ", StringComparison.Ordinal));
        var food = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.EmbeddedFoods.First(item => item.Slug == "chicken_breast_raw");
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");
            Assert.Equal(dish.NameRu, LoggedMealName.Display(dish.Name));
            Assert.StartsWith("Сырая куриная грудка, ", LoggedMealName.Display(food.Name + ", 100 g"));
            Assert.StartsWith("Сырая куриная грудка", LoggedMealName.Display("Grandma's special", food.SeedCode));
            Assert.Equal("Mac and cheese by mum", LoggedMealName.Display("Mac and cheese by mum"));
            var recent = new QuickFoodItemUiModel(new QuickFood("Roast chicken breast", 100, "g", 1, 165, 31, 0, 4, "100 g"));
            Assert.Equal("Запечённая куриная грудка", recent.DisplayName);

            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-CA");
            Assert.Equal(dish.Name, LoggedMealName.Display(dish.NameRu));
            Assert.Equal("Борщ и пампушки", LoggedMealName.Display("Борщ и пампушки"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    [Fact]
    public void EveryCatalogDishInTheDiaryHasAPictureOfItsIngredientWhenOneIsDrawn()
    {
        Assert.NotEmpty(LoggedMealName.PictureSeedCodes("Paprika seitan goulash with potatoes and peppers"));
        Assert.Empty(LoggedMealName.PictureSeedCodes("Mac and cheese by mum"));
        Assert.Equal(FoodTileArt.Bowl, FoodTileArt.ForLoggedMeal("Mac and cheese by mum"));
    }

    [Fact]
    public async Task TheLoggedNoteNamesAPlannedDishByItsMealInTheAppLanguage()
    {
        // The note is one line: the meal name ("Lunch logged"), not the whole dish name, which the row already shows.
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        var dish = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded.Recipes[0];
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("en-CA");
            using var vm = await LoadedAsync(new Server());
            var plan = vm.DayPlanMeals.Single(item => item.MealType == MealType.Lunch);
            plan.Suggestion!.ConceptName = dish.Name;
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ru-RU");

            vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));

            Assert.Equal("Nutrition_LoggedNote_MealFormat:Nutrition_MealType_Lunch", vm.LoggedNoteText);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    [Fact]
    public async Task ALoggedRowKeepsItsMinutesAndOffersUndo()
    {
        using var vm = await LoadedAsync(new Server());
        var before = Row(vm, MealType.Lunch).DetailText;

        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));

        Assert.True(vm.IsLoggedNoteVisible);
        Assert.Equal("Nutrition_LoggedNote_MealFormat:Nutrition_MealType_Lunch", vm.LoggedNoteText);
        Assert.Equal(before, Row(vm, MealType.Lunch).DetailText);

        await vm.UndoLoggedNoteCommand.ExecuteAsync(null);
        Assert.False(vm.IsLoggedNoteVisible);
        Assert.Empty(vm.LoggedNoteText);
        Assert.True(Row(vm, MealType.Lunch).CanLog);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMealLooksEatenOnlyOnceTheDiaryHasIt(bool fails)
    {
        var server = new Server { FailLog = fails, Answer = new TaskCompletionSource() };
        using var vm = await LoadedAsync(server);

        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));

        await WaitUntilAsync(() => Row(vm, MealType.Lunch).IsSettling);
        Assert.True(Row(vm, MealType.Lunch).HasCheck);
        Assert.False(Row(vm, MealType.Lunch).IsEaten);
        Assert.False(vm.IsLoggedNoteSaved);

        server.Answer.SetResult();

        await WaitUntilAsync(() => Row(vm, MealType.Lunch) is var row && (fails ? row.CanRetry : row.IsEaten));
        if (!fails) await WaitUntilAsync(() => vm.IsLoggedNoteSaved);
        Assert.Equal(!fails, Row(vm, MealType.Lunch).IsEaten);
        Assert.Equal(!fails, vm.IsLoggedNoteSaved);
    }

    [Fact]
    public async Task AFailedLogSaysSoInItsRowAndNotOverThePage()
    {
        using var vm = await LoadedAsync(new Server { FailLog = true });

        vm.ToggleDayMenuRowCommand.Execute(Row(vm, MealType.Lunch));

        await WaitUntilAsync(() => Row(vm, MealType.Lunch).CanRetry);
        Assert.False(vm.IsLoggedNoteVisible);
        Assert.Equal("Nutrition_DayMenu_NotSaved", Row(vm, MealType.Lunch).NoteText);
        Assert.StartsWith("Common_TryAgain", Row(vm, MealType.Lunch).RetryAccessibilityText, StringComparison.Ordinal);
        Assert.True(Row(vm, MealType.Lunch).CanLog);
        Assert.False(Row(vm, MealType.Lunch).HasCheck);
        Assert.All(vm.DayMenuRows.Where(row => row.MealType != MealType.Lunch), row => Assert.False(row.HasNote || row.CanRetry));
    }

    [Theory]
    [InlineData("Smoked paprika shrimp and rice with peas", "rice_white_long_grain_enriched_cooked", "shrimp_raw,brown_rice_cooked,red_bell_pepper_raw", "shrimp_raw", "red_bell_pepper_raw", "olive_oil")]
    [InlineData("Trout, buckwheat and roast beet bowl with lemon", "trout_rainbow_cooked_dry_heat", "trout_rainbow_cooked_dry_heat,buckwheat_groats_cooked,tomato_raw", "buckwheat_groats_cooked", "tomato_raw", "parsley_fresh")]
    [InlineData("Eggs and spinach on toast", "eggs_whole_raw", "eggs_whole_raw,spinach_raw,whole_wheat_bread", "whole_wheat_bread", "spinach_raw")]
    public void TheDishShowsItsMainFoodsTogetherAndNoSeasoning(string title, string main, string drawings, params string[] others)
    {
        var catalog = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded;
        var dish = new MealSuggestionItem
        {
            ConceptName = title,
            Components = others.Append(main).Select(slug => new MealSuggestionComponentItem
                { Name = PlanFoodLookup.KitchenName(catalog.FoodsBySlug[slug]), Grams = 100f, CaloriesForAmount = 100f }).ToList()
        };

        var expected = drawings.Split(',');
        Assert.Equal(expected.Select(slug => catalog.FoodsBySlug[slug].SeedCode), PlanFoodLookup.PictureSeedCodes(dish));
        // The main food is drawn last, in front of the others.
        Assert.Equal(expected.Select(slug => $"food_{slug}").Reverse(), FoodTileArt.ForDish(dish).Layers.Select(layer => layer.Name));
    }

    [Fact]
    public void ABorrowedPictureIsAlwaysOneThatExists()
    {
        var drawn = MuscleCuties.UI.Services.Nutrition.FoodIconMap.All.Select(entry => entry.Slug).ToHashSet(StringComparer.Ordinal);

        Assert.All(MuscleCuties.Core.Domain.Nutrition.Planning.KitchenFoodNames.All.Where(name => name.Picture is not null),
            name => Assert.Contains(name.Picture!, drawn));
    }

    [Theory]
    [InlineData("en", "2,072")]
    [InlineData("ru", "2\u00a0072")]
    public void ThousandsAreSeparatedTheWayTheLanguageDoesIt(string language, string expected)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Assert.Equal(expected, MuscleCuties.UI.Services.Formatting.DisplayFormat.WholeNumber(2071.6));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    private static MealSuggestionDto Dish(params string[] foods) => new("Dish", "", [],
        foods.Select(name => new MealSuggestionComponentDto(1, name, "Ingredient", "Base", 100f, false, 100f, 1, 1, 1)).ToList(),
        [], 100, 1, 1, 1, 1, "Balanced", "Food24", "");

    [Fact]
    public async Task OfflineShowsTheMenuKeptForToday()
    {
        var cache = new TestSnapshotCache();
        using (await LoadedAsync(new Server(), cache)) { }

        using var vm = await LoadedAsync(new Server { FailPlan = true }, cache);

        Assert.True(vm.HasDayMenu);
        Assert.False(vm.IsDayMenuUnavailable);
        Assert.Equal(4, vm.DayMenuRows.Count(row => row.CanLog));
    }

    [Fact]
    public async Task WithoutAMenuThePageSaysSoAndKeepsTheMeals()
    {
        var server = new Server { FailPlan = true };
        using var vm = CreateViewModel(server, new TestSnapshotCache());
        await vm.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => vm.IsDayMenuUnavailable);

        Assert.False(vm.HasDayMenu);
        Assert.Empty(vm.DayMenuRows);
        Assert.Empty(vm.DayMenuTruthText);
        Assert.True(vm.ShowNoMealsCard);
        Assert.Same(vm.Meals, vm.MealsOutsideMenu);

        server.FailPlan = false;
        await vm.LoadDayPlanCommand.ExecuteAsync(null);
        Assert.True(vm.HasDayMenu);
    }

    [Fact]
    public async Task TheDishSheetShowsTheRecipeFollowsAnotherDishAndLogsIt()
    {
        using var vm = await LoadedAsync(new Server());

        vm.OpenDayMenuRowCommand.Execute(Row(vm, MealType.Dinner));

        Assert.True(vm.IsDishDetailVisible);
        var dish = vm.DishDetail!;
        Assert.Equal(["Boil the rice.", "Fry the chicken."], dish.Steps.Select(step => step.Text));
        Assert.Equal("Skyr with berries", Assert.Single(dish.Sides).Name);
        Assert.Equal(2, dish.Ingredients.Count);

        vm.ReplaceDishDetailCommand.Execute(null);
        await WaitUntilAsync(() => vm.DishDetail!.Title != dish.Title && vm.DishDetail.Plan.CanLog);
        Assert.True(vm.IsDishDetailVisible);

        vm.LogDishDetailCommand.Execute(null);
        Assert.False(vm.IsDishDetailVisible);
        await WaitUntilAsync(() => Row(vm, MealType.Dinner).CanUndo);
    }

    [Fact]
    public async Task TheNextDishIsFilledBehindTheClosedSheet()
    {
        using var vm = await LoadedAsync(new Server());

        vm.PrepareNextRecipe();

        Assert.False(vm.IsDishDetailVisible);
        var prepared = vm.DishDetail;
        Assert.NotNull(prepared);
        vm.OpenNextRecipe();
        Assert.True(vm.IsDishDetailVisible);
        Assert.Same(prepared, vm.DishDetail);
    }

    [Fact]
    public async Task AdjustOpensTheEditorWithTheDish()
    {
        using var vm = await LoadedAsync(new Server());
        vm.OpenDayMenuRowCommand.Execute(Row(vm, MealType.Dinner));

        vm.AdjustDishDetailCommand.Execute(null);

        Assert.False(vm.IsDishDetailVisible);
        Assert.True(vm.IsMealEditorVisible);
        Assert.Equal(3, vm.MealIngredients.Count);
    }

    [Fact]
    public async Task TheEditorNamesThePlannedDishAndKeepsEachFoodToItsWeightAndCalories()
    {
        using var vm = await LoadedAsync(new Server());
        vm.OpenDayMenuRowCommand.Execute(Row(vm, MealType.Dinner));
        var title = vm.DishDetail!.Title;
        vm.AdjustDishDetailCommand.Execute(null);

        Assert.True(vm.HasAcceptedDishName);
        Assert.Equal(title, vm.AcceptedDishName);
        Assert.StartsWith("Nutrition_MealType_Dinner · Common_Today · ", vm.MealContextText);
        Assert.All(vm.MealIngredients, food =>
        {
            Assert.EndsWith($" · {DisplayFormat.Calories(food.CaloriesForAmount)}", food.AmountSummary);
            Assert.DoesNotContain("Macros", food.AmountSummary);
            Assert.StartsWith($"{food.Name}, ", food.AccessibilityText);
        });

        // One tap on the row opens its portion, and a meal she builds herself carries no dish name.
        vm.EditIngredientCommand.Execute(vm.MealIngredients[0]);
        Assert.True(vm.IsSelectedFoodEditorVisible);
        vm.OpenMealEntryCommand.Execute(null);
        Assert.False(vm.HasAcceptedDishName);
    }

    [Theory]
    [InlineData("Garlic mushrooms, UV-exposed (vitamin D)", "Garlic mushrooms")]
    [InlineData("Шампиньоны с чесноком, обработанные УФ (витамин D)", "Шампиньоны с чесноком")]
    [InlineData("Orange juice with added calcium and vitamin D", "Orange juice")]
    [InlineData("Апельсиновый сок с кальцием и витамином D", "Апельсиновый сок")]
    [InlineData("Fortified soy milk, unsweetened", "Fortified soy milk")]
    [InlineData("Baked trout with lemon", "Baked trout with lemon")]
    public void ASideInAMenuRowHasAPlainName(string catalogName, string shown) => Assert.Equal(shown, PlainName.Side(catalogName));

    [Fact]
    public void NoDishOrSideReadsLikeALabelInAMenuRow()
    {
        var catalog = MealPlanCatalog.Embedded;
        Assert.All(catalog.Sides.SelectMany(side => new[] { side.Name, side.NameRu }), name =>
        {
            Assert.NotEmpty(PlainName.Side(name));
            Assert.DoesNotMatch(@"[(),]|\bUV\b|УФ|vitamin|витамин", PlainName.Side(name));
        });
        Assert.All(catalog.Recipes.SelectMany(dish => new[] { dish.Name, dish.NameRu }), name =>
            Assert.DoesNotMatch(@"[()]|\bUV\b|УФ|vitamin|витамин", PlainName.Dish(name)));
        // A dish logged under its catalog name is still found, and shown as the menu names it.
        Assert.Equal("Tofu and mushroom stroganoff over brown rice",
            LoggedMealName.Display("Tofu and UV mushroom stroganoff over brown rice"));
        Assert.NotEmpty(LoggedMealName.PictureSeedCodes("Tofu and UV mushroom stroganoff over brown rice"));
    }

    [Fact]
    public void ALongDishNameHasAShortOneForAListRow()
    {
        var recipes = MealPlanCatalog.Embedded.Recipes;
        foreach (var names in new[]
                 {
                     recipes.Select(dish => (Full: dish.Name, Short: dish.ShortName)),
                     recipes.Select(dish => (Full: dish.NameRu, Short: dish.ShortNameRu))
                 })
        {
            var shown = names.Select(name => name.Short ?? name.Full).ToList();
            Assert.All(shown, name => Assert.True(name.Length <= 28 && !name.Contains(','), name));
            Assert.Equal(shown.Count, shown.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
        Assert.Equal("Water", LoggedMealName.Short("Water"));
    }

    [Fact]
    public void TheDishSheetStillSaysWhatTheMushroomLabelMustSay()
    {
        var side = MealPlanCatalog.Embedded.Sides.Single(item => item.Id == "side-uv-mushrooms");
        var dish = new MealSuggestionItem
        {
            Components = [new MealSuggestionComponentItem { Name = "Cod", Grams = 150f }],
            Sides = [new MealSide(side.Id, 1, side.Name, side.NameRu, "Vegetable", 80f, side.UnitHint, side.UnitHintRu, 20f, 2f, 3f, 0f)]
        };

        var line = Assert.Single(dish.SideLines);
        Assert.Equal("Garlic mushrooms", line.Name);
        Assert.Contains("vitamin D", line.NoteText);
        Assert.Equal($"{line.Name}, {line.AmountText}, {line.NoteText}", line.AccessibilityText);
        var food = Assert.Single(dish.Ingredients);
        Assert.False(food.HasNote);
        Assert.Equal($"Cod, {food.AmountText}", food.AccessibilityText);
    }

    [Fact]
    public async Task AddMealPutsTheAmountOnTheSecondLine()
    {
        using var vm = await LoadedAsync(new Server());
        vm.OpenMealEntryCommand.Execute(null);

        Assert.All(vm.CommonFoodCards, card =>
        {
            Assert.Equal(card.FoodName, card.Name);
            Assert.StartsWith($"{DisplayFormat.GramsWholeShort(card.PortionAmount)} · ", card.Detail);
            Assert.Contains(DisplayFormat.GramsWholeShort(card.PortionAmount), card.AccessibilityText);
        });
    }

    [Fact]
    public void APortionKeepsItsHalves()
    {
        var food = new MealIngredientItem { Name = "Bread", Grams = 45f, Amount = 1.5f, ServingLabel = "slice" };
        Assert.StartsWith($"{1.5:0.0}\u00A0slice · ", food.AmountSummary);
    }

    [Theory]
    [InlineData("g")]
    [InlineData("г")]
    public void GramsAreWrittenOnce(string unit)
    {
        var food = new MealIngredientItem { Name = "Spinach", Grams = 60f, Amount = 60f, ServingLabel = unit };
        Assert.Equal(2, food.AmountSummary.Split(" · ").Length);
    }

    [Fact]
    public async Task AddMealIsNeverEmptyForANewPerson()
    {
        using var vm = await LoadedAsync(new Server());

        vm.OpenMealEntryCommand.Execute(null);

        Assert.False(vm.HasQuickMealCards);
        Assert.True(vm.HasPlannedNow);
        Assert.True(vm.PlannedNow!.CanLog);
        // A balanced list: eggs, chicken, yogurt, grains, fruit, fish and plant protein.
        Assert.Equal(12, vm.CommonFoodCards.Count);
        Assert.Equal(["Boiled egg", "Roast chicken breast"], vm.CommonFoodCards.Take(2).Select(card => card.FoodName));
        Assert.All(vm.CommonFoodCards, card => Assert.NotNull(card.CatalogFoodSeedCode));
        Assert.False(vm.HasPickedFood);

        vm.SelectQuickMealCardCommand.Execute(vm.CommonFoodCards[1]);
        Assert.True(vm.HasPickedFood);
        Assert.True(vm.SaveQuickMealCommand.CanExecute(null));
    }

    [Fact]
    public async Task AddMealOffersFoodsEvenWithoutAMenu()
    {
        using var vm = CreateViewModel(new Server { FailPlan = true }, new TestSnapshotCache());
        await vm.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => vm.IsDayMenuUnavailable);

        vm.OpenMealEntryCommand.Execute(null);

        Assert.False(vm.HasPlannedNow);
        Assert.NotEmpty(vm.CommonFoodCards);
    }

    [Fact]
    public async Task SearchFindsFoodsInBothLanguagesAndKeepsThePickedFoodInTheFooter()
    {
        using var vm = await LoadedAsync(new Server());
        vm.OpenMealEntryCommand.Execute(null);
        vm.SelectQuickMealCardCommand.Execute(vm.CommonFoodCards[0]);

        vm.AddMealQuery = "carrot";
        Assert.True(vm.IsSearchingAddMeal);
        Assert.NotEmpty(vm.FoundFoodCards);
        Assert.Equal(vm.CommonFoodCards[0].FoodName, Assert.Single(vm.PickedFoods).Name);

        vm.AddMealQuery = "морков";
        Assert.NotEmpty(vm.FoundFoodCards);

        vm.AddMealQuery = "zzzz";
        await WaitUntilAsync(() => vm.HasNoFoundFoods);
        vm.AddMealQuery = string.Empty;
        Assert.True(vm.IsBrowsingAddMeal);
        Assert.False(vm.HasNoFoundFoods);
    }

    [Theory]
    [InlineData("olive_oil", 13.5f, "Nutrition_Household_TablespoonOneFormat:1")]
    [InlineData("olive_oil", 4.5f, "Nutrition_Household_TeaspoonOneFormat:1")]
    [InlineData("eggs_whole_raw", 100f, "Nutrition_Household_PieceFewFormat:2")]
    [InlineData("quinoa_cooked", 92f, "Nutrition_Household_CupPartFormat:½")]
    [InlineData("whole_wheat_bread", 64f, "Nutrition_Household_SliceFewFormat:2")]
    [InlineData("eggs_whole_raw", 12f, "")]
    [InlineData("chicken_breast_raw", 150f, "")]
    public void AKitchenMeasureAppearsOnlyWhenItIsClose(string slug, float grams, string expected) =>
        Assert.Equal(expected, HouseholdMeasure.Describe(slug, grams));

    [Fact]
    public void EveryMeasuredFoodIsACatalogFood()
    {
        var portions = (System.Collections.IDictionary)typeof(HouseholdMeasure)
            .GetField("Portions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        var catalog = MuscleCuties.Core.Domain.Nutrition.Planning.MealPlanCatalog.Embedded;

        Assert.All(portions.Keys.Cast<string>(), slug => Assert.Contains(slug, catalog.FoodsBySlug.Keys));
    }

    [Fact]
    public async Task TheNextOpenMealIsMarkedAndRollsToTheFollowingOneAfterItIsEaten()
    {
        using var vm = await LoadedAsync(new Server());
        var first = vm.NextPlannedMeal;
        Assert.NotNull(first);
        Assert.Single(vm.DayMenuRows, row => row.IsNext);
        Assert.True(Row(vm, first.MealType).IsNext);

        vm.LogNextPlannedMealCommand.Execute(null);
        await WaitUntilAsync(() => Row(vm, first.MealType).CanUndo);

        Assert.Same(first, vm.LastLoggedPlannedMeal);
        Assert.NotNull(vm.NextPlannedMeal);
        Assert.NotEqual(first.MealType, vm.NextPlannedMeal.MealType);
        Assert.True(Row(vm, vm.NextPlannedMeal.MealType).IsNext);
        Assert.False(Row(vm, first.MealType).IsNext);
    }

    [Fact]
    public async Task UndoPutTheLastLoggedMealBackAsTheNextOne()
    {
        using var vm = await LoadedAsync(new Server());
        var first = vm.NextPlannedMeal!;

        vm.LogNextPlannedMealCommand.Execute(null);
        await WaitUntilAsync(() => Row(vm, first.MealType).CanUndo);

        await vm.UndoLastLoggedPlannedMealCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => Row(vm, first.MealType).CanLog);

        Assert.Null(vm.LastLoggedPlannedMeal);
        Assert.Equal(first.MealType, vm.NextPlannedMeal!.MealType);
        Assert.False(vm.AllPlannedMealsEaten);
    }

    [Fact]
    public async Task WhenEveryMealIsEatenThereIsNoNextMealAndTheDayIsSaidToBeDone()
    {
        using var vm = await LoadedAsync(new Server());
        Assert.False(vm.AllPlannedMealsEaten);

        for (var logged = 0; logged < 4; logged++)
        {
            var next = vm.NextPlannedMeal!;
            vm.LogNextPlannedMealCommand.Execute(null);
            await WaitUntilAsync(() => Row(vm, next.MealType).CanUndo);
        }

        Assert.Null(vm.NextPlannedMeal);
        Assert.True(vm.AllPlannedMealsEaten);
        Assert.Empty(vm.DayMenuRows.Where(row => row.IsNext));
    }

    [Fact]
    public async Task AnEatenMealDropsItsDetailLineAndOnlyTheNextMealShowsItsSide()
    {
        using var vm = await LoadedAsync(new Server());
        var next = vm.NextPlannedMeal!;
        Assert.True(Row(vm, next.MealType).ShowsSide);
        Assert.True(Row(vm, next.MealType).ShowsDetail);
        // Every open meal is logged the same way, with the plus on its row.
        Assert.All(vm.DayMenuRows, row => Assert.True(row.HasCheck));

        vm.LogNextPlannedMealCommand.Execute(null);
        await WaitUntilAsync(() => Row(vm, next.MealType).CanUndo);

        Assert.False(Row(vm, next.MealType).ShowsDetail);
        Assert.False(Row(vm, next.MealType).ShowsSide);
        Assert.All(vm.DayMenuRows.Where(row => !row.IsNext && !row.IsDone), row => Assert.False(row.ShowsSide));
    }

    private static DayMenuRowItem Row(NutritionViewModel vm, MealType slot) => vm.DayMenuRows.First(row => row.MealType == slot);

    [Fact]
    public async Task UndoDuringTheSaveWaitsForItAndOnlyThenClearsTodaysLine()
    {
        var answer = new TaskCompletionSource();
        using var vm = await LoadedAsync(new Server { Answer = answer });
        var slot = vm.NextPlannedMeal!.MealType;

        vm.LogNextPlannedMealCommand.Execute(null);
        await WaitUntilAsync(() => vm.LastLoggedPlannedMeal is not null);
        var undo = vm.UndoLastLoggedPlannedMealCommand.ExecuteAsync(null);
        Assert.NotNull(vm.LastLoggedPlannedMeal);

        answer.SetResult();
        await undo;
        await WaitUntilAsync(() => vm.LastLoggedPlannedMeal is null);
        await WaitUntilAsync(() => Row(vm, slot).CanLog);
        Assert.False(vm.NextMealFailed);
    }

    [Fact]
    public async Task AFailedSaveFromTodayClearsItsLineAndSaysSo()
    {
        using var vm = await LoadedAsync(new Server { FailLog = true });
        var slot = vm.NextPlannedMeal!.MealType;

        vm.LogNextPlannedMealCommand.Execute(null);
        await WaitUntilAsync(() => vm.NextMealFailed);

        Assert.Null(vm.LastLoggedPlannedMeal);
        Assert.Equal(slot, vm.NextPlannedMeal!.MealType);
    }

    [Fact]
    public async Task AnAccountChangeForgetsTodaysUndoSoItCannotRemoveAnotherMeal()
    {
        using var vm = await LoadedAsync(new Server());
        vm.LogNextPlannedMealCommand.Execute(null);
        await WaitUntilAsync(() => vm.LastLoggedPlannedMeal is not null);
        var slot = vm.LastLoggedPlannedMeal!.MealType;
        await WaitUntilAsync(() => Row(vm, slot).CanUndo);

        vm.ResetForAccountChange();
        await vm.UndoLastLoggedPlannedMealCommand.ExecuteAsync(null);

        Assert.Null(vm.LastLoggedPlannedMeal);
        Assert.False(vm.NextMealFailed);
    }

    [Fact]
    public async Task APlanFromAnotherDayIsNotOfferedAndCannotBeLogged()
    {
        using var vm = await LoadedAsync(new Server());
        Assert.True(vm.IsPlanForToday);

        typeof(NutritionViewModel).GetField("_dayPlanDate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(vm, DateOnly.FromDateTime(DateTime.Today).AddDays(-1));
        vm.LogNextPlannedMealCommand.Execute(null);

        Assert.False(vm.IsPlanForToday);
        Assert.Null(vm.NextPlannedMeal);
        Assert.Null(vm.LastLoggedPlannedMeal);
        Assert.False(vm.AllPlannedMealsEaten);
    }

    [Fact]
    public void ARepeatedEatTapWithinTheWindowIsIgnoredWithOrWithoutMotion()
    {
        long now = 0;
        var guard = new MuscleCuties.UI.ViewModels.Dashboard.RepeatTapGuard(600, () => now);

        Assert.True(guard.TryAccept());
        now = 599;
        Assert.False(guard.TryAccept());
        now = 600;
        Assert.True(guard.TryAccept());
    }

    private static async Task<NutritionViewModel> LoadedAsync(Server server, TestSnapshotCache? cache = null)
    {
        var vm = CreateViewModel(server, cache ?? new TestSnapshotCache());
        await vm.LoadDataCommand.ExecuteAsync(null);
        await WaitUntilAsync(() => vm.DayMenuRows.Count == (server.IsExtra ? 5 : 4) && vm.DayPlanMeals.All(item => !item.IsPending));
        return vm;
    }

    private static NutritionViewModel CreateViewModel(Server server, TestSnapshotCache cache) =>
        new(server, new Search(), new RecipePortionUseCase(), snapshotCache: cache,
            accountIdProvider: _ => Task.FromResult<Guid?>(AccountId));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 400 && !condition(); attempt++)
            await Task.Delay(5);
        Assert.True(condition(), "the condition was not reached");
    }

    private sealed class Search : IFoodCatalogSearchUseCase
    {
        public Task<FoodCatalogSearchResponse> SearchAsync(FoodCatalogSearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Server : INutritionOverviewUseCase
    {
        private readonly Dictionary<Guid, LogMealRequest> _diary = [];

        public bool FailPlan { get; set; }
        public bool FailLog { get; init; }
        public TaskCompletionSource? Answer { get; init; }
        public float Iron { get; init; } = 17.5f;
        public IReadOnlyList<string> Unknown { get; init; } = [];
        public (string Slot, string Name, float Calories)? Eaten { get; init; }
        public bool IsExtra { get; init; }

        private DayMealPlanItemDto Item(string slot, int dish) => new(slot, 600, 35, 60, 20, 2410, false, new MealSuggestionDto(
                $"{slot} dish {dish}", "", [],
                [
                    new MealSuggestionComponentDto(12, "Rice", "Ingredient", "Base", 150f, false, 130f, 3, 25, 1),
                    new MealSuggestionComponentDto(13, "Chicken", "Ingredient", "Base", 100f, false, 165f, 31, 0, 4)
                ], [], 600, 35, 60, 20, 1, "Balanced", "Food24", "1. Boil the rice.\n2. Fry the chicken.", RecipeId: $"{slot}-{dish}", Minutes: 25,
                Micronutrients: [new DailyMicronutrientDto("Minerals", "Iron", "mg", 5, 18), new DailyMicronutrientDto("Vitamins", "Vitamin D", "mcg", 5, 15)],
                Sides: [new MealSideDto("side-x", 99, "Skyr with berries", "Скир с ягодами", "Dairy", 150f, "1 pot", "1 стаканчик", 100f, 15, 8, 0)]),
            DayMicronutrients:
            [
                new DailyMicronutrientDto("Minerals", "Iron", "mg", Iron, 18),
                new DailyMicronutrientDto("Vitamins", "Vitamin D", "mcg", Unknown.Count == 0 ? 15 : 1, 15)
            ],
            MinimumMicronutrientRatio: Iron / 18f, DayMeetsMicronutrientFloor: Iron / 18f >= 0.95f, UnknownMicronutrientNames: Unknown);

        public Task<IReadOnlyList<DayMealPlanItemDto>> GetDayMealPlanAsync(string preference, CancellationToken cancellationToken = default)
        {
            if (FailPlan) throw new HttpRequestException("offline");
            return Task.FromResult<IReadOnlyList<DayMealPlanItemDto>>(new[] { "Breakfast", "Lunch", "Dinner", "Snack" }.Select(slot => Item(slot, 0))
                .Select(item => item.MealType == Eaten?.Slot && !IsExtra || _diary.Values.Any(meal => meal.MealType == item.MealType)
                    ? item with { IsAlreadyLogged = true, Suggestion = null } : item).ToList());
        }

        public Task<NutritionOverviewResponse> GetOverviewAsync(NutritionOverviewRequest request, CancellationToken cancellationToken = default)
        {
            var meals = _diary.Select(entry => new MealSummaryDto(entry.Key, 1, "", entry.Value.MealType,
                entry.Value.AcceptedSuggestionName ?? "", "", "", "", "", 600, 35, 60, 20, [], [])).ToList();
            if (Eaten is { } eaten)
                meals.Add(new MealSummaryDto(Guid.NewGuid(), 2, "", eaten.Slot, eaten.Name, "", "", "", "", eaten.Calories, 30, 90, 40, [], []));
            return Task.FromResult(new NutritionOverviewResponse(new NutritionTargetMacrosDto(2410, 140, 240, 80),
                new NutritionConsumedMacrosDto(meals.Sum(meal => meal.Calories), 0, 0, 0), "Unknown", "", "", "", meals, [], "Savoury"));
        }

        public Task<DayMealPlanItemDto> RefreshDayMealAsync(DayMealPlanItemDto item, string preference, CancellationToken cancellationToken = default) =>
            Task.FromResult(Item(item.MealType, item.RefusedRecipeIds!.Count));

        public Task<IReadOnlyList<MealSuggestionDto>> GetMealSuggestionsAsync(string mealType, string preference, IReadOnlySet<string>? exclude, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MealSuggestionDto>>([]);

        public async Task LogMealAsync(LogMealRequest request, CancellationToken cancellationToken = default)
        {
            if (Answer is { } answer) await answer.Task;
            if (FailLog) throw new HttpRequestException("offline");
            _diary[request.RequestId!.Value] = request;
        }

        public Task DeleteMealAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            _diary.Remove(requestId);
            return Task.CompletedTask;
        }

        public Task<NutritionTargetMacrosDto> GetPlanTargetsAsync(string preference, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpdateMealAsync(UpdateMealRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MealIngredientInputDto>> GetMealIngredientsAsync(int mealId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CustomFoodResultDto> CreateCustomFoodAsync(CreateCustomFoodRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task EnsureReferenceDataReadyAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
