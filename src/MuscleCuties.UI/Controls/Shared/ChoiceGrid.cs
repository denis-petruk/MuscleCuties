namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     Equal columns of choice cells with rows as tall as their tallest label, so a two-line choice is
///     never cut. When a word cannot fit a cell at <see cref="Columns"/> (long Russian words), the grid
///     drops to <see cref="NarrowColumns"/> instead of breaking or shrinking the word.
/// </summary>
public sealed class ChoiceGrid : Grid
{
    private int _appliedColumns;
    private int _appliedCount;

    public int Columns { get; set; } = 3;

    public int NarrowColumns { get; set; } = 2;

    /// <summary>Picks the column count for the offered width before measuring.</summary>
    protected override Size MeasureOverride(double widthConstraint, double heightConstraint)
    {
        Arrange(WordsFit(widthConstraint / Columns) ? Columns : NarrowColumns);
        return base.MeasureOverride(widthConstraint, heightConstraint);
    }

    private bool WordsFit(double cellWidth)
    {
        if (!double.IsFinite(cellWidth))
            return true;

        foreach (var cell in Children.OfType<View>())
        foreach (var label in cell.GetVisualTreeDescendants().OfType<Label>())
        {
            var chrome = 0d;
            for (Element? element = label.Parent; element is not null && element != this; element = element.Parent)
            {
                if (element is IPaddingElement padded)
                    chrome += padded.Padding.HorizontalThickness;
                if (element is Border border)
                    chrome += border.StrokeThickness * 2;
            }

            if (WordFit.LongestWordWidth(label) > cellWidth - chrome)
                return false;
        }

        return true;
    }

    private void Arrange(int columns)
    {
        if (columns == _appliedColumns && Children.Count == _appliedCount)
            return;

        _appliedColumns = columns;
        _appliedCount = Children.Count;
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        for (var column = 0; column < columns; column++)
            ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var row = 0; row * columns < Children.Count; row++)
            RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var index = 0; index < Children.Count; index++)
        {
            var child = (BindableObject)Children[index];
            SetRow(child, index / columns);
            SetColumn(child, index % columns);
        }
    }
}
