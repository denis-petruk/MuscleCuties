using System.Net;
using MuscleCuties.Core.Domain.Nutrition;
using MuscleCuties.Infrastructure.Services.Nutrition;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.Barcode.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Overview.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace MuscleCuties.Core.Tests.Nutrition;

/// <summary>Barcodes our catalog does not know, answered by Open Food Facts. The answers were recorded on 2026-12-22.</summary>
public sealed class OpenFoodFactsBarcodeTests(ITestOutputHelper output)
{
    private const string SpreadCode = "3017620422003";

    [Fact]
    public void A_complete_label_is_read_per_100_g_and_guessed_nutrients_are_not()
    {
        var label = OpenFoodFactsLabelReader.Read(Recorded("spread"), prefersRussian: false)!;

        Assert.True(label.IsComplete);
        Assert.Equal((539f, 6.3f, 57.5f, 30.9f), (label.Calories, label.Protein, label.Carbs, label.Fats));
        // The answer estimates vitamins under "nutriments_estimated" only.
        Assert.Null(label.VitaminC);
    }

    [Fact]
    public void Minerals_and_vitamins_stated_in_grams_become_our_units()
    {
        var label = OpenFoodFactsLabelReader.Read(Recorded("noodle-kit"), prefersRussian: false)!;

        Assert.Equal(38f, label.Calcium!.Value, 0.01f);
        Assert.Equal(0.69f, label.Iron!.Value, 0.01f);
        Assert.Equal(115.5f, label.VitaminA!.Value, 0.1f);
        Assert.Equal(52f, label.ServingGrams);
    }

    [Fact]
    public void A_drink_keeps_its_can_as_the_serving()
    {
        var label = OpenFoodFactsLabelReader.Read(Recorded("cola"), prefersRussian: false)!;
        Assert.Equal((44f, 330f), (label.Calories, label.ServingGrams));
        Assert.True(label.IsSoldInMillilitres);
        Assert.False(OpenFoodFactsLabelReader.Read(Recorded("noodle-kit"), prefersRussian: false)!.IsSoldInMillilitres);
    }

    [Fact]
    public void An_unknown_product_has_no_label() =>
        Assert.Null(OpenFoodFactsLabelReader.Read(Recorded("unknown"), prefersRussian: false));

    [Theory]
    [InlineData("""{"energy-kcal_100g":250,"proteins_100g":8}""", 250f, 8f)] // incomplete: what is known stays
    [InlineData("""{"energy-kcal_100g":900,"proteins_100g":1,"carbohydrates_100g":2,"fat_100g":0}""", null, null)] // energy does not fit
    [InlineData("""{"energy-kcal_100g":10,"proteins_100g":20,"carbohydrates_100g":60,"fat_100g":10}""", null, null)] // kJ or kcal typo
    [InlineData("""{"energy-kcal_100g":400,"proteins_100g":60,"carbohydrates_100g":60,"fat_100g":0}""", null, null)] // over 100 g in 100 g
    [InlineData("""{"energy-kcal_100g":250,"proteins_100g":-8,"carbohydrates_100g":30,"fat_100g":10}""", 250f, null)] // negative
    public void Missing_or_impossible_values_are_never_completed(string nutriments, float? calories, float? protein)
    {
        var label = OpenFoodFactsLabelReader.Read(Product(nutriments), prefersRussian: false)!;

        Assert.False(label.IsComplete);
        Assert.Equal("Bar & Co", label.Name);
        Assert.Equal((calories, protein), (label.Calories, label.Protein));
    }

    [Theory]
    [InlineData("""{"energy-kcal_100g":0,"proteins_100g":0,"carbohydrates_100g":0,"fat_100g":0}""")] // water
    [InlineData("""{"energy-kj_100g":1674,"proteins_100g":"10","carbohydrates_100g":70,"fat_100g":9}""")] // kJ only, text number
    [InlineData("""{"energy-kcal_100g":240,"proteins_100g":0,"carbohydrates_100g":97,"fat_100g":0,"polyols_100g":97}""")] // sweetener
    [InlineData("""{"energy-kcal_100g":85,"proteins_100g":0,"carbohydrates_100g":2.6,"fat_100g":0,"alcohol_100g":12.5}""")] // wine
    public void Real_foods_outside_the_usual_formula_are_accepted(string nutriments) =>
        Assert.True(OpenFoodFactsLabelReader.Read(Product(nutriments), prefersRussian: false)!.IsComplete);

