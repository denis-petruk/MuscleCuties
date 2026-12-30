using MuscleCuties.Core.Models.Enums.Nutrition;
using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>One row of today's menu: a planned dish, or a meal that is already in the diary.</summary>
/// <param name="Plan">The plan's card behind the row; null for a meal that did not come from the plan.</param>
/// <param name="Meal">The diary meal behind a finished row, once the day has it.</param>
public sealed record DayMenuRowItem(
    MealType MealType,
    string Title,
    string DetailText,
    string SideText,
    string NoteText,
    TileArt Picture,
    bool IsDone,
    DayMealPlanItem? Plan,
    MealItem? Meal)
{
    /// <summary>True for food eaten next to a planned dish; it stands after the planned meals.</summary>
    public bool IsExtra { get; init; }
    /// <summary>True for the open planned meal the clock points to, so the screen says what to eat next.</summary>
    public bool IsNext { get; init; }
    /// <summary>True when the next meal's time has already passed without it being logged.</summary>
    public bool IsOverdue { get; init; }
    /// <summary>Localized name of the meal, or that this was eaten as well, or that it is the next one.</summary>
    public string MealTypeLabel
    {
        get
        {
            if (IsExtra) return UiTextCatalog.Get("Nutrition_DayMenu_AlsoEaten");
            var name = UiTextCatalog.Get($"Nutrition_MealType_{MealType}");
            if (!IsNext) return name;
            return UiTextCatalog.Format(IsOverdue ? "Nutrition_DayMenu_NotLoggedFormat" : "Nutrition_DayMenu_NextFormat", name);
        }
    }
    /// <summary>True when the dish has something on the side.</summary>
    public bool HasSide => SideText.Length > 0;
    /// <summary>An eaten meal collapses to its name; the rest of the line is for the meal still to eat.</summary>
    public bool ShowsDetail => !IsDone;
    /// <summary>An eaten meal reads as one line: "Breakfast · Mushroom omelette".</summary>
    public bool ShowsFullLine => !IsDone;
    /// <summary>The one line an eaten meal shows.</summary>
    public string CollapsedText => string.Join(" · ", new[] { MealTypeLabel, ShortTitle }.Where(part => part.Length > 0));
    /// <summary>The dish name as the row draws it.</summary>
    public string ShortTitle => LoggedMealName.Short(Title);
    /// <summary>The side is shown only for the next meal, so the later meals stay compact.</summary>
    public bool ShowsSide => IsNext && HasSide;
    /// <summary>True when the last action on the row has something to say.</summary>
    public bool HasNote => NoteText.Length > 0;
    /// <summary>True while the row can be logged with one tap.</summary>
    public bool CanLog => !IsDone && Plan?.CanLog == true;
    /// <summary>True when the check takes the meal out of the diary again.</summary>
    public bool CanUndo => IsDone && Plan?.CanUndoLog == true;
    /// <summary>True when the dish was not saved, so the row offers to try again instead of its plus.</summary>
    public bool CanRetry => !IsDone && Plan?.CanRetryLog == true;
    /// <summary>What the screen reader says for "Try again", which names the dish.</summary>
    public string RetryAccessibilityText => $"{UiTextCatalog.Get("Common_TryAgain")}. {Title}";
    /// <summary>True when the row has its button: a plus to log, or a check once it is done.</summary>
    public bool HasCheck => CanLog && !CanRetry || IsDone || IsSettling;
    /// <summary>True from the tap until the diary has answered, both when the meal goes in and when it is taken out.</summary>
    public bool IsSettling => Plan?.IsSaving == true;
    /// <summary>True once the meal is in the diary for certain; a save still running never looks finished.</summary>
    public bool IsEaten => IsDone && !IsSettling;
    /// <summary>Names the dish across the row's updates, so its own check animates and another dish's does not.</summary>
    public string MarkKey => $"{MealType}|{Title}";
    /// <summary>What the screen reader says for the check.</summary>
    public string CheckAccessibilityText => UiTextCatalog.Format(
        CanLog || !IsDone ? "Nutrition_DayMenu_LogA11yFormat" : CanUndo ? "Nutrition_DayMenu_UndoA11yFormat" : "Nutrition_DayMenu_DoneA11yFormat",
        Title);
    /// <summary>What the screen reader says for the row.</summary>
    public string AccessibilityText => string.Join(". ",
        new[] { MealTypeLabel, Title, DetailText, SideText }.Where(part => part.Length > 0));
}

