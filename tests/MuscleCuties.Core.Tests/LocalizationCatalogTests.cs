using System.Text.RegularExpressions;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Core.Models.Workout.Planning;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.Core.Tests;

/// <summary>
/// Source-level guards for the single localization catalog. They read the UI sources as text
/// instead of referencing the MAUI project, so they run in the backend gate.
/// </summary>
public class LocalizationCatalogTests
{
    private static readonly string RepoRoot = FindRepositoryRoot();
    private static readonly string UiRoot = Path.Combine(RepoRoot, "src", "MuscleCuties.UI");
    private static readonly string LocalizationDirectory = Path.Combine(UiRoot, "Services", "Localization");

    private static readonly Regex CodeKeyRegex = new(
        @"UiTextCatalog\.(?:Get|Format)\(\s*""([^""]+)""", RegexOptions.Compiled);

    private static readonly Regex XamlKeyRegex = new(
        @"loc:LocalizedText\s+([A-Za-z0-9_]+)", RegexOptions.Compiled);

    private static readonly Regex FormatArgumentRegex = new(
        @"\{\d+(?::[^}]*)?\}", RegexOptions.Compiled);

    private static readonly Regex PluralKeyRegex = new(
        @"UiTextCatalog\.FormatPlural\(\s*""([^""]+)""", RegexOptions.Compiled);

