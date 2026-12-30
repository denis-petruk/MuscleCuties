namespace MuscleCuties.Core.Domain.Nutrition;

/// <summary>One row of the shared product database as the search ranks it.</summary>
public sealed record SharedFoodMatch(FoodCatalogCandidate Food, bool IsGeneric, int Popularity);

/// <summary>
/// Pure search rules of the shared product database: how a query becomes words to look for, and which found food comes
/// first. A plain food goes before a branded one unless the query names the brand.
/// </summary>
public static class SharedFoodSearchRule
{
    private const int MinimumWordLength = 2;
    private const int MinimumInflectedLength = 5;
    private const int MinimumTypoLength = 5;
    private const int LongWordLength = 8;
    private const int MinimumBrandLength = 3;
    private const int UnrankedName = 5;
    private const string RussianEndings = "аеиоуыэюяйь";
    private const string AccentedLetters = "éèêëàâäáîïíôöóûüùúçñ";
    private const string PlainLetters = "eeeeaaaaiiiooouuuucn";

    // Everyday words the food names spell differently, and brands typed in the other alphabet. The first letters
    // of a word are enough; the best known food of a kind comes first.
    private static readonly ILookup<string, string> OtherSpellings = new (string Word, string Spelling)[]
    {
        ("картошка", "картофел"), ("овсянка", "овсяная каша"), ("овсянка", "овсяные хлопья"),
        ("геркулес", "овсяные хлопья"), ("курица", "куриная грудка"), ("курица", "курин"), ("говядина", "говяж"),
        ("свинина", "свин"), ("индейка", "индюшин"), ("помидор", "томат"), ("морковка", "морков"), ("огурец", "огурц"),
        ("перловка", "перлов"), ("манка", "манн"), ("пшенка", "пшен"), ("макароны", "паст"), ("яйцо", "яиц"),
        ("чобани", "chobani"), ("фитпарад", "fitparad"), ("фит", "fit"), ("парад", "parad"), ("либерте", "liberte"),
        ("ойкос", "oikos"), ("нутелла", "nutella"), ("кока", "coca"), ("кола", "cola"), ("пепси", "pepsi"),
        ("данон", "danone"), ("активия", "activia"), ("бомббар", "bombbar"), ("бомбар", "bombbar"),
        ("хайнц", "heinz"), ("барилла", "barilla"), ("милка", "milka"), ("орео", "oreo"), ("киндер", "kinder"),
        ("принглс", "pringles"), ("лейс", "lay"), ("сникерс", "snickers"), ("баунти", "bounty"), ("твикс", "twix"),
        ("филадельфия", "philadelphia"), ("квест", "quest"), ("квакер", "quaker"), ("киркланд", "kirkland"),
        ("рахат", "rakhat"), ("rakhat", "рахат"), ("фудмастер", "foodmaster"), ("foodmaster", "фудмастер"),
        ("vkusvill", "вкусвилл"), ("prostokvashino", "простоквашино")
    }.ToLookup(pair => Stem(pair.Word), pair => pair.Spelling, StringComparer.Ordinal);

    /// <summary>Lower case without ё, Latin accents or punctuation, the way the database stores its search text.</summary>
    public static string Fold(string? text) => string.Concat(CatalogFoodSearch.Fold(text)
        .Select(letter => AccentedLetters.IndexOf(letter) is >= 0 and var index ? PlainLetters[index] : letter));

    /// <summary>The words of a query without filler words and single letters.</summary>
    public static IReadOnlyList<string> Words(string? query) => Fold(query)
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(word => word.Length >= MinimumWordLength && !FoodCatalogRankingRule.StopWords.Contains(word))
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>The part of a word its other forms share: "груша" also finds "груши", "berries" also finds "berry".</summary>
    public static string Stem(string word)
    {
        if (!word.Any(CatalogFoodSearch.IsCyrillic))
            return FoodCatalogRankingRule.SearchPrefilterStem(FoodCatalogRankingRule.NormalizeToken(word));
        return word.Length >= MinimumInflectedLength && RussianEndings.Contains(word[^1]) ? word[..^1] : word;
    }

    /// <summary>The parts of a food name that count as the word: its stem, then its other spellings.</summary>
    public static IReadOnlyList<string> Spellings(string word)
    {
        var stem = Stem(word);
        return [stem, .. OtherSpellings[stem]];
    }

