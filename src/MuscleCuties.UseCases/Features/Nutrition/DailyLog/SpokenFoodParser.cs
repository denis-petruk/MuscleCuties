using System.Globalization;
using System.Text.RegularExpressions;

namespace MuscleCuties.UseCases.Features.Nutrition.DailyLog;

/// <summary>What a spoken amount counts.</summary>
public enum SpokenFoodUnit
{
    /// <summary>Things: "two eggs".</summary>
    Count,
    Gram,
    Millilitre,
    Cup,
    Tablespoon,
    Teaspoon,
    /// <summary>"Two slices", "a piece".</summary>
    Slice
}

/// <summary>One food in a phrase: the words to search for and the amount, when one was said and can be measured.</summary>
/// <param name="Query">The food's name as said, without amounts and small talk.</param>
/// <param name="Amount">How much, or null when none was said or its measure has no size, such as "a bowl".</param>
/// <param name="Unit">What the amount counts.</param>
/// <param name="HasVagueAmount">True when an amount was said that cannot be weighed, so she should check it.</param>
public sealed record SpokenFood(string Query, double? Amount, SpokenFoodUnit Unit = SpokenFoodUnit.Count, bool HasVagueAmount = false);

/// <summary>
/// Turns a phrase such as "two eggs and a slice of toast" or "двести грамм курицы и стакан молока" into foods to search
/// for. Fixed word lists only: the same phrase always gives the same foods, and nothing leaves the phone.
/// </summary>
public static partial class SpokenFoodParser
{
    /// <summary>More foods than this in one phrase is a misheard text rather than a meal.</summary>
    public const int MaximumFoods = 12;

    private const double GramsPerOunce = 28.35;
    private const double GramsPerPound = 453.6;

    private static readonly HashSet<string> Separators = Words(", and plus with also then & + и с со плюс ещё еще также потом");

    // Words around a food that are not its name.
    private static readonly HashSet<string> SmallTalk = Words("""
        i i've i'd we had have ate eaten eat drank drink just log add please today some of the my me about around roughly
        я мы съела съел ела ел поела поел выпила выпил пила пил добавь добавить запиши записать пожалуйста сегодня
        мне немного около примерно где-то был была было были
        """);

    // "For breakfast", "на завтрак": the preposition goes only together with the meal.
    private static readonly HashSet<string> MealPrepositions = Words("for at на в");
    private static readonly HashSet<string> Meals = Words("""
        breakfast lunch dinner snack supper brunch завтрак обед ужин перекус полдник завтраке обеде ужине
        """);

    private static readonly Dictionary<string, double> SmallNumbers = Numbers("""
        zero 0 one 1 two 2 three 3 four 4 five 5 six 6 seven 7 eight 8 nine 9 ten 10 eleven 11 twelve 12 thirteen 13
        fourteen 14 fifteen 15 sixteen 16 seventeen 17 eighteen 18 nineteen 19 a 1 an 1
        один 1 одна 1 одно 1 одну 1 два 2 две 2 три 3 четыре 4 пять 5 шесть 6 семь 7 восемь 8 девять 9 десять 10
        одиннадцать 11 двенадцать 12 тринадцать 13 четырнадцать 14 пятнадцать 15 шестнадцать 16 семнадцать 17
        восемнадцать 18 девятнадцать 19 пара 2 пару 2 полтора 1.5 полторы 1.5
        """);

    private static readonly Dictionary<string, double> TensAndHundreds = Numbers("""
        twenty 20 thirty 30 forty 40 fifty 50 sixty 60 seventy 70 eighty 80 ninety 90
        двадцать 20 тридцать 30 сорок 40 пятьдесят 50 шестьдесят 60 семьдесят 70 восемьдесят 80 девяносто 90
        сто 100 двести 200 триста 300 четыреста 400 пятьсот 500 шестьсот 600 семьсот 700 восемьсот 800 девятьсот 900
        """);

    private static readonly Dictionary<string, double> Parts = Numbers("""
        half 0.5 quarter 0.25 ½ 0.5 ¼ 0.25 ¾ 0.75 пол 0.5 половина 0.5 половину 0.5 половинка 0.5 половинку 0.5 четверть 0.25
        """);

