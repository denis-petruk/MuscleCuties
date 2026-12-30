using System.Text.RegularExpressions;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Tests.Nutrition.Planning;

/// <summary>A cook reads the ingredients and the seasoning before she starts, so a step may not ask for a food that is in
/// neither. Each word below, found in a step, has to be found in that dish's own lists.</summary>
public sealed class RecipeStepFoodsTests
{
    // The word as a step writes it, and what the lists may call it when that differs.
    private static readonly (string InStep, string InLists)[] English = Words("""
        lime | lemon | lemon juice | lime juice | lemon zest | lime zest | orange zest | orange | vinegar | olive oil | sesame oil
        oil\b | (?<!peanut |almond |nut )butter = unsalted butter | (?<!no )salt | black pepper | white pepper | paprika | cumin
        coriander | cilantro = cilantro,coriander | parsley | basil | mint\b | dill | oregano | thyme | rosemary | sage\b | bay lea
        ginger | garlic | onion | spring onion | chives | capers | olives | honey | maple | sugar | dates | vanilla | cinnamon
        cardamom | nutmeg | turmeric | curry powder | garam masala | saffron | caraway | fennel | horseradish | lemongrass | mustard
        ketchup | mayonnaise | sriracha | tamari | miso | tahini | hummus | pesto | marinara | pickle | yogurt = yogurt,skyr
        sour cream | milk | soy milk | coconut milk | cottage cheese | feta | cheddar | mozzarella | eggs?\b | starch
        breadcrumb | baking powder | yeast | oats | rice\b | brown rice | white rice | quinoa | couscous
        pasta | penne = pasta | noodle | polenta | buckwheat | bun\b | pita | tortilla | potato | sweet potato | carrot
        cucumber | tomato | spinach | kale | arugula | lettuce | cabbage | broccoli | cauliflower | zucchini
        eggplant | asparagus | peas\b | beans\b | chickpea | lentil | edamame | lupin | tofu | tempeh | chicken | turkey | beef
        steak = steak,beef | pork | ham\b | sausage | salmon | trout | cod\b | tuna | sardine | shrimp | avocado | mango
        banana | apple | pear\b | blueberr | raspberr | strawberr | apricot | almond | walnut | pistachio | peanut
        sesame | chia | flax | hemp | pumpkin | cocoa | espresso = coffee | mushroom | beets?\b | bok choy
        """);

    private static readonly (string InStep, string InLists)[] Russian = Words("""
        лайм | лимон | апельсин | уксус | оливков = оливк | кунжут | (?<!не )(?:по)?солите = сол | (?<!не солите: )сол(?:ь|ью|и)\b = сол
        подсол = сол | паприк | зир[аоуы] = зир | кинз = кинз,кориандр | петрушк | базилик | мят[аоуы] = мят | укроп | орегано | тимьян
        розмарин | имбир | чеснок = чеснок,чесноч | лук\b | каперс | мёд | кленов | сахар | финик | ванил | кориц | кардамон
        куркум | горчиц | кетчуп | шрирач | тамари | мисо | тахини | хумус | песто | маринован | йогурт = йогурт,скир
        сметан | молок | творо | фет[аоуы]\b = фет | чеддер | моцарел | яйц = яйц,яич | крахмал | разрыхлител | рис[аоу]?м?\b = рис
        киноа | кускус | полент | тортиль | картоф | батат | морков | огур | помидор = помидор,томат | томат = помидор,томат
        шпинат | кале\b | руккол | капуст | броккол | спарж | горош | фасол | нут\b | чечевиц | эдамаме | тофу | темпе\b
        индейк | говяд = говя | свин | лосос | форел | треск[аоу] = треск | сардин | кревет | авокадо | манго | банан | яблок | груш
        малин | клубник | миндал | фисташ | арахис | чиа\b | конопл | тыквен | какао | эспрессо = кофе
        """);

    [Fact]
    public void AStepAsksOnlyForFoodsTheDishLists()
    {
        var catalog = MealPlanCatalog.Embedded;
        var missing = catalog.Recipes.SelectMany(dish =>
        {
            var foods = dish.Ingredients.Select(item => catalog.FoodsBySlug[item.Food]).ToList();
            return Missing(dish, dish.Steps, Lists(foods, dish.Spices, food => food.Name, name => name.Name), English)
                .Concat(Missing(dish, dish.StepsRu, Lists(foods, dish.SpicesRu, food => food.NameRu, name => name.NameRu), Russian));
        }).ToList();

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Theory]
    [InlineData("Serve with a squeeze of lime.", "Corn tortilla; cumin", "lime")]
    [InlineData("Serve with a squeeze of lime.", "Lime juice; cumin", null)]
    [InlineData("Finish with chilled orange.", "Orange; mint", null)]
    [InlineData("Whisk in the soy milk.", "Low-fat milk", "soy milk")]
    public void TheCheckFindsAFoodListedNowhere(string step, string lists, string? expected) =>
        Assert.Equal(expected, English.Where(word => IsMissing(step, lists.ToLowerInvariant(), word)).Select(word => word.InStep).FirstOrDefault());

    private static IEnumerable<string> Missing(PlanRecipe dish, IReadOnlyList<string> steps, string lists, (string InStep, string InLists)[] words) =>
        steps.SelectMany(step => words.Where(word => IsMissing(step, lists, word)).Select(word => $"{dish.Id}: \"{word.InStep}\" in: {step}"));

    private static bool IsMissing(string step, string lists, (string InStep, string InLists) word) =>
        Regex.IsMatch(step.ToLowerInvariant(), $@"\b(?:{word.InStep})") && !Regex.IsMatch(lists, $@"(?<!\w)(?:{word.InLists})");

    private static string Lists(IEnumerable<PlanFood> foods, IEnumerable<string> spices, Func<PlanFood, string> foodName,
        Func<KitchenFoodName, string> kitchenName) => string.Join("; ", foods
        .SelectMany(food => new[] { foodName(food), KitchenFoodNames.Find(food.Slug) is { } kitchen ? kitchenName(kitchen) : string.Empty })
        .Concat(spices)).ToLowerInvariant();

    private static (string InStep, string InLists)[] Words(string text) => text
        .Split(['\n'], StringSplitOptions.RemoveEmptyEntries).SelectMany(line => line.Split(" | "))
        .Select(entry => entry.Split(" = ")).Where(parts => parts[0].Trim().Length > 0)
        .Select(parts => (parts[0].Trim(), (parts.Length > 1 ? parts[1] : Regex.Replace(parts[0], @"^\(\?<![^)]*\)", string.Empty)).Trim().Replace(',', '|')))
        .ToArray();
}
