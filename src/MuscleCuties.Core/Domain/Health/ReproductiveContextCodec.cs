using System.Diagnostics;
using System.Text.Json;

namespace MuscleCuties.Core.Domain.Health;

/// <summary>Encodes the reproductive context for storage, so its values never appear in clear text.</summary>
public static class ReproductiveContextCodec
{
    /// <summary>The stored form of the context.</summary>
    public static string Serialize(ReproductiveContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return $"{{\"Pregnancy\":{(int)context.Pregnancy},\"Contraception\":{(int)context.Contraception}}}";
    }

    /// <summary>Reads the stored form, returning an empty context for a value it cannot read rather than throwing.</summary>
    public static ReproductiveContext Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return ReproductiveContext.Default;

        // Read the pre-PostgreSQL compact form while writing valid JSON for jsonb-backed profiles.
        var parts = raw.Split(':');
        if (parts.Length == 2 && int.TryParse(parts[0], out var legacyPregnancy) &&
            int.TryParse(parts[1], out var legacyContraception))
            return new ReproductiveContext(ParsePregnancy(legacyPregnancy), ParseContraception(legacyContraception));

        try
        {
            using var document = JsonDocument.Parse(raw);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return ReproductiveContext.Default;

            var pregnancyNumber = 0;
            var hasPregnancy = document.RootElement.TryGetProperty("Pregnancy", out var pregnancyElement) &&
                               pregnancyElement.ValueKind == JsonValueKind.Number &&
                               pregnancyElement.TryGetInt32(out pregnancyNumber);
            var contraceptionNumber = 0;
            var hasContraception = document.RootElement.TryGetProperty("Contraception", out var contraceptionElement) &&
                                   contraceptionElement.ValueKind == JsonValueKind.Number &&
                                   contraceptionElement.TryGetInt32(out contraceptionNumber);

            if (!hasPregnancy && !hasContraception)
                return ReproductiveContext.Default;

            var pregnancy = hasPregnancy ? ParsePregnancy(pregnancyNumber) : PregnancyStatus.Unknown;
            var contraception = hasContraception ? ParseContraception(contraceptionNumber) : ContraceptionStatus.Unknown;
            return new ReproductiveContext(pregnancy, contraception);
        }
        catch (JsonException)
        {
            Trace.WriteLine("[ReproductiveContextCodec] Malformed reproductive context JSON; falling back to default.");
            return ReproductiveContext.Default;
        }
    }

    /// <summary>Reads the pregnancy value, treating an unknown one as not pregnant so no load is invented.</summary>
    private static PregnancyStatus ParsePregnancy(int value) => Enum.IsDefined(typeof(PregnancyStatus), value)
        ? (PregnancyStatus)value : PregnancyStatus.Unknown;

    /// <summary>Reads the contraception value, treating an unknown one as unset.</summary>
    private static ContraceptionStatus ParseContraception(int value) => Enum.IsDefined(typeof(ContraceptionStatus), value)
        ? (ContraceptionStatus)value : ContraceptionStatus.Unknown;
}