    private static readonly Dictionary<string, (SpokenFoodUnit Unit, double Size)> Measures = Measured(
        (SpokenFoodUnit.Gram, 1, "g gr gram grams г гр грамм грамма граммов"),
        (SpokenFoodUnit.Gram, 1000, "kg kilo kilos kilogram kilograms кг кило килограмм килограмма килограммов"),
        (SpokenFoodUnit.Gram, GramsPerOunce, "oz ounce ounces"),
        (SpokenFoodUnit.Gram, GramsPerPound, "lb lbs pound pounds"),
        (SpokenFoodUnit.Millilitre, 1, "ml millilitre millilitres milliliter milliliters мл миллилитр миллилитра миллилитров"),
        (SpokenFoodUnit.Millilitre, 1000, "l litre litres liter liters л литр литра литров"),
        (SpokenFoodUnit.Cup, 1, """
            cup cups glass glasses mug mugs чашка чашки чашек чашку стакан стакана стаканов кружка кружки кружек кружку
            """),
        (SpokenFoodUnit.Tablespoon, 1, "tbsp tablespoon tablespoons spoon spoons spoonful ложка ложки ложек ложку"),
        (SpokenFoodUnit.Teaspoon, 1, "tsp teaspoon teaspoons"),
        (SpokenFoodUnit.Cup, 0.5, "полстакана полчашки"),
        (SpokenFoodUnit.Gram, 500, "полкило"),
        (SpokenFoodUnit.Millilitre, 500, "поллитра пол-литра"),
        (SpokenFoodUnit.Slice, 1, """
            slice slices piece pieces кусок куска кусков кусочек кусочка кусочков ломтик ломтика ломтиков
            """),
        (SpokenFoodUnit.Count, 1, "штука штуки штук штуку шт clove cloves зубчик зубчика зубчиков"),
        (SpokenFoodUnit.Count, 12, "dozen дюжина дюжину"));

    // Amounts nobody can weigh from the word alone: the food is searched and she sets the amount.
    private static readonly HashSet<string> VagueMeasures = Words("""
        bowl bowls plate plates handful handfuls can cans bottle bottles pack packs bag bags portion portions serving servings bit few several
        тарелка тарелки тарелок тарелку миска миски миску банка банки банок банку бутылка бутылки бутылок бутылку пачка
        пачки пачку горсть горсти порция порции порций порцию несколько
        """);

    private static readonly HashSet<string> SpoonKinds = Words("столовая столовые столовых столовую чайная чайные чайных чайную ст ч");
    private static readonly HashSet<string> Percent = Words("% percent процент процента процентов процентное процентный");

    /// <summary>The foods in the phrase, in the order they were said; empty when there is no food in it.</summary>
    public static IReadOnlyList<SpokenFood> Parse(string? phrase)
    {
        if (string.IsNullOrWhiteSpace(phrase))
            return [];

        // "1,200 grams" is twelve hundred in English; in Russian the comma is a decimal point.
        if (!Cyrillic().IsMatch(phrase))
            phrase = ThousandsComma().Replace(phrase, string.Empty);

        var tokens = Token().Matches(phrase.ToLowerInvariant()).Select(match => match.Value).ToList();
        var foods = new List<SpokenFood>();
        var current = new Draft();
        for (var index = 0; index < tokens.Count;)
        {
            var token = tokens[index];
            if (AddsHalf(tokens, index, current, out var used))
            {
                index += used;
                continue;
            }

            if (Separators.Contains(token))
            {
                Close();
                index++;
                continue;
            }

            if (MealPrepositions.Contains(token) && index + 1 < tokens.Count && Meals.Contains(tokens[index + 1]))
            {
                index += 2;
                continue;
            }

            if (TryReadNumber(tokens, index, out var number, out used))
            {
                index += used;
                // "2% milk": the number belongs to the name of the milk, not to how much there was.
                if (index < tokens.Count && Percent.Contains(tokens[index]))
                {
                    index++;
                    continue;
                }

                if (current.HasWords && current.HasAmount) Close();
                current.Amount = number;
                current.IsAmountLast = current.HasWords;
                index += ReadMeasure(tokens, index, current);
                continue;
            }

            if (!SmallTalk.Contains(token) && ReadMeasure(tokens, index, current) is > 0 and var measured)
            {
                index += measured;
                continue;
            }

            index++;
            if (SmallTalk.Contains(token)) continue;
            if (current is { HasWords: true, IsAmountLast: true })
            {
                // "Chicken 200 grams rice": the weight closed the chicken. "Toast two eggs": the count opens the eggs.
                var opensNext = current is { Unit: SpokenFoodUnit.Count, IsVague: false };
                var amount = current.Amount;
                if (opensNext) current.Amount = null;
                Close();
                if (opensNext) current.Amount = amount;
            }

            current.Words.Add(token);
        }

        Close();
        return foods.Take(MaximumFoods).ToList();

        void Close()
        {
            if (current.HasWords)
                foods.Add(new SpokenFood(string.Join(' ', current.Words), current.IsVague ? null : current.Amount,
                    current.Unit, current.IsVague));
            current = new Draft();
        }
    }

    /// <summary>"Two and a half cups", "два с половиной": the joining word is part of the number.</summary>
    private static bool AddsHalf(List<string> tokens, int index, Draft current, out int used)
    {
        used = 0;
        if (current.Amount is null || current.HasWords) return false;
        if (Next(0) == "and" && Next(1) == "a" && Next(2) == "half") used = 3;
        else if (Next(0) == "с" && Next(1) == "половиной") used = 2;
        if (used == 0) return false;
        current.Amount += 0.5;
        // The measure may follow the half: "two and a half cups".
        used += ReadMeasure(tokens, index + used, current);
        return true;

        string? Next(int offset) => index + offset < tokens.Count ? tokens[index + offset] : null;
    }

