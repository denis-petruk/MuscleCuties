using System.Runtime.CompilerServices;
using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// A row of equal columns that stacks when the reader's text size is an accessibility size. Used for
/// metric tiles, whose labels are single long Russian words ("Восстановление", "Продолжительность",
/// "Интенсивность"), and for two-button sheet footers, whose primary label is a whole phrase
/// ("Использовать фото"). Neither can sit in a half or a third of the card at those sizes without
/// breaking inside a word, and the text may not be shrunk below the scale the reader chose.
/// Rows with unusually long labels opt into <see cref="StackAtXXL"/> to stack at XXL and above.
/// </summary>
public sealed class AdaptiveRow : Grid
{
    public static readonly BindableProperty ColumnsProperty = BindableProperty.Create(
        nameof(Columns),
        typeof(int),
        typeof(AdaptiveRow),
        2,
        propertyChanged: static (bindable, _, _) => ((AdaptiveRow)bindable).ApplyLayout(force: true));

    public static readonly BindableProperty StackAtXXLProperty = BindableProperty.Create(
        nameof(StackAtXXL),
        typeof(bool),
        typeof(AdaptiveRow),
        false,
        propertyChanged: static (bindable, _, _) => ((AdaptiveRow)bindable).ApplyLayout(force: true));

    public static readonly BindableProperty IsFirstWideProperty = BindableProperty.Create(
        nameof(IsFirstWide),
        typeof(bool),
        typeof(AdaptiveRow),
        false,
        propertyChanged: static (bindable, _, _) => ((AdaptiveRow)bindable).ApplyLayout(force: true));

    private static readonly BindablePropertyKey IsStackedPropertyKey = BindableProperty.CreateReadOnly(
        nameof(IsStacked),
        typeof(bool),
        typeof(AdaptiveRow),
        false);

    public static readonly BindableProperty IsStackedProperty = IsStackedPropertyKey.BindableProperty;

    // System text-size changes arrive as a notification rather than a bindable property, so the
    // subscription lives beside the row instead of in an instance field the row would have to own.
    private static readonly ConditionalWeakTable<AdaptiveRow, IDisposable> TextSizeSubscriptions = new();

    private int _appliedColumns;
    private int _appliedChildCount;

    /// <summary>Builds the row and re-applies its arrangement whenever its width or the text size changes.</summary>
    public AdaptiveRow()
    {
        ColumnSpacing = AppThemeResources.GetDouble("UiSpaceTight");
        RowSpacing = AppThemeResources.GetDouble("UiSpaceTight");
    }

    /// <summary>How many items share a row at the standard text sizes.</summary>
    public int Columns
    {
        get => (int)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>Stacks at the two largest non-accessibility text sizes as well as accessibility sizes.</summary>
    public bool StackAtXXL
    {
        get => (bool)GetValue(StackAtXXLProperty);
        set => SetValue(StackAtXXLProperty, value);
    }

    /// <summary>The first column takes the room the others leave: a name on the left, its short amount on the right.</summary>
    public bool IsFirstWide
    {
        get => (bool)GetValue(IsFirstWideProperty);
        set => SetValue(IsFirstWideProperty, value);
    }

    /// <summary>Whether children are currently arranged one per row.</summary>
    public bool IsStacked => (bool)GetValue(IsStackedProperty);

    /// <summary>Re-applies the column count before measuring.</summary>
    protected override Size MeasureOverride(double widthConstraint, double heightConstraint)
    {
        // Text size can change while the page is alive, so the column count is re-checked on every
        // measure instead of only when the control is built.
        ApplyLayout(force: false);
        return base.MeasureOverride(widthConstraint, heightConstraint);
    }

    /// <summary>Starts listening for text-size changes when the row is attached.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        if (!TextSizeSubscriptions.TryGetValue(this, out _))
            TextSizeSubscriptions.Add(
                this,
                AccessibilityDecoration.SubscribeToTextSizeChanges(OnTextSizeChanged));
    }

    /// <summary>Stops listening when the row leaves its handler.</summary>
    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null &&
            TextSizeSubscriptions.TryGetValue(this, out var subscription))
        {
            TextSizeSubscriptions.Remove(this);
            subscription.Dispose();
        }

        base.OnHandlerChanging(args);
    }

    /// <summary>Re-applies the column count after a child is added.</summary>
    protected override void OnChildAdded(Element child)
    {
        base.OnChildAdded(child);
        ApplyLayout(force: false);
    }

    /// <summary>Re-applies the column count after a child is removed.</summary>
    protected override void OnChildRemoved(Element child, int oldLogicalIndex)
    {
        base.OnChildRemoved(child, oldLogicalIndex);
        ApplyLayout(force: false);
    }

    /// <summary>Swaps between the wide and narrow arrangement, skipping the work unless the size class changed or the caller</summary>
    /// forces a re-apply.</summary>
    private void ApplyLayout(bool force)
    {
        var stacked = ShouldStack();
        SetValue(IsStackedPropertyKey, stacked);
        var columns = Math.Max(1, stacked ? 1 : Columns);
        var childCount = Children.Count;
        // Placement has to be redone for every child: the first measure after a child is added would
        // otherwise hand it row 0 / column 0 and stack every later tile on top of the first.
        if (!force && columns == _appliedColumns && childCount == _appliedChildCount && RowDefinitions.Count > 0)
            return;

        _appliedColumns = columns;
        _appliedChildCount = childCount;
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        for (var column = 0; column < columns; column++)
            ColumnDefinitions.Add(new ColumnDefinition(IsFirstWide && column > 0 ? GridLength.Auto : GridLength.Star));

        var index = 0;
        foreach (var child in Children)
        {
            if (child is not BindableObject bindable)
                continue;

            var row = index / columns;
            if (row >= RowDefinitions.Count)
                RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            SetRow(bindable, row);
            SetColumn(bindable, index % columns);
            index++;
        }
    }

    /// <summary>Restacks the row when the reader changes the system text size.</summary>
    private void OnTextSizeChanged()
    {
        ApplyLayout(force: true);
        InvalidateMeasure();
    }

    private bool ShouldStack() =>
        AccessibilityDecoration.IsAccessibilityTextSize() ||
        (StackAtXXL && AccessibilityDecoration.IsXXLOrLargerTextSize());
}
