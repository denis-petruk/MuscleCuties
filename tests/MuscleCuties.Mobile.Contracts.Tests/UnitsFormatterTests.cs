using System.Globalization;
using MuscleCuties.Core.Domain.Profile;
using MuscleCuties.UI.Services.Units;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class UnitsFormatterTests
{
    private const double CanonicalWeightKilograms = 20d;
    private const double CanonicalDistanceKilometres = 5d;

    [Fact]
    public void Metric_example_formats_canonical_lift_and_walk()
    {
        Assert.Equal("20 kg", UnitsFormatter.FormatWeight(CanonicalWeightKilograms, true, 0, CultureInfo.InvariantCulture));
        Assert.Equal("5 km", UnitsFormatter.FormatDistance(CanonicalDistanceKilometres, true, 0, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Imperial_example_converts_to_one_decimal_pounds_and_miles()
    {
        Assert.Equal("44.1 lb", UnitsFormatter.FormatWeight(CanonicalWeightKilograms, false, 1, CultureInfo.InvariantCulture));
        Assert.Equal("3.1 mi", UnitsFormatter.FormatDistance(CanonicalDistanceKilometres, false, 1, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Switching_metric_imperial_and_back_keeps_the_canonical_measurements()
    {
        var metricBefore = (UnitsFormatter.FormatWeight(CanonicalWeightKilograms, true, 0, CultureInfo.InvariantCulture),
            UnitsFormatter.FormatDistance(CanonicalDistanceKilometres, true, 0, CultureInfo.InvariantCulture));
        var imperial = (UnitsFormatter.FormatWeight(CanonicalWeightKilograms, false, 1, CultureInfo.InvariantCulture),
            UnitsFormatter.FormatDistance(CanonicalDistanceKilometres, false, 1, CultureInfo.InvariantCulture));
        var metricAfter = (UnitsFormatter.FormatWeight(CanonicalWeightKilograms, true, 0, CultureInfo.InvariantCulture),
            UnitsFormatter.FormatDistance(CanonicalDistanceKilometres, true, 0, CultureInfo.InvariantCulture));

        Assert.Equal(("20 kg", "5 km"), metricBefore);
        Assert.Equal(("44.1 lb", "3.1 mi"), imperial);
        Assert.Equal(metricBefore, metricAfter);

        var roundTripWeight = UnitsFormatter.FromDisplayWeight(
            UnitsFormatter.ToDisplayWeight(CanonicalWeightKilograms, false), false);
        var roundTripDistance = MeasurementUnits.MilesToKilometres(
            UnitsFormatter.ToDisplayDistance(CanonicalDistanceKilometres, false));
        Assert.Equal(CanonicalWeightKilograms, roundTripWeight, 9);
        Assert.Equal(CanonicalDistanceKilometres, roundTripDistance, 9);
    }

    [Fact]
    public void Negative_decimal_places_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            UnitsFormatter.FormatWeight(CanonicalWeightKilograms, true, -1, CultureInfo.InvariantCulture));
    }
}
