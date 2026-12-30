using System.Runtime.CompilerServices;
using MuscleCuties.UI.Controls.Shared;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>An open keyboard shortens a sheet once: by the sheet itself, never also by a lifted page.</summary>
public sealed class SheetKeyboardTests
{
    private readonly List<string> _calls = [];
    private readonly KeyboardLiftHold _hold;

    public SheetKeyboardTests() => _hold = new KeyboardLiftHold(() => _calls.Add("stop"), () => _calls.Add("resume"));

    [Fact]
    public void OverlappingSheetsStopTheLiftOnceAndTheLastOneGivesItBack()
    {
        object first = new(), second = new();

        _hold.Take(first, false);
        _hold.Take(first, false);
        _hold.Take(second, true);
        _hold.Release(first);
        Assert.Equal(["stop"], _calls);

        _hold.Release(second);
        _hold.Release(second);
        Assert.Equal(["stop", "resume"], _calls);
    }

    [Fact]
    public void APageThatIsAlreadyLiftedIsLeftToThePlatform()
    {
        var sheet = new object();

        _hold.Take(sheet, true);
        _hold.Release(sheet);

        Assert.Empty(_calls);
    }

    [Fact]
    public void ASheetThatWasNeverOpenedChangesNothingWhenItsPageLeaves()
    {
        _hold.Release(new object());

        Assert.Empty(_calls);
    }

    [Fact]
    public void EverySheetHoldsTheLiftWhileItFollowsTheKeyboard()
    {
        var sheet = ReadSource("Controls", "Shared", "AnimatedModalView.cs");

        Assert.Contains("LiftHold.Take(this, ModalKeyboardInset.IsKeyboardUp)", sheet, StringComparison.Ordinal);
        Assert.Contains("LiftHold.Release(this)", sheet, StringComparison.Ordinal);
        Assert.Contains("KeyboardAutoManagerScroll.Disconnect", sheet, StringComparison.Ordinal);
        Assert.Contains("KeyboardAutoManagerScroll.Connect", sheet, StringComparison.Ordinal);
    }

    [Fact]
    public void TheHistorySheetTakesItsHeightFromItselfAndGrowsAboveTheKeys()
    {
        var page = ReadSource("Pages", "Workout", "WorkoutHistoryPage.xaml.cs");

        Assert.Contains("DetailSheet.SizeChanged", page, StringComparison.Ordinal);
        Assert.Contains("BottomSheetSizing.Apply(SheetSurface, DetailSheet.Height", page, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DetailSheet\"", ReadSource("Pages", "Workout", "WorkoutHistoryPage.xaml"), StringComparison.Ordinal);
    }

    [Fact]
    public void HintsAreSofterThanTypedTextAndStillReadable()
    {
        var styles = ReadSource("Resources", "Styles", "Styles.xaml");
        var colors = ReadSource("Resources", "Styles", "Colors.xaml");
        Assert.Equal(Count(styles, "Property=\"PlaceholderColor\""), Count(styles, "Light={StaticResource PlaceholderTextLight}"));

        AssertHint(Color("PlaceholderTextLight"), "#422437", "#FFFAF6", "#FBE6E7");
        AssertHint(Color("PlaceholderTextDark"), "#FFF4F0", "#362A3B", "#503447");

        string Color(string key)
        {
            var start = colors.IndexOf($"x:Key=\"{key}\">", StringComparison.Ordinal);
            Assert.True(start >= 0, $"{key} is missing.");
            return colors.Substring(colors.IndexOf('#', start), 7);
        }
    }

    private static void AssertHint(string hint, string ink, params string[] surfaces)
    {
        foreach (var surface in surfaces)
        {
            Assert.True(Contrast(hint, surface) >= 4.5, $"{hint} on {surface}");
            Assert.True(Contrast(hint, surface) * 2 <= Contrast(ink, surface), $"{hint} reads like typed text on {surface}");
        }
    }

    private static double Contrast(string first, string second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var value = Convert.ToInt32(hex.Substring(start, 2), 16) / 255d;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static int Count(string text, string part) => text.Split(part).Length - 1;

    private static string ReadSource(params string[] relative) => File.ReadAllText(Path.Combine([Root(), "src", "MuscleCuties.UI", .. relative]));

    private static string Root([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
}
