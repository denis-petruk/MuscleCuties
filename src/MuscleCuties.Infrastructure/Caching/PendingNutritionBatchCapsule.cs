using System.Globalization;
using System.Text.Json;
using MuscleCuties.UseCases.Features.Nutrition.Diary.Contracts;

namespace MuscleCuties.Infrastructure.Caching;

/// <summary>The exact bounded diary command retained only in the authenticated-encryption pending slot.</summary>
public sealed record PendingNutritionBatchCapsule(Guid RequestId, DateOnly Date, JsonElement Payload)
{
    private static readonly JsonSerializerOptions WireOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Captures the final wire payload before the first explicitly requested send.</summary>
    public static PendingNutritionBatchCapsule Capture(BatchSaveNutritionDiaryEntries request) =>
        new(request.RequestId, request.Date, JsonSerializer.SerializeToElement(request, WireOptions));

    /// <summary>Verifies that the authenticated envelope and wire command refer to the same operation.</summary>
    public void Validate()
    {
        if (RequestId == Guid.Empty || Date == default || Payload.ValueKind != JsonValueKind.Object ||
            !Payload.TryGetProperty("requestId", out var id) || id.ValueKind != JsonValueKind.String ||
            !id.TryGetGuid(out var embeddedId) || embeddedId != RequestId ||
            !Payload.TryGetProperty("date", out var day) || day.ValueKind != JsonValueKind.String ||
            day.GetString() != Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ||
            !Payload.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array ||
            entries.GetArrayLength() is < 1 or > 100)
            throw new InvalidDataException("The protected pending diary command is inconsistent.");
    }
}