    [Fact]
    public async Task The_request_carries_the_code_and_a_generic_client_name_only()
    {
        var handler = new Handler(_ => Answer(Recorded("spread")));
        await Client(handler).FindAsync(SpreadCode, default);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"/api/v2/product/{SpreadCode}.json", request.RequestUri!.AbsolutePath);
        Assert.Equal("FoodDiary/1.0", request.Headers.UserAgent.ToString());
        Assert.Null(request.Headers.Authorization);
    }

    [Fact]
    public async Task A_slow_service_is_tried_twice_and_then_reported_as_unavailable()
    {
        var handler = new Handler(async token => { await Task.Delay(Timeout.Infinite, token); return Answer("{}").Result; });
        await Assert.ThrowsAsync<BarcodeLookupUnavailableException>(() => Client(handler).FindAsync(SpreadCode, default));
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Closing_the_sheet_stops_the_lookup()
    {
        using var closing = new CancellationTokenSource();
        var handler = new Handler(async token => { await closing.CancelAsync(); await Task.Delay(Timeout.Infinite, token); return Answer("{}").Result; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).FindAsync(SpreadCode, closing.Token));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, 2)]
    [InlineData(HttpStatusCode.TooManyRequests, 1)]
    public async Task A_refusing_service_is_not_hammered(HttpStatusCode status, int expectedRequests)
    {
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(status)));
        await Assert.ThrowsAsync<BarcodeLookupUnavailableException>(() => Client(handler).FindAsync(SpreadCode, default));
        Assert.Equal(expectedRequests, handler.Requests.Count);
    }

    [Fact]
    public async Task A_found_product_comes_with_its_label_and_is_not_one_of_her_foods_yet()
    {
        var result = await Lookup(new Catalog(), Recorded("cola")).ExecuteAsync(new BarcodeLookupRequest("5449000000996"));

        Assert.True(result.IsFound);
        Assert.Equal(0, result.FoodItem!.Id);
        Assert.Equal((44f, 330f), (result.FoodItem.Calories, result.FoodItem.ServingSize));
        Assert.Equal(FoodCatalogProvenanceRule.OpenFoodFactsSourceKey, result.FoodItem.SourceSummary);
        Assert.True(result.KnownLabel!.IsSoldInMillilitres);
    }

    [Fact]
    public void A_confirmed_label_is_stored_for_one_serving_with_its_code_and_source()
    {
        var label = OpenFoodFactsLabelReader.Read(Recorded("cola"), prefersRussian: false)!;

        var food = PackagedFoodBarcodeLookup.ToPersonalFood("5449000000996", label with { Calories = 40f }, isOpenFoodFacts: true);

        Assert.Equal(("5449000000996", 330f), (food.GtinUpc, food.ServingAmount));
        Assert.Equal(132f, food.Calories, 0.01f);
        Assert.Equal(FoodCatalogProvenanceRule.OpenFoodFactsDataType, food.Source);
        Assert.Null(PackagedFoodBarcodeLookup.ToPersonalFood("5449000000996", label, isOpenFoodFacts: false).Source);
    }

    [Fact]
    public async Task Our_own_answer_never_asks_the_outside_service()
    {
        var own = new BarcodeLookupResult(true, true, SpreadCode, new FoodCatalogItemDto(1, "Mine", 1, 1, 1, 1, 100, "g", null, "", "", true), null);
        var handler = new Handler(_ => throw new InvalidOperationException());
        var lookup = new PackagedFoodBarcodeLookup(new Catalog { Answer = own }, Client(handler));

        Assert.Same(own, await lookup.ExecuteAsync(new BarcodeLookupRequest(SpreadCode)));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task An_incomplete_product_is_a_draft()
    {
        var result = await Lookup(new Catalog(), Product("""{"energy-kcal_100g":250}""")).ExecuteAsync(new BarcodeLookupRequest(SpreadCode));

        Assert.False(result.IsFound);
        Assert.Equal(250f, result.KnownLabel!.Calories);
    }

    [Fact]
    public async Task Both_services_out_of_reach_is_not_reported_as_an_unknown_product()
    {
        var offline = new Handler(_ => throw new HttpRequestException());
        var lookup = new PackagedFoodBarcodeLookup(new Catalog { Failure = new BarcodeLookupUnavailableException() }, Client(offline));
        await Assert.ThrowsAsync<BarcodeLookupUnavailableException>(() => lookup.ExecuteAsync(new BarcodeLookupRequest(SpreadCode)));

        lookup = new PackagedFoodBarcodeLookup(new Catalog(), Client(offline));
        Assert.True((await lookup.ExecuteAsync(new BarcodeLookupRequest(SpreadCode))).IsOutsideSourceUnavailable);
    }

    [Theory]
    [InlineData("3 017620 422003", "3017620422003")]
    [InlineData("3017-6204-22003", "3017620422003")]
    [InlineData("737628064502", "0737628064502")]
    public void A_code_typed_as_printed_is_read(string typed, string digits)
    {
        var barcode = Barcode.Create(typed);
        Assert.True(barcode.IsValid, barcode.ErrorMessage);
        Assert.Equal(digits, barcode.NormalizedValue.PadLeft(13, '0'));
    }

    /// <summary>The real service, only on request: OPEN_FOOD_FACTS_LIVE=1.</summary>
    [Fact]
    public async Task Live_check_of_the_real_service()
    {
        if (Environment.GetEnvironmentVariable("OPEN_FOOD_FACTS_LIVE") != "1") return;
        var lookup = new PackagedFoodBarcodeLookup(new Catalog(), new OpenFoodFactsClient(new HttpClient(), () => false));
        foreach (var code in new[] { SpreadCode, "5449000000996", "737628064502" })
        {
            var result = await lookup.ExecuteAsync(new BarcodeLookupRequest(code));
            output.WriteLine($"{code}: found={result.IsFound} {result.FoodItem}");
            Assert.True(result.IsFound);
        }
    }

    private static PackagedFoodBarcodeLookup Lookup(Catalog catalog, string answer) =>
        new(catalog, Client(new Handler(_ => Answer(answer))));

    private static OpenFoodFactsClient Client(Handler handler) => new(new HttpClient(handler), () => false, TimeSpan.FromMilliseconds(200));

    private static string Product(string nutriments) =>
        """{"status":1,"product":{"product_name":"Bar &amp; Co","nutriments":""" + nutriments + "}}";

    private static Task<HttpResponseMessage> Answer(string json) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });

    private static string Recorded(string name)
    {
        using var stream = typeof(OpenFoodFactsBarcodeTests).Assembly.GetManifestResourceStream($"OpenFoodFacts.{name}.json")!;
        return new StreamReader(stream).ReadToEnd();
    }

    private sealed class Handler(Func<CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return answer(cancellationToken);
        }
    }

    private sealed class Catalog : ILookupBarcodeUseCase
    {
        public BarcodeLookupResult? Answer { get; init; }
        public Exception? Failure { get; init; }

        public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, CancellationToken cancellationToken = default) =>
            Failure is null
                ? Task.FromResult(Answer ?? new BarcodeLookupResult(false, true, request.BarcodeText, null, "unknown"))
                : Task.FromException<BarcodeLookupResult>(Failure);

        public Task<BarcodeLookupResult> ExecuteAsync(BarcodeLookupRequest request, Guid? ownerUserId, CancellationToken cancellationToken = default) =>
            ExecuteAsync(request, cancellationToken);
    }
}
