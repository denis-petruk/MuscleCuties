using MuscleCuties.UI.Services.Nutrition;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class FoodSearchDictationTests
{
    [Theory]
    [InlineData(FoodSearchDictationOutcome.Unavailable)]
    [InlineData(FoodSearchDictationOutcome.Denied)]
    [InlineData(FoodSearchDictationOutcome.Canceled)]
    [InlineData(FoodSearchDictationOutcome.NoSpeech)]
    public void NonSuccessCannotReplaceTypedSearch(FoodSearchDictationOutcome outcome)
    {
        var result = new FoodSearchDictationResult(outcome, "sample words");
        Assert.Null(result.DraftFor("typed query", "typed query", true));
    }

    [Fact]
    public void RecognizedTextRemainsAReviewDraftOnlyForTheSameSearch()
    {
        var result = new FoodSearchDictationResult(FoodSearchDictationOutcome.Recognized, " sample words ");
        Assert.Equal("sample words", result.DraftFor("typed query", "typed query", true));
        Assert.Null(result.DraftFor("typed query", "new typed query", true));
        Assert.Null(result.DraftFor("typed query", "typed query", false));
    }

    [Fact]
    public void EmptyTranscriptCannotClearTypedSearch()
    {
        var result = new FoodSearchDictationResult(FoodSearchDictationOutcome.Recognized, " ");
        Assert.Null(result.DraftFor("typed query", "typed query", true));
    }
}
