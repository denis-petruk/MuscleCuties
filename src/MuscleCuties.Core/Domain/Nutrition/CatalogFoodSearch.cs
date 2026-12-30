using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Core.Models.Nutrition.Planning;

namespace MuscleCuties.Core.Domain.Nutrition;

/// <summary>
/// Pure search over food names in English and Russian. The shipped catalog is embedded in the app, so typing needs no
/// network. Whole words rank first, so "сыр" lists cheese before "сырая брокколи"; then name prefixes, word prefixes, and
/// matches in the middle of a word.
/// </summary>
public static class CatalogFoodSearch
{
    /// <summary>Shortest query that returns results.</summary>
    public const int MinimumQueryLength = 2;

    private const int NoMatch = int.MaxValue;
    private const int NameStartsWithWords = -2;
    private const int WholeWords = -1;
    private const int NamePrefix = 0;
    private const int FirstWordPrefix = 1;
    private const int WordPrefix = 2;
    private const int MiddleOfWord = 3;
    private const int InflectedWord = 4;
    private const int MinimumStemLength = 3;
    private const int MaximumTrimmedLetters = 2;

    private static readonly Lazy<IReadOnlyList<IndexedFood>> Index = new(() => MealPlanCatalog.EmbeddedFoods
        .Select(food =>
        {
            var kitchen = KitchenFoodNames.Find(food.Slug);
            return new IndexedFood(food, Fold(food.Name), Fold(food.NameRu), Fold(kitchen?.Name), Fold(kitchen?.NameRu));
        }).ToList());

    private static readonly Lazy<Dictionary<string, PlanFood>> BySeedCode = new(() =>
        MealPlanCatalog.EmbeddedFoods.ToDictionary(food => food.SeedCode, StringComparer.Ordinal));

    /// <summary>The catalog foods that match, best first. Either language matches in either app language.</summary>
    public static IReadOnlyList<PlanFood> Search(string? query, int maximumResults)
    {
        var folded = Fold(query);
        if (folded.Length < MinimumQueryLength || maximumResults <= 0)
            return [];

        var found = Matches(folded);
        // "курица" shares only its stem with "куриная", so an empty result is tried again without the ending.
        for (var trimmed = 1; found.Count == 0 && trimmed <= MaximumTrimmedLetters; trimmed++)
            if (TrimRussianEndings(folded, trimmed) is { } stem)
                found = Matches(stem);
        return found.Take(maximumResults).ToList();
    }

    /// <summary>How well a name matches, lower is better, or null when it does not match.</summary>
    public static int? Rank(string? name, string? query)
    {
        var foldedQuery = Fold(query);
        if (foldedQuery.Length < MinimumQueryLength)
            return null;
        var rank = RankFolded(Fold(name), foldedQuery);
        return rank == NoMatch ? null : rank;
    }

    /// <summary>The shipped food with this seed code, or null.</summary>
    public static PlanFood? Find(string? seedCode) =>
        seedCode is not null && BySeedCode.Value.TryGetValue(seedCode, out var food) ? food : null;

    /// <summary>The Russian name of a catalog food, or null when it has none.</summary>
    public static string? RussianName(string? seedCode) =>
        Find(seedCode)?.NameRu is { Length: > 0 } name ? name : null;

    /// <summary>Seed codes of the foods whose Russian name contains the word; empty for a word without Cyrillic.</summary>
    public static string[] SeedCodesWithRussianName(string word)
    {
        var folded = Fold(word);
        return folded.Any(IsCyrillic)
            ? Index.Value.Where(item => item.NameRu.Contains(folded, StringComparison.Ordinal))
                .Select(item => item.Food.SeedCode).ToArray()
            : [];
    }

    /// <summary>Lower case, ё as е, punctuation as single spaces.</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        var letters = text.ToLowerInvariant().Replace('ё', 'е')
            .Select(character => char.IsLetterOrDigit(character) ? character : ' ').ToArray();
        return string.Join(' ', new string(letters).Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static List<PlanFood> Matches(string query) => Index.Value
        .Select(item => (item.Food, Rank: item.AllNames.Min(name => RankFolded(name, query))))
        .Where(match => match.Rank != NoMatch)
        .OrderBy(match => match.Rank)
        .ThenBy(match => match.Food.Name.Length)
        .ThenBy(match => match.Food.Name, StringComparer.OrdinalIgnoreCase)
        .Select(match => match.Food)
        .ToList();

    private static int RankFolded(string name, string query)
    {
        if (name.Length == 0)
            return NoMatch;
        if (name == query || name.StartsWith(query + " ", StringComparison.Ordinal))
            return NameStartsWithWords;

        var words = name.Split(' ');
        var tokens = query.Split(' ');
        if (tokens.All(token => words.Contains(token, StringComparer.Ordinal)))
            return WholeWords;
        if (name.StartsWith(query, StringComparison.Ordinal))
            return NamePrefix;

        var worst = words[0].StartsWith(tokens[0], StringComparison.Ordinal) ? FirstWordPrefix : WordPrefix;
        foreach (var token in tokens)
        {
            if (words.Any(word => word.StartsWith(token, StringComparison.Ordinal)))
                continue;
            if (FoodCatalogRankingRule.Carries(name, token))
                worst = Math.Max(worst, MiddleOfWord);
            else if (words.Any(word => IsSameEnglishWord(word, token)))
                worst = Math.Max(worst, InflectedWord);
            else
                return NoMatch;
        }

        return worst;
    }

    /// <summary>"eggs" finds "egg" without "peas" also finding "peanut".</summary>
    private static bool IsSameEnglishWord(string word, string token) =>
        FoodCatalogRankingRule.NormalizeToken(word) == FoodCatalogRankingRule.NormalizeToken(token);

    /// <summary>Whether a rank means that the name starts with the query.</summary>
    internal static bool IsStartOfName(int rank) => rank is NameStartsWithWords or NamePrefix;

    private static string? TrimRussianEndings(string query, int letters)
    {
        var changed = false;
        var tokens = query.Split(' ').Select(token =>
        {
            if (!token.Any(IsCyrillic) || token.Length - letters < MinimumStemLength)
                return token;
            changed = true;
            return token[..^letters];
        }).ToArray();
        return changed ? string.Join(' ', tokens) : null;
    }

    internal static bool IsCyrillic(char character) => character is >= 'а' and <= 'я';

    private sealed record IndexedFood(PlanFood Food, string Name, string NameRu, string Kitchen, string KitchenRu)
    {
        public string[] AllNames { get; } = [Name, NameRu, Kitchen, KitchenRu];
    }
}
