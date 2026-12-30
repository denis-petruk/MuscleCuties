namespace MuscleCuties.Core.Models.Nutrition.Planning;

/// <summary>
/// A side that goes with a meal (fruit, bread, dairy, drink and similar). Its food is a catalog slug;
/// its grams sit on <see cref="Step"/> between <see cref="Min"/> and <see cref="Max"/>.
/// <see cref="Pairs"/> says which dishes it suits: Sweet, Savoury or Any.
/// </summary>
public sealed record PlanSide(
    string Id,
    string Food,
    string Name,
    string NameRu,
    IReadOnlyList<string> Slots,
    float Min,
    float Max,
    float Step,
    string UnitHint,
    string UnitHintRu,
    string Group,
    string Pairs = "Any");
