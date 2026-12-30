using MuscleCuties.UI.Models.UI.Common;
using MuscleCuties.UI.Services.Formatting;
using MuscleCuties.UseCases.Features.Progress.BodyMeasurements;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class BodyMeasurementRowTests
{
    [Fact]
    public void A_body_measurement_names_its_month_in_words()
    {
        var row = new MeasurementHistoryRow(new BodyMeasurementOutputDto(Guid.NewGuid(), "waist", "none", new DateOnly(2026, 12, 3), 70m, "cm", 70m, 1));
        Assert.Contains(DisplayFormat.Date(new DateOnly(2026, 12, 3)), row.Detail, StringComparison.Ordinal);
        Assert.Matches(@"\p{L}{3}", DisplayFormat.Date(new DateOnly(2026, 12, 3)));
    }
}
