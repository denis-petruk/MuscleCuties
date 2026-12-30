using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>On iOS a described layout is one VoiceOver element: a button inside it cannot be reached.</summary>
public sealed class TodayMealCardAccessibilityTests
{
    [Fact]
    public void NoDescribedElementHoldsTheEatNextMealButton()
    {
        var page = XDocument.Load(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestFile())!,
            "..", "..", "src", "MuscleCuties.UI", "Pages", "Dashboard", "DashboardPage.xaml")));
        var buttons = page.Descendants()
            .Where(item => item.Name.LocalName == "Button" &&
                           (string?)item.Attribute("Command") == "{Binding EatNextMealCommand}")
            .ToList();

        Assert.NotEmpty(buttons);
        Assert.DoesNotContain(buttons.SelectMany(button => button.Ancestors()),
            item => item.Attribute("SemanticProperties.Description") is not null);
    }

    private static string TestFile([CallerFilePath] string thisFile = "") => thisFile;
}
