using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A border or a scroll view shows one child. XAML accepts more and silently keeps the last one.</summary>
public sealed class SingleChildContainerTests
{
    private static readonly string[] OneChild = ["Border", "ScrollView", "RefreshView", "ContentView", "DataTemplate"];

    [Fact]
    public void NoPageGivesASingleChildContainerTwoChildren()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestFile())!, "..", "..", "src", "MuscleCuties.UI"));
        var pages = new[] { "Pages", "Controls" }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(root, folder), "*.xaml", SearchOption.AllDirectories))
            .ToList();
        Assert.NotEmpty(pages);

        var faults = pages.SelectMany(page => XDocument.Load(page, LoadOptions.SetLineInfo).Descendants()
            .Where(item => OneChild.Contains(item.Name.LocalName) &&
                           item.Elements().Count(child => !child.Name.LocalName.Contains('.')) > 1)
            .Select(item => $"{Path.GetFileName(page)}:{((System.Xml.IXmlLineInfo)item).LineNumber} {item.Name.LocalName}"));

        Assert.Empty(faults);
    }

    private static string TestFile([CallerFilePath] string thisFile = "") => thisFile;
}
