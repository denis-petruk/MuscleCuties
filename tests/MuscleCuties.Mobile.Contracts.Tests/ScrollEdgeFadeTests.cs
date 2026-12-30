using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MuscleCuties.UI.Controls.Shared;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>The soft edge under a page header belongs to a scrolled page only. At rest it darkened the top of the first card.</summary>
public sealed class ScrollEdgeFadeTests
{
    [Theory]
    [InlineData(0d)]
    [InlineData(0.4d)]
    [InlineData(ScrollEdgeFadeRule.RestingOffset)]
    [InlineData(-60d)] // the bounce of a pull to refresh
    public void The_top_edge_is_absent_at_rest(double offset) => Assert.Equal(0d, ScrollEdgeFadeRule.AtTop(offset, 1400d, 700d));

    [Fact]
    public void The_top_edge_comes_in_gradually_and_ends_complete()
    {
        var halfway = ScrollEdgeFadeRule.AtTop((ScrollEdgeFadeRule.RestingOffset + ScrollEdgeFadeRule.FullOffset) / 2d, 1400d, 700d);
        Assert.InRange(halfway, 0.4d, 0.6d);
        Assert.Equal(1d, ScrollEdgeFadeRule.AtTop(ScrollEdgeFadeRule.FullOffset, 1400d, 700d));
        Assert.Equal(1d, ScrollEdgeFadeRule.AtTop(500d, 1400d, 700d));
    }

    [Fact]
    public void An_offset_left_from_longer_content_counts_for_nothing_once_the_page_fits()
    {
        Assert.Equal(1d, ScrollEdgeFadeRule.AtTop(300d, 1400d, 700d));
        Assert.Equal(0d, ScrollEdgeFadeRule.AtTop(300d, 640d, 700d));
        Assert.Equal(0d, ScrollEdgeFadeRule.AtTop(300d, 702d, 700d));
    }

    [Fact]
    public void Unknown_sizes_never_invent_an_edge()
    {
        Assert.Equal(0d, ScrollEdgeFadeRule.AtTop(0d, 0d, 0d));
        Assert.Equal(0d, ScrollEdgeFadeRule.AtTop(double.NaN, 1400d, 700d));
        Assert.Equal(0d, ScrollEdgeFadeRule.AtBottom(0d, 0d, 0d));
    }

    [Fact]
    public void The_bottom_edge_shows_while_rows_are_hidden_and_leaves_at_the_end()
    {
        Assert.Equal(1d, ScrollEdgeFadeRule.AtBottom(0d, 1400d, 700d));
        Assert.Equal(1d, ScrollEdgeFadeRule.AtBottom(-60d, 1400d, 700d));
        Assert.Equal(0d, ScrollEdgeFadeRule.AtBottom(700d, 1400d, 700d));
        Assert.Equal(0d, ScrollEdgeFadeRule.AtBottom(0d, 600d, 700d));
    }

    [Fact]
    public void Every_top_edge_follows_its_scroller_instead_of_the_raw_offset()
    {
        var folder = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "MuscleCuties.UI");
        var fades = Directory.EnumerateFiles(folder, "*.xaml", SearchOption.AllDirectories)
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Contains("obj"))
            .SelectMany(file => Regex.Matches(File.ReadAllText(file), "<sharedControls:ScrollEdgeFade[^>]*>|<shared:ScrollEdgeFade[^>]*>"))
            .Select(match => match.Value).Where(tag => tag.Contains("IsAtTop=\"True\"", StringComparison.Ordinal)).ToList();

        Assert.True(fades.Count >= 5);
        Assert.All(fades, tag =>
        {
            Assert.Contains("Scroller=\"{x:Reference ", tag, StringComparison.Ordinal);
            Assert.DoesNotContain("Opacity", tag, StringComparison.Ordinal);
        });
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
