using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace MuscleCuties.Core.Tests;

/// <summary>Every sheet closes from its backdrop, and a swipe on its header does the same thing.</summary>
public sealed class SheetClosingTests
{
    private static readonly string UiRoot = Path.Combine(RepositoryRoot(), "src", "MuscleCuties.UI");

    [Fact]
    public void ASheetSwipesClosedThroughTheCommandOfItsBackdrop()
    {
        var sheet = File.ReadAllText(Path.Combine(UiRoot, "Controls", "Shared", "AnimatedModalView.cs"));
        Assert.Contains("_headerSwipe.Attach(this, surface)", sheet, StringComparison.Ordinal);
        Assert.Contains("_headerSwipe.Detach()", sheet, StringComparison.Ordinal);

        var sheets = Directory.EnumerateFiles(Path.Combine(UiRoot, "Controls"), "*.xaml", SearchOption.AllDirectories)
            .Select(path => (Path: path, Root: XDocument.Load(path).Root!))
            .Where(file => file.Root.Name.LocalName == "AnimatedModalView").ToList();
        Assert.True(sheets.Count > 15);
        Assert.All(sheets, file =>
        {
            var layout = file.Root.Elements().First(element => !element.Name.LocalName.Contains('.', StringComparison.Ordinal));
            var backdrop = layout.Elements().First(element => !element.Name.LocalName.Contains('.', StringComparison.Ordinal));
            Assert.Equal("BoxView", backdrop.Name.LocalName);
            var tap = backdrop.Descendants().Single(element => element.Name.LocalName == "TapGestureRecognizer");
            Assert.True(tap.Attribute("Command") is not null ||
                        Regex.IsMatch(File.ReadAllText(file.Path + ".cs"), @"override void RequestClose\(\)"), file.Path);
        });
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "src", "MuscleCuties.UI")))
            directory = directory.Parent;
        return directory?.FullName ?? Environment.CurrentDirectory;
    }
}