/// <summary>One ingredient, side or spice of a dish.</summary>
public sealed record DishLine(string Name, string AmountText, string NoteText = "")
{
    /// <summary>True when something is said under the line, such as what to look for on the label.</summary>
    public bool HasNote => NoteText.Length > 0;
    /// <summary>The line as one phrase for the screen reader.</summary>
    public string AccessibilityText => string.Join(", ", new[] { Name, AmountText, NoteText }.Where(part => part.Length > 0));
}

/// <summary>One numbered cooking step.</summary>
public sealed record DishStep(string Number, string Text)
{
    /// <summary>The step as one phrase for the screen reader.</summary>
    public string AccessibilityText => UiTextCatalog.Format("Nutrition_DishDetail_StepA11yFormat", Number, Text);
}

/// <summary>Everything the dish sheet shows for one slot of today's menu.</summary>
public sealed class DishDetailItem
{
    private DishDetailItem(DayMealPlanItem plan, MealSuggestionItem dish, TileArt picture)
    {
        Plan = plan;
        Picture = picture;
        Title = dish.Title;
        Description = dish.ConceptDescription;
        EyebrowText = string.Join(" · ", new[] { plan.MealTypeLabel, dish.MinutesText }.Where(part => part.Length > 0));
        CaloriesText = dish.CaloriesText;
        MacrosText = dish.MacrosText;
        Ingredients = dish.Ingredients;
        Sides = dish.SideLines;
        Spices = dish.SpicesText;
        Steps = ParseSteps(dish.DirectionsText);
    }

    /// <summary>The plan's card behind the sheet.</summary>
    public DayMealPlanItem Plan { get; }
    /// <summary>The dish's picture.</summary>
    public TileArt Picture { get; }
    /// <summary>Meal and time: "Lunch · 25 min".</summary>
    public string EyebrowText { get; }
    /// <summary>Name of the dish.</summary>
    public string Title { get; }
    /// <summary>One line about the dish.</summary>
    public string Description { get; }
    /// <summary>True when the dish has a description.</summary>
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    /// <summary>Calories of the dish with its sides.</summary>
    public string CaloriesText { get; }
    /// <summary>Macros of the dish with its sides.</summary>
    public string MacrosText { get; }
    /// <summary>The foods with grams and, where one fits, a kitchen measure.</summary>
    public IReadOnlyList<DishLine> Ingredients { get; }
    /// <summary>What goes with the dish.</summary>
    public IReadOnlyList<DishLine> Sides { get; }
    /// <summary>True when something goes with the dish.</summary>
    public bool HasSides => Sides.Count > 0;
    /// <summary>The spices on one line.</summary>
    public string Spices { get; }
    /// <summary>True when the dish names spices.</summary>
    public bool HasSpices => Spices.Length > 0;
    /// <summary>The cooking steps.</summary>
    public IReadOnlyList<DishStep> Steps { get; }
    /// <summary>True when the dish has steps.</summary>
    public bool HasSteps => Steps.Count > 0;
    /// <summary>True when the meal is in the diary already.</summary>
    public bool IsDone => Plan.IsAlreadyLogged;
    /// <summary>True while the slot is open, so the sheet offers to log, replace or adjust.</summary>
    public bool IsOpen => !Plan.IsAlreadyLogged;
    /// <summary>"Another dish", or what runs while one is looked for.</summary>
    public string AnotherText => UiTextCatalog.Get(Plan.IsRefreshing ? "Nutrition_DishDetail_Finding" : "Nutrition_DishDetail_Another");

    /// <summary>The sheet's content for a planned dish, or null when the slot has none.</summary>
    public static DishDetailItem? Create(DayMealPlanItem? plan, TileArt picture) =>
        plan?.Suggestion is { } dish ? new DishDetailItem(plan, dish, picture) : null;

    /// <summary>Splits "1. Boil the rice.\n2. ..." into steps; the numbers are drawn on their own.</summary>
    public static IReadOnlyList<DishStep> ParseSteps(string directions)
    {
        ArgumentNullException.ThrowIfNull(directions);
        var lines = directions.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Select((line, index) =>
        {
            var dot = line.IndexOf(". ", StringComparison.Ordinal);
            var text = dot is > 0 and <= 2 && line[..dot].All(char.IsAsciiDigit) ? line[(dot + 2)..] : line;
            return new DishStep((index + 1).ToString(System.Globalization.CultureInfo.CurrentCulture), text);
        }).ToList();
    }
}
