using System.Net;
using System.Text.Json;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;

namespace MuscleCuties.Infrastructure.Services.Nutrition;

/// <summary>
/// Asks Open Food Facts (openfoodfacts.org, free, no key) for one product. The request carries the barcode and a generic
/// client name, nothing about the person or the app. The data is under the Open Database License, so the screens that
/// show it name the source.
/// </summary>
public sealed class OpenFoodFactsClient(HttpClient httpClient, Func<bool> prefersRussian, TimeSpan? attemptLimit = null) : IPackagedFoodSource
{
    /// <summary>The client name in every request.</summary>
    public const string UserAgent = "FoodDiary/1.0";

    private const string ProductUrl = "https://world.openfoodfacts.org/api/v2/product/";
    private const int Attempts = 2;
    private static readonly TimeSpan DefaultAttemptLimit = TimeSpan.FromSeconds(5);

    /// <summary>The label behind the code, or null when the product is unknown.</summary>
    public async Task<PackagedFoodLabel?> FindAsync(string digits, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(digits) || !digits.All(char.IsAsciiDigit))
            throw new ArgumentException("A product code has digits only.", nameof(digits));

        Exception? failure = null;
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(attemptLimit ?? DefaultAttemptLimit);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"{ProductUrl}{digits}.json?fields={OpenFoodFactsLabelReader.RequestedFields}");
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var response = await httpClient.SendAsync(request, limit.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return null;
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    throw new BarcodeLookupUnavailableException();
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
                return OpenFoodFactsLabelReader.Read(json, prefersRussian());
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException ||
                                       (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                failure = ex;
            }
        }

        throw new BarcodeLookupUnavailableException(failure!);
    }
}
