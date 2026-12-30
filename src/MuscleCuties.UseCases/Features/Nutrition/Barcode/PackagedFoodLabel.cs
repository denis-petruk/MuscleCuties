namespace MuscleCuties.UseCases.Features.Nutrition.Barcode;

/// <summary>What an outside product database says about one package. Values are per 100 g, or per 100 ml for a drink.
/// A value the source does not state stays null; nothing is estimated.</summary>
public sealed record PackagedFoodLabel(string? Name, string? Brand)
{
    /// <summary>Energy in kcal.</summary>
    public float? Calories { get; init; }
    /// <summary>Protein in grams.</summary>
    public float? Protein { get; init; }
    /// <summary>Carbohydrate in grams.</summary>
    public float? Carbs { get; init; }
    /// <summary>Fat in grams.</summary>
    public float? Fats { get; init; }
    /// <summary>Fibre in grams.</summary>
    public float? Fiber { get; init; }
    /// <summary>Iron in milligrams.</summary>
    public float? Iron { get; init; }
    /// <summary>Calcium in milligrams.</summary>
    public float? Calcium { get; init; }
    /// <summary>Magnesium in milligrams.</summary>
    public float? Magnesium { get; init; }
    /// <summary>Zinc in milligrams.</summary>
    public float? Zinc { get; init; }
    /// <summary>Potassium in milligrams.</summary>
    public float? Potassium { get; init; }
    /// <summary>Vitamin A in micrograms.</summary>
    public float? VitaminA { get; init; }
    /// <summary>Vitamin B6 in milligrams.</summary>
    public float? VitaminB6 { get; init; }
    /// <summary>Folate in micrograms.</summary>
    public float? Folate { get; init; }
    /// <summary>Vitamin B12 in micrograms.</summary>
    public float? VitaminB12 { get; init; }
    /// <summary>Vitamin C in milligrams.</summary>
    public float? VitaminC { get; init; }
    /// <summary>Vitamin D in micrograms.</summary>
    public float? VitaminD { get; init; }
    /// <summary>One serving in grams (millilitres for a drink), when the label states a usable one.</summary>
    public float? ServingGrams { get; init; }
    /// <summary>True for a product measured in millilitres; its 1 ml is logged as 1 g.</summary>
    public bool IsSoldInMillilitres { get; init; }

    /// <summary>True when the food can be logged as it is: a name, energy and all three macros.</summary>
    public bool IsComplete => Name is not null && Calories is not null && Protein is not null && Carbs is not null && Fats is not null;
}

/// <summary>A public product database that is asked only for a code our own catalog does not know.</summary>
public interface IPackagedFoodSource
{
    /// <summary>The label behind the code, or null when the source does not know the product.</summary>
    /// <exception cref="BarcodeLookupUnavailableException">The source could not answer.</exception>
    Task<PackagedFoodLabel?> FindAsync(string digits, CancellationToken cancellationToken);
}
