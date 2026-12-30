using Microsoft.Maui.Controls;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
///     The scrolling body of a bottom sheet with pinned actions. It caps itself to the height left
///     inside the sheet after its header and footer are measured, so long safety text scrolls instead
///     of being truncated.
/// </summary>
[ContentProperty(nameof(Body))]
public sealed class ModalSheetBody : Grid
{
    private const double LayoutEpsilon = 0.5;

    private readonly ScrollView _scrollView;
    private readonly List<VisualElement> _measuredSiblings = [];
    private Grid? _sheetGrid;
    private Border? _sheetSurface;
    private double _lastBodyLimit = double.NaN;

    public static readonly BindableProperty BodyProperty = BindableProperty.Create(
        nameof(Body), typeof(View), typeof(ModalSheetBody), null,
        propertyChanged: static (bindable, _, value) => ((ModalSheetBody)bindable).SetBody((View?)value));

    public ModalSheetBody()
    {
        RowDefinitions = new RowDefinitionCollection(new RowDefinition(GridLength.Star));

        _scrollView = new ScrollView
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Never,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Never,
            VerticalOptions = LayoutOptions.Start,
            HorizontalOptions = LayoutOptions.Fill
        };
        _scrollView.SizeChanged += (_, _) => UpdateBodyLimit();

        Children.Add(_scrollView);

        Loaded += (_, _) =>
        {
            HookSheetLayout();
            UpdateBodyLimit();
            Dispatcher.Dispatch(UpdateBodyLimit);
        };
        Unloaded += (_, _) => UnhookSheetLayout();
    }

    /// <summary>The copy or controls that scroll inside the sheet body.</summary>
    public View? Body
    {
        get => (View?)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        UpdateBodyLimit();
    }

    private void SetBody(View? body)
    {
        _scrollView.Content = body;
    }

    /// <summary>
    ///     Sizes the scrolling viewport to the space left in the sheet after the header, divider and
    ///     pinned footer claim theirs. The sheet ceiling is the shared content-fit height, so no page
    ///     carries its own point value.
    /// </summary>
    private void UpdateBodyLimit()
    {
        if (Parent is not Grid grid)
            return;

        var surface = FindSheetSurface(this);
        if (surface is null)
            return;

        var sheetCeiling = surface.MaximumHeightRequest;
        if (!double.IsFinite(sheetCeiling) || sheetCeiling <= 0)
            return;

        var fixedHeight = 0.0;
        foreach (var child in grid.Children)
        {
            if (ReferenceEquals(child, this) || child is not VisualElement element)
                continue;

            var height = element.Height > 0 ? element.Height : element.DesiredSize.Height;
            if (height > 0)
                fixedHeight += height;
        }

        var rowSpacing = grid.RowDefinitions.Count > 1
            ? grid.RowSpacing * (grid.RowDefinitions.Count - 1)
            : 0;
        var available = sheetCeiling
                        - fixedHeight
                        - rowSpacing
                        - grid.Padding.Top
                        - grid.Padding.Bottom
                        - surface.Padding.Top
                        - surface.Padding.Bottom;

        var limit = Math.Max(1, Math.Floor(available));
        if (double.IsFinite(_lastBodyLimit) && Math.Abs(limit - _lastBodyLimit) < LayoutEpsilon)
            return;

        _lastBodyLimit = limit;
        _scrollView.MaximumHeightRequest = limit;
    }

    private void HookSheetLayout()
    {
        if (Parent is Grid grid && !ReferenceEquals(grid, _sheetGrid))
        {
            foreach (var sibling in _measuredSiblings)
                sibling.SizeChanged -= OnSiblingSizeChanged;
            _measuredSiblings.Clear();
            _sheetGrid = grid;
            foreach (var child in grid.Children)
            {
                if (ReferenceEquals(child, this) || child is not VisualElement element)
                    continue;
                element.SizeChanged += OnSiblingSizeChanged;
                _measuredSiblings.Add(element);
            }
        }

        var surface = FindSheetSurface(this);
        if (ReferenceEquals(surface, _sheetSurface))
            return;

        if (_sheetSurface is not null)
            _sheetSurface.PropertyChanged -= OnSheetSurfacePropertyChanged;
        _sheetSurface = surface;
        if (_sheetSurface is not null)
            _sheetSurface.PropertyChanged += OnSheetSurfacePropertyChanged;
    }

    private void UnhookSheetLayout()
    {
        foreach (var sibling in _measuredSiblings)
            sibling.SizeChanged -= OnSiblingSizeChanged;
        _measuredSiblings.Clear();
        _sheetGrid = null;
        if (_sheetSurface is not null)
            _sheetSurface.PropertyChanged -= OnSheetSurfacePropertyChanged;
        _sheetSurface = null;
    }

    private void OnSiblingSizeChanged(object? sender, EventArgs e)
    {
        UpdateBodyLimit();
    }

    private void OnSheetSurfacePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(VisualElement.MaximumHeightRequest) or nameof(VisualElement.Height))
            UpdateBodyLimit();
    }

    private static Border? FindSheetSurface(Element element)
    {
        var modalSurface = Application.Current?.Resources.TryGetValue("ModalSurface", out var resource) == true
            ? resource as Style
            : null;

        for (var current = element.Parent; current is not null; current = current.Parent)
        {
            if (current is Border border && (modalSurface is null || ReferenceEquals(border.Style, modalSurface)))
                return border;
        }

        return null;
    }
}
