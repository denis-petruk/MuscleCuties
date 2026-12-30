using System.Globalization;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Models.UI.Nutrition;

/// <summary>A food picked on Add meal with the amount to log. Calories and macros follow the amount as it is typed.</summary>
public sealed partial class PickedFoodItem : ObservableObject
{
    private const float ServingStep = 0.5f;
    private const double LargestAmount = 10_000;
    private readonly QuickMealCardItem _card;
    private readonly string? _slug;
    private readonly float _step;
    private readonly Action _changed;

    [ObservableProperty] private string _amountText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibilityText))]
    private bool _hasAmountError;

    /// <summary>Starts with the card's own portion.</summary>
    public PickedFoodItem(QuickMealCardItem card, string? slug, Action changed)
    {
        ArgumentNullException.ThrowIfNull(card);
        _card = card;
        _slug = slug;
        _changed = changed;
        _step = card.IsInGrams ? HouseholdMeasure.StepGrams(slug) : ServingStep;
        Amount = card.PortionAmount;
        _amountText = Write(Amount);
        DecreaseCommand = new RelayCommand(() => Move(-1));
        IncreaseCommand = new RelayCommand(() => Move(1));
    }

    /// <summary>The diary row this food becomes. A second try after a lost answer writes the same row.</summary>
    public Guid Id { get; } = Guid.NewGuid();
    /// <summary>Identifies the food across the lists of the sheet.</summary>
    public string Key => _card.Key;
    /// <summary>The food's name without its portion.</summary>
    public string Name => _card.FoodName;
    /// <summary>The catalog food behind it, which brings the vitamins and minerals; null for her own meals.</summary>
    public string? CatalogFoodSeedCode => _card.CatalogFoodSeedCode;
    /// <summary>The unit saved in the diary.</summary>
    public string Unit => _card.IsInGrams ? "g" : "serving";
    /// <summary>The unit beside the amount field.</summary>
    public string UnitText => UiTextCatalog.Get(_card.IsInGrams ? "Nutrition_Unit_GramsShort" : "Nutrition_AddMeal_ServingUnit");
    /// <summary>Grams, or servings of a saved meal.</summary>
    public float Amount { get; private set; }
    /// <summary>Calories of the amount.</summary>
    public float Calories => Scale(_card.Calories);
    /// <summary>Protein of the amount.</summary>
    public float Protein => Scale(_card.Protein);
    /// <summary>Carbohydrate of the amount.</summary>
    public float Carbs => Scale(_card.Carbs);
    /// <summary>Fat of the amount.</summary>
    public float Fats => Scale(_card.Fats);
    /// <summary>Calories and protein, after the kitchen measure when the food has one that fits.</summary>
    public string DetailText
    {
        get
        {
            var totals = UiTextCatalog.Format("Nutrition_MealCards_DetailFormat", DisplayFormat.WholeNumber(Calories), DisplayFormat.WholeNumber(Protein));
            var measure = _card.IsInGrams ? HouseholdMeasure.Describe(_slug, Amount) : string.Empty;
            return DisplayFormat.Joined(measure, totals);
        }
    }
    /// <summary>What a screen reader says for the amount field.</summary>
    public string AccessibilityText => HasAmountError
        ? UiTextCatalog.Get("Nutrition_FoodLog_AmountError")
        : UiTextCatalog.Format("Nutrition_AddMeal_AmountA11yFormat", Name, UnitText);
    /// <summary>What a screen reader says for the minus button.</summary>
    public string DecreaseText => UiTextCatalog.Format("Nutrition_AddMeal_LessA11yFormat", Name);
    /// <summary>What a screen reader says for the plus button.</summary>
    public string IncreaseText => UiTextCatalog.Format("Nutrition_AddMeal_MoreA11yFormat", Name);
    /// <summary>What a screen reader says for the remove button.</summary>
    public string RemoveText => UiTextCatalog.Format("Nutrition_AddMeal_RemoveA11yFormat", Name);

    /// <summary>One step less.</summary>
    public RelayCommand DecreaseCommand { get; }
    /// <summary>One step more.</summary>
    public RelayCommand IncreaseCommand { get; }

    /// <summary>Goes to the next whole step, so 118 g becomes 120 g or 110 g.</summary>
    private void Move(int direction)
    {
        var steps = Amount / _step;
        var next = direction > 0 ? MathF.Floor(steps + 0.001f) + 1 : MathF.Ceiling(steps - 0.001f) - 1;
        AmountText = Write(Math.Clamp(next * _step, _step, (float)LargestAmount));
    }

    /// <summary>Follows the typed amount; an unfinished number keeps the last totals and holds back saving.</summary>
    partial void OnAmountTextChanged(string value)
    {
        HasAmountError = !TryRead(value, out var amount);
        if (!HasAmountError)
        {
            Amount = (float)amount;
            OnPropertyChanged(nameof(DetailText));
        }

        _changed();
    }

    private float Scale(float portionValue) => _card.PortionAmount <= 0f ? portionValue : portionValue * Amount / _card.PortionAmount;

    private static string Write(float amount) => amount.ToString("0.##", CultureInfo.CurrentCulture);

    private static bool TryRead(string? text, out double amount) =>
        double.TryParse((text ?? string.Empty).Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) &&
        amount is > 0 and <= LargestAmount;
}
