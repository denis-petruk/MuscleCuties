using System.Text;

namespace MuscleCuties.Core.Domain.Nutrition;

/// <summary>
///     Fail-closed boundary for food names sent to an external catalog. Local food
///     search still accepts the original text; only recognized generic terms leave
///     the device.
/// </summary>
public static class GenericFoodQueryRule
{
    private const int MaximumLength = 80;
    private const int MaximumWords = 6;

    private static readonly HashSet<string> Foods = new(StringComparer.Ordinal)
    {
        "acai", "almond", "almonds", "anchovy", "anise", "apple", "apples", "apricot", "artichoke",
        "artichokes", "arugula", "asparagus", "avocado", "bacon", "bagel", "bagels", "banana", "bananas",
        "barley", "basil", "bean", "beans", "beef", "beet", "beetroot", "beets", "biscuit", "biscuits", "bison",
        "blackberries", "blackberry", "blueberries", "blueberry", "bok", "bread", "brie", "broccoli", "broth",
        "brownie", "brussels", "buckwheat", "bulgur", "burger", "butter", "buttermilk", "cabbage", "cake",
        "camembert", "cantaloupe", "capers", "carrot", "carrots", "cashew", "cashews", "cassava", "catfish",
        "cauliflower", "celery", "cereal", "chard", "cheddar", "cheese", "cheesecake", "cherries", "cherry",
        "chestnut", "chestnuts", "chia", "chicken", "chickpea", "chickpeas", "chicory", "chives", "chocolate",
        "choy", "cilantro", "cinnamon", "clam", "clams", "clementine", "cloves", "cocoa", "coconut", "cod",
        "coffee", "collards", "cookie", "cookies", "corn", "cornmeal", "couscous", "crab", "crackers",
        "cranberries", "cranberry", "crayfish", "cream", "croissant", "cucumber", "cumin", "currant",
        "currants", "curry", "custard", "daikon", "date", "dates", "dill", "donut", "duck", "edamame", "egg",
        "eggplant", "eggs", "elderberry", "endive", "farro", "fennel", "feta", "fig", "figs", "fish", "flax",
        "flour", "garlic", "ginger", "gooseberry", "gouda", "granola", "grape", "grapefruit", "grapes", "grits",
        "guava", "haddock", "halibut", "ham", "hazelnut", "hazelnuts", "hemp", "herring", "hominy", "honey",
        "horseradish", "hummus", "jackfruit", "jam", "jicama", "kale", "kefir", "ketchup", "kimchi", "kiwi",
        "kiwifruit", "kohlrabi", "kumquat", "lamb", "leek", "leeks", "lemon", "lentil", "lentils", "lettuce",
        "lima", "lime", "lobster", "lychee", "macadamia", "macaroni", "mackerel", "mandarin", "mango",
        "margarine", "mayo", "mayonnaise", "meat", "meatball", "melon", "milk", "millet", "miso", "molasses",
        "mozzarella", "muesli", "muffin", "mulberry", "mushroom", "mushrooms", "mussels", "mustard", "natto",
        "nectarine", "nectarines", "noodles", "nutmeg", "oatmeal", "oats", "octopus", "oil", "okra", "olive",
        "olives", "omelet", "onion", "orange", "oranges", "oregano", "orzo", "oyster", "oysters", "pancake",
        "pancakes", "papaya", "paprika", "parmesan", "parsley", "parsnip", "parsnips", "passionfruit", "pasta",
        "pea", "peach", "peaches", "peanut", "peanuts", "pear", "pears", "peas", "pecan", "pecans", "pepper",
        "peppers", "persimmon", "persimmons", "pickle", "pickles", "pie", "pierogi", "pineapple", "pistachio",
        "pistachios", "pita", "plantain", "plantains", "plum", "plums", "polenta", "pollock", "pomegranate",
        "popcorn", "pork", "porridge", "potato", "potatoes", "prawn", "pretzels", "provolone", "prune",
        "prunes", "pudding", "pumpkin", "quail", "quinoa", "rabbit", "radish", "raisin", "raisins", "ramen",
        "raspberries", "raspberry", "rhubarb", "rice", "ricotta", "roquefort", "rosemary", "rutabaga", "rye",
        "saffron", "sage", "salad", "salmon", "salsa", "salt", "sandwich", "sardine", "sauerkraut", "sausage",
        "scallion", "scallions", "scallops", "seabass", "seaweed", "seitan", "sesame", "shallot", "shallots",
        "shrimp", "smoothie", "snapper", "sorghum", "soup", "soy", "soybean", "soybeans", "spaghetti", "spelt",
        "spinach", "spirulina", "sprouts", "squash", "squid", "stew", "stock", "strawberries", "strawberry",
        "sugar", "sunflower", "sushi", "swordfish", "syrup", "taco", "tahini", "tamarind", "tangerine",
        "tangerines", "tapioca", "taro", "tea", "teff", "tempeh", "tenderloin", "thyme", "tilapia", "tofu",
        "tomatillo", "tomato", "tomatoes", "tortilla", "tripe", "trout", "tuna", "turkey", "turmeric", "turnip",
        "veal", "venison", "vermicelli", "vinegar", "waffle", "waffles", "walleye", "walnut", "walnuts",
        "wasabi", "water", "watercress", "watermelon", "wheat", "whey", "yam", "yams", "yeast", "yoghurt",
        "yogurt", "zucchini"
    };

    private static readonly HashSet<string> Descriptors = new(StringComparer.Ordinal)
    {
        "baked", "boiled", "boneless", "breast", "brown", "canned", "chopped", "cooked", "cottage", "diced",
        "dried", "extra", "fat", "fresh", "fried", "frozen", "greek", "grilled", "ground", "green",
        "lean", "low", "maple", "nonfat", "organic", "plain", "raw", "red", "roasted", "shredded",
        "skinless", "skim", "sliced", "smoked", "steamed", "sweet", "thigh", "unsweetened", "virgin", "white",
        "whole", "wholegrain", "wild"
    };

    /// <summary>Trims a free-text query to its search form, returning empty rather than null so callers need no null check.</summary>
    public static string NormalizeOrEmpty(string? query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaximumLength)
            return string.Empty;

        var normalized = new StringBuilder(query.Length);
        foreach (var character in query.Trim().ToLowerInvariant())
            if (character is >= 'a' and <= 'z')
                normalized.Append(character);
            else if (character is ' ' or '-' or ',')
                normalized.Append(' ');
            else
                return string.Empty;

        var words = normalized.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > MaximumWords || !words.Any(Foods.Contains) ||
            words.Any(word => !Foods.Contains(word) && !Descriptors.Contains(word)))
            return string.Empty;

        return string.Join(' ', words);
    }
}