    /// <summary>
    /// Orders the found foods and drops repeats: the same product is often listed once per package size. A Russian query
    /// shows the Russian name, because the app shows <c>Name</c> for a food it does not ship.
    /// </summary>
    public static IReadOnlyList<FoodCatalogCandidate> Rank(string? query, IEnumerable<SharedFoodMatch> matches, int limit)
    {
        var words = Words(query);
        var folded = string.Join(' ', words);
        var respelled = words.Select(word => OtherSpellings[Stem(word)].DefaultIfEmpty(word).ToList()).ToList();
        var queries = Enumerable.Range(0, respelled.Select(spellings => spellings.Count).DefaultIfEmpty(0).Max())
            .Select(index => string.Join(' ', respelled.Select(spellings => spellings[Math.Min(index, spellings.Count - 1)])))
            .Prepend(folded).Distinct(StringComparer.Ordinal).ToList();
        var isRussian = folded.Any(CatalogFoodSearch.IsCyrillic);
        return matches
            .Where(match => FoodCatalogNutritionRule.HasDisplayableNutrition(match.Food))
            .Select(match => (match.Food, match.Popularity, Order: BestOrder(match, queries)))
            .OrderBy(match => match.Order.Tier)
            .ThenBy(match => match.Order.NameRank)
            .ThenByDescending(match => match.Popularity)
            .ThenBy(match => match.Food.Name.Length)
            .ThenBy(match => match.Food.SeedCode, StringComparer.Ordinal)
            .Select(match => match.Food with { Name = DisplayName(match.Food, isRussian) })
            .DistinctBy(food => Fold(food.Name))
            .Take(limit)
            .ToList();
    }

    /// <summary>Whether every word of the query is a word of the food with a letter or two mistyped.</summary>
    public static bool IsLikelyTypo(string? query, FoodCatalogCandidate food) => Correct(query, food) is not null;

    /// <summary>The query with its mistyped words spelled as in the food, or null when a word is not there at all.</summary>
    private static string? Correct(string? query, FoodCatalogCandidate food)
    {
        var known = Fold($"{food.Name} {food.NameRu} {food.BrandName}").Split(' ')
            .SelectMany(name => new[] { name, FoodCatalogRankingRule.NormalizeToken(name) }).ToList();
        var corrected = Words(query).Select(word => known.Contains(word)
            ? word
            : known.FirstOrDefault(name => word.Length >= MinimumTypoLength &&
                                           EditDistance(word, name) <= (word.Length >= LongWordLength ? 2 : 1))).ToList();
        return corrected.Contains(null) ? null : string.Join(' ', corrected);
    }

    private static (int Tier, int NameRank) Order(SharedFoodMatch match, string query)
    {
        var food = match.Food;
        var rank = Math.Min(NameRank(food.Name, query), NameRank(food.NameRu, query));
        if (match.IsGeneric)
            // A brand inside the name ("Beverages, The COCA-COLA company, lemonade") does not make it the plain food.
            return (CatalogFoodSearch.IsStartOfName(rank) ? 0 : 2, rank);

        var brand = Fold(food.BrandName);
        var branded = Math.Min(rank, Math.Min(NameRank($"{brand} {food.Name}", query), NameRank($"{brand} {food.NameRu}", query)));
        var namesBrand = brand.Length >= MinimumBrandLength && $" {query} ".Contains($" {brand} ", StringComparison.Ordinal);
        return namesBrand ? (1, branded) : (3, rank);
    }

    /// <summary>The best place any spelling of the query gives the food.</summary>
    private static (int Tier, int NameRank) BestOrder(SharedFoodMatch match, IReadOnlyList<string> queries)
    {
        var best = queries.Min(query => Order(match, query));
        return best.NameRank == UnrankedName && Correct(queries[0], match.Food) is { } corrected
            ? Order(match, corrected)
            : best;
    }

    private static int NameRank(string? name, string query) => CatalogFoodSearch.Rank(Fold(name), query) ?? UnrankedName;

    /// <summary>The name in the language of the query, with the brand when the name does not say it.</summary>
    public static string DisplayName(FoodCatalogCandidate food, bool isRussian = false)
    {
        var name = isRussian && !string.IsNullOrWhiteSpace(food.NameRu) ? food.NameRu : food.Name;
        return string.IsNullOrWhiteSpace(food.BrandName) || Fold(name).Contains(Fold(food.BrandName), StringComparison.Ordinal)
            ? name
            : $"{name}, {food.BrandName}";
    }

    /// <summary>Letters to add, drop, replace or swap with a neighbour to turn one word into the other.</summary>
    private static int EditDistance(string left, string right)
    {
        var distance = new int[left.Length + 1, right.Length + 1];
        for (var i = 0; i <= left.Length; i++) distance[i, 0] = i;
        for (var j = 0; j <= right.Length; j++) distance[0, j] = j;
        for (var i = 1; i <= left.Length; i++)
            for (var j = 1; j <= right.Length; j++)
            {
                var change = distance[i - 1, j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1);
                distance[i, j] = Math.Min(change, Math.Min(distance[i - 1, j], distance[i, j - 1]) + 1);
                if (i > 1 && j > 1 && left[i - 1] == right[j - 2] && left[i - 2] == right[j - 1])
                    distance[i, j] = Math.Min(distance[i, j], distance[i - 2, j - 2] + 1);
            }

        return distance[left.Length, right.Length];
    }
}