    private static bool TryReadNumber(List<string> tokens, int index, out double number, out int used)
    {
        number = 0;
        used = 0;
        var token = tokens[index];
        if (char.IsAsciiDigit(token[0]))
        {
            used = 1;
            if (token.Split('/') is [var top, var bottom])
                number = double.Parse(top, CultureInfo.InvariantCulture) / Math.Max(1, double.Parse(bottom, CultureInfo.InvariantCulture));
            else
                number = double.Parse(token.Replace(',', '.'), CultureInfo.InvariantCulture);
            if (index + 1 < tokens.Count && Parts.TryGetValue(tokens[index + 1], out var part) && tokens[index + 1].Length == 1)
            {
                number += part;
                used = 2;
            }

            return true;
        }

        if (Parts.TryGetValue(token, out number))
        {
            used = 1;
            if (index + 1 < tokens.Count && tokens[index + 1] is "a" or "an") used = 2;
            return true;
        }

        // "a couple of eggs", "a half"
        if (token is "a" or "an" && index + 1 < tokens.Count)
        {
            var next = tokens[index + 1];
            if (next == "couple") { number = 2; used = 2; return true; }
            if (Parts.TryGetValue(next, out number)) { used = 2; return true; }
        }

        while (index + used < tokens.Count)
        {
            var word = tokens[index + used];
            if (word == "hundred")
            {
                number = Math.Max(1, number) * 100;
                // "One hundred and fifty": this "and" joins a number, not two foods.
                if (index + used + 2 < tokens.Count && tokens[index + used + 1] == "and" &&
                    (TensAndHundreds.ContainsKey(tokens[index + used + 2]) || SmallNumbers.ContainsKey(tokens[index + used + 2])))
                    used++;
            }
            else if (TensAndHundreds.TryGetValue(word, out var tens)) number += tens;
            else if (SmallNumbers.TryGetValue(word, out var unit))
            {
                number += unit;
                used++;
                if (index + used < tokens.Count && tokens[index + used] == "hundred") continue;
                break;
            }
            else break;
            used++;
        }

        return used > 0;
    }

    /// <summary>Reads a measure at the position into the draft and returns how many words it took.</summary>
    private static int ReadMeasure(List<string> tokens, int index, Draft draft)
    {
        if (index >= tokens.Count || (draft.HasWords && !draft.IsAmountLast)) return 0;
        var used = 0;
        SpokenFoodUnit? spoon = null;
        if (SpoonKinds.Contains(tokens[index]) && index + 1 < tokens.Count &&
            (Measures.TryGetValue(tokens[index + 1], out var next) && next.Unit == SpokenFoodUnit.Tablespoon || tokens[index + 1] == "л"))
        {
            spoon = tokens[index].StartsWith('ч') ? SpokenFoodUnit.Teaspoon : SpokenFoodUnit.Tablespoon;
            used = 1;
        }

        var word = tokens[index + used];
        if (VagueMeasures.Contains(word))
        {
            draft.IsVague = true;
            draft.Amount ??= 1;
            return used + 1;
        }

        if (spoon is null && !Measures.ContainsKey(word)) return 0;
        var (unit, size) = spoon is { } kind ? (kind, 1d) : Measures[word];
        draft.Unit = unit;
        draft.Amount = (draft.Amount ?? 1) * size;
        return used + 1;
    }

    private static HashSet<string> Words(string list) =>
        list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);

    private static Dictionary<string, double> Numbers(string pairs) =>
        pairs.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Chunk(2)
            .ToDictionary(pair => pair[0], pair => double.Parse(pair[1], CultureInfo.InvariantCulture), StringComparer.Ordinal);

    private static Dictionary<string, (SpokenFoodUnit, double)> Measured(params (SpokenFoodUnit Unit, double Size, string Names)[] measures) =>
        measures.SelectMany(measure => Words(measure.Names).Select(name => (name, measure.Unit, measure.Size)))
            .ToDictionary(item => item.name, item => (item.Unit, item.Size), StringComparer.Ordinal);

    // A decimal or a fraction, a word with its hyphens and apostrophes, or a sign that separates foods.
    [GeneratedRegex(@"\d+(?:[.,/]\d+)?|[½¼¾]|\p{L}+(?:[-'’]\p{L}+)*|[,;&+%]", RegexOptions.CultureInvariant)]
    private static partial Regex Token();

    [GeneratedRegex(@"\p{IsCyrillic}", RegexOptions.CultureInvariant)]
    private static partial Regex Cyrillic();

    [GeneratedRegex(@"(?<=(?<![\d.,])[1-9]\d{0,2}(?:,\d{3})*),(?=\d{3}(?!\d))", RegexOptions.CultureInvariant)]
    private static partial Regex ThousandsComma();

    /// <summary>The food being read.</summary>
    private sealed class Draft
    {
        public List<string> Words { get; } = [];
        public double? Amount { get; set; }
        public SpokenFoodUnit Unit { get; set; }
        public bool IsVague { get; set; }
        /// <summary>True when the amount came after the name: "chicken 200 grams".</summary>
        public bool IsAmountLast { get; set; }
        public bool HasWords => Words.Count > 0;
        public bool HasAmount => Amount is not null;
    }
}