    private static readonly Regex PluralConverterKeyRegex = new(
        @"(?:PluralCountConverter[^>]*?ConverterParameter=([A-Za-z0-9_]+))|(?:ConverterParameter=([A-Za-z0-9_]+)[^>]*?PluralCountConverter)",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex LocalizedFormatConverterKeyRegex = new(
        @"Converter=\{(?:StaticResource|DynamicResource)\s+LocalizedFormatConverter\}[^""]*?ConverterParameter=([A-Za-z0-9_]+)",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex CatalogEntryRegex = new(
        @"\[""(?<key>[^""]+)""\]\s*=\s*(?<value>""(?:[^""\\]|\\.)*"")",
        RegexOptions.Compiled | RegexOptions.Singleline);

    [Fact]
    public void Food_is_counted_in_whole_grams_and_a_number_never_parts_from_its_unit()
    {
        foreach (var catalog in new[] { ReadEnglishCatalog(), ReadRussianCatalog() })
            foreach (var key in new[] { "Nutrition_Format_Grams", "Nutrition_Format_GramsShort", "Nutrition_Format_Macros", "Nutrition_Format_EatenOfGoal" })
                Assert.DoesNotContain(":N1}", catalog[key], StringComparison.Ordinal);

        var source = File.ReadAllText(Path.Combine(LocalizationDirectory, "UiTextCatalog.cs"));
        var rule = Regex.Match(source, @"GeneratedRegex\(\s*@""(?<rule>(?:[^""]|"""")+)""\)\]\s*private static partial [\w.]+ UnitGap\(\)").Groups["rule"].Value;
        Assert.NotEmpty(rule);
        Assert.Equal("{0}_kcal · {1}_g protein", Regex.Replace("{0} kcal · {1} g protein", rule, "_"));
        Assert.Equal("{0}_ккал · {1}_г белка", Regex.Replace("{0} ккал · {1} г белка", rule, "_"));
        Assert.Equal("27_min, 5 minutes", Regex.Replace("27 min, 5 minutes", rule, "_"));
        // Applied to both languages, and to the sentences that arrive from the server.
        Assert.Equal(2, Regex.Matches(source, @"\[key\] = KeepUnitsTogether\(text\)").Count);
        Assert.Contains("KeepUnitsTogether(TranslateText(english))",
            File.ReadAllText(Path.Combine(LocalizationDirectory, "UiTextCatalog.RuntimeText.cs")), StringComparison.Ordinal);
    }

    [Fact]
    public void Back_is_a_drawn_arrow_and_the_paused_figure_is_named_as_workout_time()
    {
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        Assert.DoesNotContain(english.Concat(russian), entry => entry.Value.Contains('\u2039'));
        Assert.Equal("Workout time · your sets are saved", english["Workout_Bloom_PausedMeta"].Trim('"'));
        Assert.Equal("Время тренировки · подходы сохранены", russian["Workout_Bloom_PausedMeta"].Trim('"'));
        Assert.Equal("Replace this plan?", english["Workout_Replace_Question"].Trim('"'));
        Assert.Equal("Заменить план?", russian["Workout_Replace_Question"].Trim('"'));
        Assert.Equal("Start light and find a manageable load.", english["Workout_Generation_StartLight"].Trim('"'));
        Assert.Equal("Начните с лёгкой нагрузки и найдите комфортный вес.", russian["Workout_Generation_StartLight"].Trim('"'));
    }

    [Theory]
    [InlineData("One", 1, "1 strength session per week", "1 силовая тренировка в неделю")]
    [InlineData("Few", 3, "3 strength sessions per week", "3 силовые тренировки в неделю")]
    [InlineData("Many", 0, "0 strength sessions per week", "0 силовых тренировок в неделю")]
    [InlineData("Many", 11, "11 strength sessions per week", "11 силовых тренировок в неделю")]
    public void Chosen_strength_summary_reuses_each_existing_locale_count(
        string suffix, int count, string en, string ru)
    {
        const string countKey = "Workout_Generation_WeeklySummarySessions";
        const string key = "Workout_Generation_ChosenStrengthSummary";
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        var sessionKey = countKey + suffix + "Format";
        Assert.Equal("Style: " + en, string.Format(english[key].Trim('"'), "Style", string.Format(english[sessionKey].Trim('"'), count)));
        Assert.Equal("Стиль: " + ru, string.Format(russian[key].Trim('"'), "Стиль", string.Format(russian[sessionKey].Trim('"'), count)));
        var model = Path.Combine(UiRoot, "ViewModels", "Workout", "StrengthPlanGenerationViewModel.cs");
        var code = File.ReadAllText(model);
        Assert.Contains("UiTextCatalog.FormatPlural(\"Workout_Generation_WeeklySummarySessions\", StrengthPreviewSessions.Count)", code);
    }

    [Fact]
    public void Exercise_targets_are_plain_words_without_the_RIR_term()
    {
        foreach (var key in new[] { "Workout_Session_TargetRangeFormat", "Workout_Session_TargetExactFormat" })
        {
            Assert.DoesNotContain("RIR", ReadEnglishCatalog()[key], StringComparison.Ordinal);
            Assert.DoesNotContain("RIR", ReadRussianCatalog()[key], StringComparison.Ordinal);
        }
        Assert.Contains("stop with {0} reps left", ReadEnglishCatalog()["Workout_Session_RepsLeftManyFormat"], StringComparison.Ordinal);
        Assert.Contains("в запасе {0} повторений", ReadRussianCatalog()["Workout_Session_RepsLeftManyFormat"], StringComparison.Ordinal);
    }

    [Fact]
    public void The_record_of_a_workout_speaks_in_plain_words()
    {
        string[] jargon = ["RPE", "RIR", "РПЭ", "РПП", "РУП", "#{0}", "№", "Breakdown", "Perceived", "aggregate"];
        foreach (var catalog in new[] { ReadEnglishCatalog(), ReadRussianCatalog() })
            foreach (var (key, text) in catalog.Where(entry =>
                         entry.Key.StartsWith("Workout_History_", StringComparison.Ordinal) ||
                         entry.Key.StartsWith("Workout_Bloom_Summary", StringComparison.Ordinal) ||
                         entry.Key.StartsWith("Workout_Session_SummaryEffort", StringComparison.Ordinal)))
                foreach (var word in jargon)
                    Assert.False(text.Contains(word, StringComparison.Ordinal), $"{key}: {text}");
    }

    [Theory]
    [InlineData("Workout_Session_TargetSets", "{0} set", "{0} sets", "{0} подход", "{0} подхода", "{0} подходов")]
    [InlineData("Workout_Session_RepsLeft", "stop with {0} rep left", "stop with {0} reps left", "в запасе {0} повторение", "в запасе {0} повторения", "в запасе {0} повторений")]
    [InlineData("Workout_Session_Reps", "{0} rep", "{0} reps", "{0} повторение", "{0} повторения", "{0} повторений")]
    [InlineData("Workout_History_Sets", "{0} set", "{0} sets", "{0} подход", "{0} подхода", "{0} подходов")]
    [InlineData("Workout_Bloom_SummaryDone", "{0} exercise done", "{0} exercises done", "Сделано {0} упражнение", "Сделано {0} упражнения", "Сделано {0} упражнений")]
    [InlineData("Workout_Bloom_WeekCount", "{0} session", "{0} sessions", "{0} тренировка", "{0} тренировки", "{0} тренировок")]
    [InlineData("Workout_Label_Exercises", "exercise", "exercises", "упражнение", "упражнения", "упражнений")]
    [InlineData("Workout_Label_Sets", "set", "sets", "подход", "подхода", "подходов")]
    [InlineData("Workout_Label_Minutes", "minute", "minutes", "минута", "минуты", "минут")]
    [InlineData("Workout_Label_StopExercises", "exercise", "exercises", "упр.", "упр.", "упр.")]
    [InlineData("Workout_Label_StopSets", "set", "sets", "подх.", "подх.", "подх.")]
    [InlineData("Workout_Heading_Exercises", "Exercise", "Exercises", "Упражнение", "Упражнения", "Упражнений")]
    [InlineData("Workout_Heading_Sets", "Set", "Sets", "Подход", "Подхода", "Подходов")]
    public void Workout_counts_have_every_plural_form(
        string key, string one, string many, string ruOne, string ruFew, string ruMany)
    {
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        Assert.Equal(one, english[key + "OneFormat"].Trim('"'));
        Assert.Equal(many, english[key + "ManyFormat"].Trim('"'));
        Assert.Equal(ruOne, russian[key + "OneFormat"].Trim('"'));
        Assert.Equal(ruFew, russian[key + "FewFormat"].Trim('"'));
        Assert.Equal(ruMany, russian[key + "ManyFormat"].Trim('"'));
    }

    [Fact]
    public void Ready_session_cards_never_show_a_settings_label_as_the_equipment()
    {
        foreach (var file in new[] { "Workout/WorkoutViewModel.cs", "Dashboard/DashboardViewModel.cs" })
            Assert.DoesNotContain("Profile_WorkoutPrefs_AvailableEquipment",
                File.ReadAllText(Path.Combine(UiRoot, "ViewModels", file)), StringComparison.Ordinal);
    }

    [Fact]
    public void Catalogs_do_not_repeat_a_key()
    {
        var duplicates = new List<string>();
        foreach (var (prefix, excludedFileName) in new (string Prefix, string? ExcludedFileName)[]
                 {
                     ("UiTextCatalog", "UiTextCatalog.RuntimeText.cs"),
                     ("RussianUiText", null),
                 })
        {
            var keys = new List<string>();
            foreach (var file in Directory.GetFiles(LocalizationDirectory, $"{prefix}*.cs"))
            {
                if (excludedFileName is not null &&
                    string.Equals(Path.GetFileName(file), excludedFileName, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (Match match in CatalogEntryRegex.Matches(File.ReadAllText(file)))
                    keys.Add(match.Groups["key"].Value);
            }

            duplicates.AddRange(keys.GroupBy(key => key, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => $"{prefix}: {group.Key} ({group.Count()} entries)"));
        }

        Assert.True(
            duplicates.Count == 0,
            $"Found {duplicates.Count} key(s) assigned more than once:\n" + string.Join("\n", duplicates));
    }

    [Fact]
    public void English_and_russian_catalogs_have_the_same_keys()
    {
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();

        var missingInRussian = english.Keys.Except(russian.Keys, StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal).ToArray();
        var missingInEnglish = russian.Keys.Except(english.Keys, StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.Ordinal).ToArray();

        Assert.True(
            missingInRussian.Length == 0 && missingInEnglish.Length == 0,
            $"Catalog key sets differ. Missing in Russian: {string.Join(", ", missingInRussian)}. " +
            $"Missing in English: {string.Join(", ", missingInEnglish)}.");
    }

    [Fact]
    public void English_and_russian_format_arguments_match()
    {
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        var mismatches = new List<string>();

        foreach (var (key, englishValue) in english)
        {
            if (!russian.TryGetValue(key, out var russianValue))
                continue;

            var englishArguments = FormatArguments(englishValue);
            var russianArguments = FormatArguments(russianValue);
            if (!englishArguments.SequenceEqual(russianArguments, StringComparer.Ordinal))
            {
                mismatches.Add(
                    $"{key}: EN [{string.Join(", ", englishArguments)}] / RU [{string.Join(", ", russianArguments)}]");
            }
        }

        Assert.True(
            mismatches.Count == 0,
            $"Found {mismatches.Count} key(s) with mismatched format arguments:\n" +
            string.Join("\n", mismatches));
    }

    [Fact]
    public void Every_plural_key_family_has_all_three_forms()
    {
        var catalog = ReadEnglishCatalog();
        var bases = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var file in EnumerateUiFiles("*.cs"))
            foreach (Match match in PluralKeyRegex.Matches(File.ReadAllText(file)))
                bases.Add(match.Groups[1].Value);

        foreach (var file in EnumerateUiFiles("*.xaml"))
            foreach (Match match in PluralConverterKeyRegex.Matches(File.ReadAllText(file)))
                bases.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);

        var missing = (from baseKey in bases
            from suffix in new[] { "OneFormat", "FewFormat", "ManyFormat" }
            where !catalog.ContainsKey(baseKey + suffix)
            select baseKey + suffix).ToArray();

        Assert.True(bases.Count > 0, "No plural key family was found, so this guard is not testing anything.");
        Assert.True(
            missing.Length == 0,
            $"Found {missing.Length} plural key(s) missing from the catalog:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Every_code_key_literal_exists_in_the_catalog()
    {
        var catalog = ReadEnglishCatalog();
        var missing = new List<string>();

        foreach (var file in EnumerateUiFiles("*.cs"))
        {
            foreach (Match match in CodeKeyRegex.Matches(File.ReadAllText(file)))
            {
                var key = match.Groups[1].Value;
                if (!catalog.ContainsKey(key))
                    missing.Add($"{Path.GetRelativePath(RepoRoot, file)}: {key}");
            }
        }

        Assert.True(
            missing.Count == 0,
            $"Found {missing.Count} UiTextCatalog.Get/Format key literal(s) missing from the catalog:\n" +
            string.Join("\n", missing));
    }

    [Fact]
    public void Every_xaml_localized_format_parameter_exists_in_the_catalog()
    {
        var catalog = ReadEnglishCatalog();
        var missing = new List<string>();
        var found = 0;

        foreach (var file in EnumerateUiFiles("*.xaml"))
        {
            foreach (Match match in LocalizedFormatConverterKeyRegex.Matches(File.ReadAllText(file)))
            {
                found++;
                var key = match.Groups[1].Value;
                if (!catalog.ContainsKey(key))
                    missing.Add($"{Path.GetRelativePath(RepoRoot, file)}: {key}");
            }
        }

        Assert.True(found > 0, "No LocalizedFormatConverter key was found, so this guard is not testing anything.");
        Assert.True(
            missing.Count == 0,
            $"Found {missing.Count} LocalizedFormatConverter parameter(s) missing from the catalog:\n" +
            string.Join("\n", missing));
    }

    [Fact]
    public void Every_xaml_localized_key_exists_in_the_catalog()
    {
        var catalog = ReadEnglishCatalog();
        var missing = new List<string>();

        foreach (var file in EnumerateUiFiles("*.xaml"))
        {
            foreach (Match match in XamlKeyRegex.Matches(File.ReadAllText(file)))
            {
                var key = match.Groups[1].Value;
                if (!catalog.ContainsKey(key))
                    missing.Add($"{Path.GetRelativePath(RepoRoot, file)}: {key}");
            }
        }

        Assert.True(
            missing.Count == 0,
            $"Found {missing.Count} XAML localization key(s) missing from the catalog:\n" +
            string.Join("\n", missing));
    }

    [Theory]
    [InlineData("DefaultsApplied")]
    [InlineData("WeeklySequenceReduced")]
    [InlineData("PartialMovementCoverage")]
    [InlineData("StrengthDaysReduced")]
    [InlineData("FewerThanTwoDeliveredOccurrences")]
    [InlineData("InsufficientDeliveredDirectWork")]
    [InlineData("MissingReviewedAttribution")]
    [InlineData("BelowVolumeTarget")]
    [InlineData("SelectedActivityFocus")]
    [InlineData("GoalStrength")]
    [InlineData("GoalFatLoss")]
    [InlineData("GoalMuscleTone")]
    [InlineData("GoalMaintainHealth")]
    [InlineData("GoalPriorityLimited")]
    public void Weekly_reason_code_has_paired_localized_text_and_mapper_entry(string code)
    {
        var key = "Workout_Generation_Reason_" + code;
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        Assert.True(english.TryGetValue(key, out var englishText), $"Missing English text for {key}");
        Assert.True(russian.TryGetValue(key, out var russianText), $"Missing Russian text for {key}");
        Assert.NotEmpty(englishText!);
        Assert.NotEqual(englishText, russianText);
        Assert.Matches("[А-Яа-я]", russianText!);
        var mapperSource = File.ReadAllText(
            Path.Combine(UiRoot, "ViewModels", "Workout", "StrengthPlanReasonTexts.cs"));
        Assert.Contains($"\"{code}\" => \"{key}\"", mapperSource);
    }

    // Server English shown on the Today and Train Ready cards (the dashboard and plan overview stores) resolves to
    // Russian the way the client looks it up: the runtime map, the seeded-copy map, then an authored catalog text.
    [Theory]
    [InlineData("Rest & Mobility")]
    [InlineData("Rest & Recovery")]
    [InlineData("Active Recovery")]
    [InlineData("Recovery")]
    [InlineData("Rest day")]
    [InlineData("Recovery day")]
    [InlineData("Low")]
    [InlineData("Moderate")]
    [InlineData("30 min")]
    [InlineData("45-60 min")]
    [InlineData("Scheduled for today")]
    [InlineData("Strength Focus")]
    [InlineData("Rest Focus")]
    [InlineData("Strength")]
    [InlineData("Rolling plan")]
    [InlineData("Rolling plan session")]
    public void Ready_surface_server_text_resolves_to_russian(string english)
    {
        var exactMaps = new[] { "UiTextCatalog.RuntimeText.cs", "SeededCopyRussianText.cs" }
            .SelectMany(file => CatalogEntryRegex.Matches(File.ReadAllText(Path.Combine(LocalizationDirectory, file))))
            .Where(match => match.Groups["key"].Value == english)
            .Select(match => match.Groups["value"].Value);
        var russianCatalog = ReadRussianCatalog();
        var authored = ReadEnglishCatalog()
            .Where(pair => pair.Value == $"\"{english}\"" && russianCatalog.ContainsKey(pair.Key))
            .Select(pair => russianCatalog[pair.Key]);
        var russian = exactMaps.Concat(authored).FirstOrDefault();
        Assert.True(russian is not null, $"No Russian for server text \"{english}\"");
        Assert.Matches("[А-Яа-я]", russian!);
    }

    // The workout's "last time" hint is built by the server; the first matching runtime pattern translates it.
    [Theory]
    [InlineData("Last 2.5 kg with 2 x 8", "В прошлый раз: 2.5 кг, 2 × 8")]
    [InlineData("Last Bodyweight with 3 x 10", "В прошлый раз: собственный вес, 3 × 10")]
    [InlineData("Last Band resistance with 3 x 12", "В прошлый раз: резинка, 3 × 12")]
    public void Last_time_hint_resolves_to_russian(string english, string expected)
    {
        var source = File.ReadAllText(Path.Combine(LocalizationDirectory, "UiTextCatalog.RuntimeText.cs"));
        var russian = Regex.Matches(source, "NewRuntimePattern\\(\"(Last [^\"]+)\", \"([^\"]+)\"\\)")
            .Select(pattern => (
                Match: Regex.Match(english,
                    "^" + string.Join("(.+?)", Regex.Split(pattern.Groups[1].Value, @"\{\d+\}").Select(Regex.Escape)) + "$"),
                Format: pattern.Groups[2].Value))
            .Where(candidate => candidate.Match.Success)
            .Select(candidate => string.Format(candidate.Format,
                candidate.Match.Groups.Cast<Group>().Skip(1).Select(group => (object)group.Value).ToArray()))
            .FirstOrDefault();
        Assert.Equal(expected, russian);
    }

    // The Train injury banner (GET /workouts/injuries/impact) sends its summary as server English built from the
    // site, the stored status and the blocked count; in Russian no English part may remain.
    [Theory]
    [InlineData("Foot (Acute) -- 3 exercises blocked")]
    [InlineData("Foot (acute) -- 12 exercises blocked")]
    [InlineData("Low back (Recovering)")]
    [InlineData("Knee (Acute), Shoulder (Recovering), Wrist (Acute), Hip (Recovering), Neck (Acute), Ankle (Recovering) -- 7 exercises blocked")]
    public void Injury_banner_summary_resolves_to_russian(string english)
    {
        var blockedFormat = ReadRussianCatalog()["Workout_Page_InjuryBlockedCountFormat"][1..^1];
        var translated = InjurySummaryText.TryTranslate(english, text => FindRussian(text) ?? text, blockedFormat, out var russian);
        Assert.True(translated, $"Injury summary not recognised: \"{english}\"");
        Assert.DoesNotMatch("[A-Za-z]", russian);
        Assert.Matches("[А-Яа-я]", russian);
    }

    // Every activity an injury can block reaches the same banner as its enum name and needs a Russian text.
    [Fact]
    public void Injury_blocked_activity_names_resolve_to_russian()
    {
        var names = Enum.GetValues<InjuryFlag>().Where(site => site != InjuryFlag.None)
            .SelectMany(site => new[] { InjuryStatus.Acute, InjuryStatus.Recovering }.SelectMany(status =>
                InjuryActivityRestrictionRule.GetBlockedActivities([new Injury(site, status, new DateOnly(2026, 1, 1))])))
            .Select(activity => activity.ToString())
            .Distinct()
            .ToList();
        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, name => FindRussian(name) is null);
    }

    [Fact]
    public void Training_response_keys_exist_in_english_and_russian_with_required_arguments()
    {
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        var requiredArguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Workout_Session_AdjustmentReturn"] = [],
            ["Workout_Session_AdjustmentRecovery"] = [],
            ["Workout_Session_AdjustmentSetsFormat"] = ["{0}", "{1}"],
            ["Workout_Recommendation_Calibration"] = [],
            ["Workout_Recommendation_Hold"] = [],
            ["Workout_Recommendation_Earned"] = [],
            ["Workout_Recommendation_Reduce"] = [],
            ["Workout_Recommendation_AddSet"] = ["{0}", "{1}"],
            ["Workout_Recommendation_ReturnReduce"] = ["{0}", "{1}"],
            ["Workout_Recommendation_Restore"] = ["{0}", "{1}"],
            ["Workout_Recommendation_RecoveryReduce"] = ["{0}", "{1}"],
            ["Workout_Recommendation_SystemicRecovery"] = ["{0}", "{1}"],
            ["Workout_Recommendation_OptionalPersonalSuggestion"] = [],
            ["Workout_Recommendation_LoadFormat"] = ["{0}"],
            ["Workout_Recommendation_EffortRangeFormat"] = ["{0}", "{1}"],
            ["Workout_Recommendation_EffortSingleFormat"] = ["{0}"],
            ["Workout_Generation_SlotSetsChangeFormat"] = ["{0}", "{1}"]
        };
        foreach (var (key, expectedArguments) in requiredArguments)
        {
            Assert.True(english.TryGetValue(key, out var englishText), $"Missing English text for {key}");
            Assert.True(russian.TryGetValue(key, out var russianText), $"Missing Russian text for {key}");
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty English text for {key}");
            Assert.False(string.IsNullOrWhiteSpace(russianText), $"Empty Russian text for {key}");
            Assert.NotEqual(englishText, russianText);
            Assert.Matches("[А-Яа-я]", russianText!);
            Assert.Equal(FormatArguments(englishText!), FormatArguments(russianText!));
            Assert.Equal(expectedArguments, FormatArguments(englishText!));
        }
    }

    [Fact]
    public void Rolling_plan_outcome_and_reason_keys_exist_in_english_and_russian_with_arguments()
    {
        var english = ReadEnglishCatalog();
        var russian = ReadRussianCatalog();
        var requiredArguments = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Workout_Rolling_Outcome_Ready"] = [],
            ["Workout_Rolling_Outcome_Adapted"] = [],
            ["Workout_Rolling_Outcome_Rest"] = [],
            ["Workout_Rolling_Outcome_Unsolved"] = [],
            ["Workout_Rolling_Outcome_Retry"] = [],
            ["Workout_Rolling_StatusFormat"] = ["{0}", "{1}"],
            ["Workout_Rolling_Reason_StaleEvidence"] = [],
            ["Workout_Rolling_Reason_StaleCatalog"] = [],
            ["Workout_Rolling_Reason_StalePlan"] = [],
            ["Workout_Rolling_Reason_SafetyReview"] = [],
            ["Workout_Rolling_Reason_NoEligibleContent"] = [],
            ["Workout_Rolling_Reason_AccountChanged"] = [],
            ["Workout_Rolling_Reason_General"] = [],
            ["Workout_Session_AccountChanged"] = []
        };
        foreach (var (key, expectedArguments) in requiredArguments)
        {
            Assert.True(english.TryGetValue(key, out var englishText), $"Missing English text for {key}");
            Assert.True(russian.TryGetValue(key, out var russianText), $"Missing Russian text for {key}");
            Assert.False(string.IsNullOrWhiteSpace(englishText), $"Empty English text for {key}");
            Assert.False(string.IsNullOrWhiteSpace(russianText), $"Empty Russian text for {key}");
            // A pattern that only joins two sentences has no words to translate.
            if (Regex.IsMatch(englishText!, "[A-Za-z]"))
            {
                Assert.NotEqual(englishText, russianText);
                Assert.Matches("[А-Яа-я]", russianText!);
            }

            Assert.Equal(FormatArguments(englishText!), FormatArguments(russianText!));
            Assert.Equal(expectedArguments, FormatArguments(englishText!));
        }
    }

    // Resolves server English the way the client does: the runtime and seeded-copy maps, then an authored text.
    // Sentences from these files reach the screen as written, so each needs Russian: a new one fails here.
    [Theory]
    [InlineData("MuscleCuties.Core/Domain/Auth/AuthInputValidator.cs")]
    [InlineData("MuscleCuties.Core/Domain/Onboarding/OnboardingValidationRule.cs")]
    [InlineData("MuscleCuties.Infrastructure/Account/SignIn/AppleSignInMessages.cs")]
    [InlineData("MuscleCuties.Infrastructure/Account/SignIn/CloudAccountSignInStore.cs")]
    [InlineData("MuscleCuties.Infrastructure/Cloud/CloudOnboardingQuizStore.cs")]
    [InlineData("MuscleCuties.Infrastructure/Cloud/CloudProfilePersonalInfoStore.cs")]
    [InlineData("MuscleCuties.Infrastructure/Cloud/CloudRegistrationOtpGateway.cs")]
    [InlineData("MuscleCuties.UI/Services/Auth/AppleSignInService.cs")]
    [InlineData("MuscleCuties.UI/Services/Auth/PlatformAccountSignInAdapter.cs")]
    [InlineData("MuscleCuties.UI/ViewModels/Profile/ProfilePersonalInfoViewModel.cs")]
    [InlineData("MuscleCuties.UseCases/Features/Profile/Feedback/ProfileFeedbackUseCase.cs")]
    public void User_facing_messages_have_russian(string file)
    {
        var sentences = File.ReadLines(Path.Combine(RepoRoot, "src", file))
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) &&
                           !line.Contains("Trace.", StringComparison.Ordinal))
            .SelectMany(line => Regex.Matches(line, "\"([A-Z{][^\"]* [^\"]*[.?!])\""))
            // An interpolated value stands in as a number, which every pattern accepts.
            .Select(match => Regex.Replace(match.Groups[1].Value, @"\{[^}]*\}", "1"))
            .ToArray();

        Assert.NotEmpty(sentences);
        Assert.Empty(sentences.Where(sentence => !HasRussian(sentence)).ToArray());
    }

    // The password-change refusals are written by the server and shown by the app as they arrive.
    [Theory]
    [InlineData("Current password is incorrect.")]
    [InlineData("Account not found.")]
    [InlineData("Please provide a valid new password.")]
    public void Server_password_message_has_russian(string english)
    {
        Assert.Contains($"\"{english}\"", File.ReadAllText(
            Path.Combine(RepoRoot, "services", "MuscleCuties.Server", "ApiApplication.cs")), StringComparison.Ordinal);
        Assert.True(HasRussian(english), english);
    }

    private static bool HasRussian(string english)
    {
        if (FindRussian(english) is { } exact)
            return Regex.IsMatch(exact, "[А-Яа-я]");
        var source = File.ReadAllText(Path.Combine(LocalizationDirectory, "UiTextCatalog.RuntimeText.cs"));
        return Regex.Matches(source, "RuntimePattern\\(\"([^\"]+)\",\\s*\"([^\"]+)\"\\)").Any(pattern =>
            Regex.IsMatch(pattern.Groups[2].Value, "[А-Яа-я]") &&
            Regex.IsMatch(english,
                "^" + string.Join("(.+?)", Regex.Split(pattern.Groups[1].Value, @"\{\d+\}").Select(Regex.Escape)) + "$"));
    }

    private static string? FindRussian(string english)
    {
        var exact = new[] { "UiTextCatalog.RuntimeText.cs", "SeededCopyRussianText.cs" }
            .SelectMany(file => CatalogEntryRegex.Matches(File.ReadAllText(Path.Combine(LocalizationDirectory, file))))
            .FirstOrDefault(match => match.Groups["key"].Value == english);
        if (exact is not null)
            return exact.Groups["value"].Value[1..^1];
        var russian = ReadRussianCatalog();
        var key = ReadEnglishCatalog()
            .FirstOrDefault(pair => pair.Value == $"\"{english}\"" && russian.ContainsKey(pair.Key)).Key;
        return key is null ? null : russian[key][1..^1];
    }

    private static Dictionary<string, string> ReadEnglishCatalog() =>
        ReadCatalog("UiTextCatalog", excludedFileName: "UiTextCatalog.RuntimeText.cs");

    private static Dictionary<string, string> ReadRussianCatalog() =>
        ReadCatalog("RussianUiText", excludedFileName: null);

    private static Dictionary<string, string> ReadCatalog(string filePrefix, string? excludedFileName)
    {
        var catalog = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var file in Directory.GetFiles(LocalizationDirectory, $"{filePrefix}*.cs"))
        {
            if (excludedFileName is not null &&
                string.Equals(Path.GetFileName(file), excludedFileName, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (Match match in CatalogEntryRegex.Matches(File.ReadAllText(file)))
                catalog[match.Groups["key"].Value] = match.Groups["value"].Value;
        }

        return catalog;
    }

    private static string[] FormatArguments(string value) =>
        FormatArgumentRegex.Matches(value)
            .Select(match => match.Value)
            .OrderBy(argument => argument, StringComparer.Ordinal)
            .ToArray();

    private static IEnumerable<string> EnumerateUiFiles(string pattern) =>
        Directory.EnumerateFiles(UiRoot, pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                           !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"));

    private static string FindRepositoryRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current))
        {
            if (File.Exists(Path.Combine(current, "MuscleCuties.sln")) ||
                Directory.Exists(Path.Combine(current, ".git")))
            {
                return current;
            }
            current = Directory.GetParent(current)?.FullName;
        }

        throw new InvalidOperationException(
            $"Could not locate repository root starting from '{AppContext.BaseDirectory}'.");
    }
}
