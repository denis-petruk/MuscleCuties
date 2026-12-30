using Microsoft.Maui.Controls.Shapes;
using MuscleCuties.UI.Services.Localization;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>One value of a picker column with its visible label.</summary>
public sealed record OptionColumnItem(int Value, string Label);

/// <summary>A scrollable column of values for the app's number and date pickers. It keeps one small pool of rows
/// and moves them as the column scrolls, so a list of 375 weights opens as fast as a list of five.</summary>
public sealed class OptionColumn : ScrollView
{
    // The native scroll view needs a layout pass before it accepts an offset, so opening retries briefly.
    private static readonly int[] PositionDelaysMilliseconds = [0, 30, 60, 120];

    private readonly Grid _canvas = new() { VerticalOptions = LayoutOptions.Start };
    private readonly List<Row> _rows = [];
    private IReadOnlyList<OptionColumnItem> _items = [];
    private int _selectedIndex = -1;
    private double? _pendingOffset;
    private int _positionVersion;

    /// <summary>Builds an empty column; rows are created when it is first shown.</summary>
    public OptionColumn()
    {
        Content = _canvas;
        Scrolled += (_, args) => OnColumnScrolled(args.ScrollY);
    }

    /// <summary>Raised with the value of the tapped row.</summary>
    public event EventHandler<int>? Picked;

    /// <summary>Replaces the values and marks the chosen one; no value is marked when it is null.</summary>
    public void Update(IReadOnlyList<OptionColumnItem> items, int? selected)
    {
        _items = items;
        _selectedIndex = selected is { } value ? IndexOf(value) : -1;
        _canvas.HeightRequest = items.Count * OptionColumnMath.RowHeight;
        HeightRequest = Math.Min(OptionColumnMath.ViewportHeight, _canvas.HeightRequest);
        Render(_pendingOffset ?? ScrollY);
    }

    /// <summary>Moves the column so the row nearest to the value sits in the middle.</summary>
    public void CentreOn(int value)
    {
        var index = OptionColumnMath.NearestIndex([.. _items.Select(item => item.Value)], value);
        if (index < 0)
            return;

        // The rows are placed for the target offset at once, so the wrong end of the list is never seen.
        _pendingOffset = OptionColumnMath.CentredOffset(index, _items.Count);
        Render(_pendingOffset.Value);

        var version = ++_positionVersion;
        foreach (var delay in PositionDelaysMilliseconds)
        {
            var isLast = delay == PositionDelaysMilliseconds[^1];
            Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(delay), () => Position(version, isLast));
        }
    }

    private void Position(int version, bool isLast)
    {
        if (version != _positionVersion || _pendingOffset is not { } target)
            return;

        if (Math.Abs(ScrollY - target) > 1)
            _ = ScrollToAsync(0, target, false);

        if (Math.Abs(ScrollY - target) <= 1 || isLast)
        {
            _pendingOffset = null;
            Render(ScrollY);
        }
    }

    private void OnColumnScrolled(double offset)
    {
        if (_pendingOffset is null)
            Render(offset);
    }

    private int IndexOf(int value)
    {
        for (var index = 0; index < _items.Count; index++)
        {
            if (_items[index].Value == value)
                return index;
        }

        return -1;
    }

    private void Render(double offset)
    {
        while (_rows.Count < Math.Min(OptionColumnMath.PoolSize, _items.Count))
        {
            var row = new Row(value => Picked?.Invoke(this, value));
            _rows.Add(row);
            _canvas.Children.Add(row);
        }

        if (_rows.Count == 0)
            return;

        // A row keeps its place in the pool while it stays on screen, so scrolling only rewrites the rows
        // that enter at the edge.
        var first = OptionColumnMath.FirstRow(offset, _items.Count);
        for (var index = first; index < first + _rows.Count; index++)
        {
            var row = _rows[index % _rows.Count];
            row.IsVisible = index < _items.Count;
            if (row.IsVisible)
                row.Show(_items[index], index, index == _selectedIndex);
        }
    }

    /// <summary>One reusable 44 pt row: the value, the accent pill of the chosen one, and a real button on top.</summary>
    private sealed class Row : Grid
    {
        private readonly Border _pill;
        private readonly Label _label;
        private readonly CardTapTarget _tap;
        private OptionColumnItem? _item;
        private bool? _isSelected;

        public Row(Action<int> pick)
        {
            HeightRequest = OptionColumnMath.RowHeight;
            VerticalOptions = LayoutOptions.Start;

            _pill = BloomControlFactory.Surface("AdaptiveAction", 14, Thickness.Zero);
            _pill.Margin = new Thickness(6, 2);
            _pill.InputTransparent = true;

            _label = BloomControlFactory.CreateLabel(null, "AppFontFamily", "BloomFontSizeBody", "AdaptiveInk");
            CappedTextSize.SetIsCompactLabel(_label, true);
            _label.HorizontalTextAlignment = TextAlignment.Center;
            _label.VerticalOptions = LayoutOptions.Center;
            _label.LineBreakMode = LineBreakMode.TailTruncation;
            _label.InputTransparent = true;
            AutomationProperties.SetIsInAccessibleTree(_label, false);

            _tap = new CardTapTarget();
            _tap.Clicked += (_, _) =>
            {
                if (_item is { } item)
                    pick(item.Value);
            };

            Children.Add(_pill);
            Children.Add(_label);
            Children.Add(_tap);
        }

        public void Show(OptionColumnItem item, int index, bool isSelected)
        {
            TranslationY = index * OptionColumnMath.RowHeight;
            if (_item != item)
            {
                _item = item;
                _label.Text = item.Label;
                SemanticProperties.SetDescription(_tap, item.Label);
            }

            if (_isSelected == isSelected)
                return;

            _isSelected = isSelected;
            _pill.IsVisible = isSelected;
            _label.SetDynamicResource(Label.TextColorProperty, isSelected ? "AdaptiveOnAction" : "AdaptiveInk");
            SemanticProperties.SetHint(_tap, isSelected ? UiTextCatalog.Get("Common_Selected") : null);
        }
    }
}
