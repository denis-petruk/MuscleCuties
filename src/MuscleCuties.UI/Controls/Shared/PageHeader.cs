using System.Windows.Input;
using Microsoft.Maui.Graphics;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>
/// The single page header composition: an optional back affordance, the level-one title, an
/// optional subtitle or status view, and one contextual action. Pages supply content and
/// commands, never their own header grid, so insets, width, heading semantics and the back
/// action's accessible name stay in one place. A root page sets <see cref="ShowBack"/> to false
/// instead of faking a disabled back button. Bound properties update in place; the tree is only
/// rebuilt when <see cref="ShowBack"/> changes shape.
/// </summary>
public class PageHeader : ContentView
{
    public static readonly BindableProperty TitleProperty =
        BindableProperty.Create(nameof(Title), typeof(string), typeof(PageHeader), string.Empty,
            propertyChanged: (b, _, _) => ((PageHeader)b).ApplyText());

    public static readonly BindableProperty TitleMaxFontSizeProperty =
        BindableProperty.Create(nameof(TitleMaxFontSize), typeof(double), typeof(PageHeader), 0d,
            propertyChanged: (b, _, _) => ((PageHeader)b).ApplyTitleCap());

    public static readonly BindableProperty SubtitleProperty =
        BindableProperty.Create(nameof(Subtitle), typeof(string), typeof(PageHeader), string.Empty,
            propertyChanged: (b, _, _) => ((PageHeader)b).ApplyText());

    public static readonly BindableProperty BackCommandProperty =
        BindableProperty.Create(nameof(BackCommand), typeof(ICommand), typeof(PageHeader));

    public static readonly BindableProperty ShowBackProperty =
        BindableProperty.Create(nameof(ShowBack), typeof(bool), typeof(PageHeader), true,
            propertyChanged: (b, _, _) => ((PageHeader)b).Build());

    public static readonly BindableProperty BackTextProperty =
        BindableProperty.Create(nameof(BackText), typeof(string), typeof(PageHeader), string.Empty,
            propertyChanged: (b, _, _) => ((PageHeader)b).Build());

    public static readonly BindableProperty BackHintProperty =
        BindableProperty.Create(nameof(BackHint), typeof(string), typeof(PageHeader), string.Empty,
            propertyChanged: (b, _, _) => ((PageHeader)b).ApplyBackSemantics());

    public static readonly BindableProperty TitleStyleProperty =
        BindableProperty.Create(nameof(TitleStyle), typeof(string), typeof(PageHeader), "PageTitle",
            propertyChanged: (b, _, _) => ((PageHeader)b).Build());

    public static readonly BindableProperty ActionContentProperty =
        BindableProperty.Create(nameof(ActionContent), typeof(View), typeof(PageHeader),
            propertyChanged: (b, _, _) => ((PageHeader)b).OnActionPresenceChanged());

    public static readonly BindableProperty ActionTextProperty =
        BindableProperty.Create(nameof(ActionText), typeof(string), typeof(PageHeader), string.Empty,
            propertyChanged: (b, _, _) => ((PageHeader)b).OnActionPresenceChanged());

    public static readonly BindableProperty ActionCommandProperty =
        BindableProperty.Create(nameof(ActionCommand), typeof(ICommand), typeof(PageHeader),
            propertyChanged: (b, _, _) => ((PageHeader)b).ApplyAction());

    public static readonly BindableProperty StackActionAtAccessibilityProperty =
        BindableProperty.Create(nameof(StackActionAtAccessibility), typeof(bool), typeof(PageHeader), false,
            propertyChanged: (b, _, _) => ((PageHeader)b).Build());

    public static readonly BindableProperty StatusContentProperty =
        BindableProperty.Create(nameof(StatusContent), typeof(View), typeof(PageHeader),
            propertyChanged: (b, _, _) => ((PageHeader)b).ApplyStatus());

    public static readonly BindableProperty EyebrowContentProperty =
        BindableProperty.Create(nameof(EyebrowContent), typeof(View), typeof(PageHeader),
            propertyChanged: (b, _, _) => ((PageHeader)b).Build());

    public static readonly BindableProperty TitleIconProperty =
        BindableProperty.Create(nameof(TitleIcon), typeof(View), typeof(PageHeader),
            propertyChanged: (b, _, _) => ((PageHeader)b).Build());

    private readonly Command _backProxy;
    private IDisposable? _titleCapSubscription;
    private IDisposable? _textSizeSubscription;
    private bool _builtAtAccessibility;
    private bool _builtWithAction;
    private Label? _titleLabel;
    private Label? _subtitleLabel;
    private View? _backButton;
    private bool _backSpansSecondaryRow;
    private ContentView? _actionHost;
    private ContentView? _statusHost;
    private ContentView? _eyebrowHost;
    private ContentView? _titleIconHost;

    /// <summary>Builds the header once and keeps its text, status and action in step with what the page binds.</summary>
    public PageHeader()
    {
        _backProxy = new Command(() => BackCommand?.Execute(null));
        Build();
    }

    /// <summary>Caps the title once attached and drops the cap when detached.</summary>
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();

        if (Handler is null)
        {
            _titleCapSubscription?.Dispose();
            _titleCapSubscription = null;
            _textSizeSubscription?.Dispose();
            _textSizeSubscription = null;
            return;
        }

        if (_titleCapSubscription is null && _titleLabel is not null)
            AttachTitleCap(_titleLabel);

        // Choosing header rows only in Build() left the layout at the size the page was opened at.
        // A live Dynamic Type change now rebuilds the rows, so the header does not depend on a relaunch.
        _textSizeSubscription ??= AccessibilityDecoration.SubscribeToTextSizeChanges(OnTextSizeChanged);
    }

    /// <summary>Rebuilds the header when the reader crosses into or out of an accessibility text size.</summary>
    private void OnTextSizeChanged()
    {
        if (AccessibilityDecoration.IsAccessibilityTextSize() == _builtAtAccessibility)
            return;

        Build();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>
    ///     Optional tighter ceiling for a page whose title is one long unbreakable word. Zero keeps
    ///     the shared page-title ceiling.
    /// </summary>
    public double TitleMaxFontSize
    {
        get => (double)GetValue(TitleMaxFontSizeProperty);
        set => SetValue(TitleMaxFontSizeProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public ICommand? BackCommand
    {
        get => (ICommand?)GetValue(BackCommandProperty);
        set => SetValue(BackCommandProperty, value);
    }

    public bool ShowBack
    {
        get => (bool)GetValue(ShowBackProperty);
        set => SetValue(ShowBackProperty, value);
    }

    /// <summary>
    ///     A word for the back affordance. Empty keeps the shared icon button; a word renders the
    ///     same secondary button the live session uses, so its one-line, growable back control
    ///     keeps working after moving into the shared header.
    /// </summary>
    public string BackText
    {
        get => (string)GetValue(BackTextProperty);
        set => SetValue(BackTextProperty, value);
    }

    /// <summary>An optional accessibility hint for the back affordance.</summary>
    public string BackHint
    {
        get => (string)GetValue(BackHintProperty);
        set => SetValue(BackHintProperty, value);
    }

    /// <summary>The label style for the title; page-scale by default, caption for a compact session header.</summary>
    public string TitleStyle
    {
        get => (string)GetValue(TitleStyleProperty);
        set => SetValue(TitleStyleProperty, value);
    }

    /// <summary>
    ///     The page's single contextual action. A page supplies its own already-accessible control
    ///     (for example a shared <c>HeaderIconButton</c> Border) instead of composing a second
    ///     header column beside this one.
    /// </summary>
    public View? ActionContent
    {
        get => (View?)GetValue(ActionContentProperty);
        set => SetValue(ActionContentProperty, value);
    }

    /// <summary>A text action rendered with the shared secondary button style.</summary>
    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    public ICommand? ActionCommand
    {
        get => (ICommand?)GetValue(ActionCommandProperty);
        set => SetValue(ActionCommandProperty, value);
    }

    /// <summary>
    ///     Moves the contextual action onto its own full-width row below the title at accessibility
    ///     text sizes. A wide text action beside the title otherwise takes the title's width and
    ///     leaves a long page name wrapping one character per line; reading sizes keep the action
    ///     in the title row.
    /// </summary>
    public bool StackActionAtAccessibility
    {
        get => (bool)GetValue(StackActionAtAccessibilityProperty);
        set => SetValue(StackActionAtAccessibilityProperty, value);
    }

    /// <summary>
    ///     A compact status view in the line under the title — a phase badge or a state pill. It
    ///     takes the place of the text subtitle when present, so the two never compete for the
    ///     same line. A page supplies its own already-styled control (for example a PillBadge).
    /// </summary>
    public View? StatusContent
    {
        get => (View?)GetValue(StatusContentProperty);
        set => SetValue(StatusContentProperty, value);
    }

    /// <summary>
    ///     A full-width line above the title — an onboarding step badge or progress block. It is
    ///     separate from <see cref="StatusContent"/>, so a page can keep its subtitle as well.
    /// </summary>
    public View? EyebrowContent
    {
        get => (View?)GetValue(EyebrowContentProperty);
        set => SetValue(EyebrowContentProperty, value);
    }

    /// <summary>
    ///     An optional leading view for the title row, such as a question-category glyph. It sits
    ///     before the title and follows its wrapping at accessibility text sizes.
    /// </summary>
    public View? TitleIcon
    {
        get => (View?)GetValue(TitleIconProperty);
        set => SetValue(TitleIconProperty, value);
    }

    /// <summary>Assembles the header from its parts: back button, title, status line and action.</summary>
    private void Build()
    {
        _titleCapSubscription?.Dispose();
        _titleCapSubscription = null;

        // Detach hosted views before replacing the tree so nothing is parented twice.
        if (_actionHost is not null)
            _actionHost.Content = null;
        if (_statusHost is not null)
            _statusHost.Content = null;
        if (_eyebrowHost is not null)
            _eyebrowHost.Content = null;
        if (_titleIconHost is not null)
            _titleIconHost.Content = null;

        _actionHost = null;
        _statusHost = null;
        _eyebrowHost = null;
        _titleIconHost = null;
        _backButton = null;

        var hasEyebrow = EyebrowContent is not null;
        var hasTitleIcon = TitleIcon is not null;
        var hasAction = HasAction;

        var grid = new Grid
        {
            ColumnSpacing = AppThemeResources.GetDouble("UiSpaceTight"),
            RowSpacing = AppThemeResources.GetDouble("UiSpacing2")
        };
        // At an accessibility text size a back affordance gets the top bar with the contextual
        // action, and the title takes the full width beneath it. That keeps one long Russian word
        // ("тренировок") whole without leaving the action alone on a mostly empty row.
        _builtAtAccessibility = AccessibilityDecoration.IsAccessibilityTextSize();
        _builtWithAction = hasAction;
        var backBarAtAccessibility = ShowBack && _builtAtAccessibility;
        var stackActionAtAccessibility = StackActionAtAccessibility && _builtAtAccessibility && hasAction;
        var backBarRow = hasEyebrow ? 1 : 0;
        var titleRow = backBarAtAccessibility ? backBarRow + 1 : (hasEyebrow ? 1 : 0);
        var subtitleRow = titleRow + 1;
        var actionRow = stackActionAtAccessibility ? subtitleRow + 1 : -1;
        var rowCount = (stackActionAtAccessibility ? actionRow : subtitleRow) + 1;

        for (var row = 0; row < rowCount; row++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleColumn = 0;
        if (ShowBack)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                // The icon back affordance needs exactly its touch target. A word back affordance
                // grows for a large font and a longer Russian word, so that column is auto.
                Width = !string.IsNullOrWhiteSpace(BackText) || backBarAtAccessibility
                    ? GridLength.Auto
                    : new GridLength(AppThemeResources.GetDouble("UiDimension44"))
            });
            _backButton = CreateBackButton();
            if (backBarAtAccessibility)
                _backButton.VerticalOptions = LayoutOptions.Center;
            grid.Children.Add(_backButton);
            Grid.SetColumn(_backButton, 0);
            Grid.SetRow(_backButton, backBarAtAccessibility ? backBarRow : titleRow);
            Grid.SetRowSpan(_backButton, backBarAtAccessibility ? 1 : 2);
            // Only the word form re-decides its span: the icon keeps its two-row box, so its geometry
            // on the other headers stays exactly as it was.
            _backSpansSecondaryRow = !backBarAtAccessibility && !string.IsNullOrWhiteSpace(BackText);
            titleColumn = 1;
        }

        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Star });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (hasEyebrow)
        {
            _eyebrowHost = new ContentView { VerticalOptions = LayoutOptions.Start };
            _eyebrowHost.Content = EyebrowContent;
            grid.Children.Add(_eyebrowHost);
            Grid.SetColumn(_eyebrowHost, 0);
            Grid.SetColumnSpan(_eyebrowHost, grid.ColumnDefinitions.Count);
            Grid.SetRow(_eyebrowHost, 0);
        }

        var title = new Label
        {
            VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.WordWrap
        };
        title.SetDynamicResource(StyleProperty,
            string.IsNullOrWhiteSpace(TitleStyle) ? "PageTitle" : TitleStyle);
        SemanticProperties.SetHeadingLevel(title, SemanticHeadingLevel.Level1);
        _titleLabel = title;
        AttachTitleCap(title);

        View titleView = title;
        if (hasTitleIcon)
        {
            var titleWithIcon = new Grid
            {
                ColumnSpacing = AppThemeResources.GetDouble("UiSpaceCompact")
            };
            titleWithIcon.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleWithIcon.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Star });

            _titleIconHost = new ContentView
            {
                Content = TitleIcon,
                VerticalOptions = LayoutOptions.Start
            };
            titleWithIcon.Children.Add(_titleIconHost);
            Grid.SetColumn(_titleIconHost, 0);

            titleWithIcon.Children.Add(title);
            Grid.SetColumn(title, 1);
            titleView = titleWithIcon;
        }

        // The word back control is a pill, not a 44 pt icon slot: without this extra gap the
        // session title starts against its edge and reads as one run of text.
        // Only the inline back pill needs the gap. At an accessibility size the back moves to
        // its own bar and the title spans the full width, so a margin there would indent it.
        if (!string.IsNullOrWhiteSpace(BackText) && !backBarAtAccessibility)
            titleView.Margin = new Thickness(AppThemeResources.GetDouble("UiSpaceTight"), 0, 0, 0);

        grid.Children.Add(titleView);
        Grid.SetRow(titleView, titleRow);
        if (backBarAtAccessibility)
        {
            Grid.SetColumn(titleView, 0);
            Grid.SetColumnSpan(titleView, grid.ColumnDefinitions.Count);
        }
        else
        {
            Grid.SetColumn(titleView, titleColumn);
        }

        _subtitleLabel = new Label { LineBreakMode = LineBreakMode.WordWrap };
        _subtitleLabel.SetDynamicResource(StyleProperty, "MutedLabel");
        grid.Children.Add(_subtitleLabel);
        Grid.SetRow(_subtitleLabel, subtitleRow);
        SetSecondaryColumn(_subtitleLabel, grid.ColumnDefinitions.Count, backBarAtAccessibility);

        _statusHost = new ContentView { VerticalOptions = LayoutOptions.Start, IsVisible = false };
        grid.Children.Add(_statusHost);
        Grid.SetRow(_statusHost, subtitleRow);
        SetSecondaryColumn(_statusHost, grid.ColumnDefinitions.Count, backBarAtAccessibility);

        _actionHost = new ContentView { VerticalOptions = LayoutOptions.Start };
        grid.Children.Add(_actionHost);
        var actionColumn = grid.ColumnDefinitions.Count - 1;
        if (stackActionAtAccessibility)
        {
            Grid.SetRow(_actionHost, actionRow);
            Grid.SetColumn(_actionHost, 0);
            Grid.SetColumnSpan(_actionHost, grid.ColumnDefinitions.Count);
            _actionHost.VerticalOptions = LayoutOptions.Center;
            _actionHost.HorizontalOptions = LayoutOptions.Fill;
        }
        else if (backBarAtAccessibility)
        {
            Grid.SetRow(_actionHost, backBarRow);
            Grid.SetColumn(_actionHost, actionColumn);
            _actionHost.VerticalOptions = LayoutOptions.Center;
            _actionHost.HorizontalOptions = LayoutOptions.End;
        }
        else
        {
            Grid.SetColumn(_actionHost, actionColumn);
            Grid.SetRow(_actionHost, titleRow);
            Grid.SetRowSpan(_actionHost, 2);
        }

        Content = grid;
        ApplyText();
        ApplyAction();
        ApplyStatus();
        ApplyBackRowSpan();
    }

    /// <summary>
    ///     The back affordance centres on the whole header block only when a second line exists. With no
    ///     subtitle or status line it spans two rows, and the row spacing then pushed its centre below the
    ///     title's, so the word “Back” sat low against the page title.
    /// </summary>
    private void ApplyBackRowSpan()
    {
        if (_backButton is null || !_backSpansSecondaryRow)
            return;

        var hasSecondaryLine = _statusHost?.IsVisible == true || _subtitleLabel?.IsVisible == true;
        Grid.SetRowSpan(_backButton, hasSecondaryLine ? 2 : 1);
    }

    /// <summary>Keeps the subtitle and status on the title column, or full width under the accessibility bar.</summary>
    private void SetSecondaryColumn(View view, int columnCount, bool backBarAtAccessibility)
    {
        var titleColumn = ShowBack ? 1 : 0;
        if (backBarAtAccessibility)
        {
            Grid.SetColumn(view, 0);
            Grid.SetColumnSpan(view, columnCount);
            return;
        }

        Grid.SetColumn(view, titleColumn);
    }

    /// <summary>The back button, whose command comes from the page and whose icon from the theme.</summary>
    private View CreateBackButton()
    {
        if (!string.IsNullOrWhiteSpace(BackText))
        {
            var textBack = new Button
            {
                Text = BackText,
                MinimumWidthRequest = AppThemeResources.GetDouble("UiDimension88"),
                LineBreakMode = LineBreakMode.NoWrap,
                Padding = AppThemeResources.GetThickness("UiInsets12_0"),
                HorizontalOptions = LayoutOptions.Start,
                VerticalOptions = LayoutOptions.Center,
                Command = _backProxy
            };
            textBack.SetDynamicResource(StyleProperty, "ButtonSecondary");
            ApplyBackSemantics(textBack);
            return textBack;
        }

        var back = new ImageButton
        {
            BackgroundColor = AppThemeResources.GetRequired<Color>("Transparent"),
            WidthRequest = AppThemeResources.GetDouble("PresentationMinimumTouchSize"),
            HeightRequest = AppThemeResources.GetDouble("PresentationMinimumTouchSize"),
            MinimumWidthRequest = AppThemeResources.GetDouble("PresentationMinimumTouchSize"),
            MinimumHeightRequest = AppThemeResources.GetDouble("PresentationMinimumTouchSize"),
            Padding = AppThemeResources.GetThickness("UiInsets10"),
            Aspect = Aspect.AspectFit,
            VerticalOptions = LayoutOptions.Start,
            Command = _backProxy
        };
        back.SetDynamicResource(ImageButton.SourceProperty, "AdaptiveBackIcon");
        // SemanticProperties.Description is the supported iOS accessible name; the deprecated
        // AutomationProperties.Name resolves to the same label, so it is not set a second time.
        ApplyBackSemantics(back);
        return back;
    }

    /// <summary>Applies the title's size cap, which keeps a long title from overflowing the header.</summary>
    private void ApplyTitleCap()
    {
        _titleCapSubscription?.Dispose();
        _titleCapSubscription = null;
        if (_titleLabel is not null)
            AttachTitleCap(_titleLabel);
    }

    /// <summary>Hooks a freshly built title label to that cap.</summary>
    private void AttachTitleCap(Label title)
    {
        // A compact caption header is already a supporting role; the page-title ceiling would
        // override its 12 pt style with the 30 pt cap at accessibility sizes.
        if (!string.IsNullOrWhiteSpace(TitleStyle) && TitleStyle != "PageTitle")
            return;

        _titleCapSubscription = TitleMaxFontSize > 0
            ? CappedTextSize.Attach(title, "UiFontSize26", TitleMaxFontSize)
            : CappedTextSize.Attach(title, "UiFontSize26", "PresentationAccessibilityTitleMaxFontSize");
    }

    /// <summary>Puts the bound title and subtitle into the labels.</summary>
    private void ApplyText()
    {
        if (_titleLabel is null)
            return;

        _titleLabel.Text = Title;
        if (_subtitleLabel is null)
            return;

        _subtitleLabel.Text = Subtitle;
        // At accessibility sizes the subtitle can take most of the viewport above a form. The page
        // title and the form's own labels carry the context; the subtitle is the expendable line.
        _subtitleLabel.IsVisible = !AccessibilityDecoration.IsAccessibilityTextSize()
            && StatusContent is null
            && !string.IsNullOrWhiteSpace(Subtitle);
        ApplyBackRowSpan();
    }

    /// <summary>Shows the status line only when there is something to say, so an empty row does not take the header's</summary>
    /// height.</summary>
    private void ApplyStatus()
    {
        if (_statusHost is null)
            return;

        if (StatusContent is { } custom)
        {
            _statusHost.Content = null;
            _statusHost.Content = custom;
            _statusHost.IsVisible = true;
        }
        else
        {
            _statusHost.Content = null;
            _statusHost.IsVisible = false;
        }

        // The status view and the text subtitle share one line; the status wins when present.
        if (_subtitleLabel is not null)
            _subtitleLabel.IsVisible = !AccessibilityDecoration.IsAccessibilityTextSize()
                && StatusContent is null
                && !string.IsNullOrWhiteSpace(Subtitle);
        ApplyBackRowSpan();
    }

    /// <summary>Sets the accessible name and hint for either back affordance.</summary>
    private void ApplyBackSemantics()
    {
        if (_backButton is not null)
            ApplyBackSemantics(_backButton);
    }

    /// <summary>Sets the accessible name and hint for a freshly built back affordance.</summary>
    private void ApplyBackSemantics(View back)
    {
        var description = back is Button && !string.IsNullOrWhiteSpace(BackText)
            ? BackText
            : UiTextCatalog.TranslateRuntimeText("Back");
        SemanticProperties.SetDescription(back, description);
        SemanticProperties.SetHint(back, BackHint);
    }

    /// <summary>Whether the page currently supplies any visible portion of an action.</summary>
    private bool HasAction => ActionContent is not null || !string.IsNullOrWhiteSpace(ActionText);

    /// <summary>
    ///     Rebuilds the rows when an action appears or disappears, because reserving the stacked
    ///     accessibility row depends on its presence. Content swaps within an existing action only
    ///     refresh the host in place, and ActionContent can arrive after StackActionAtAccessibility
    ///     in XAML, so presence changes must trigger this rebuild.
    /// </summary>
    private void OnActionPresenceChanged()
    {
        if (_builtWithAction != HasAction)
        {
            Build();
            return;
        }

        ApplyAction();
    }

    /// <summary>Shows the header action only when the page supplied one.</summary>
    private void ApplyAction()
    {
        if (_actionHost is null)
            return;

        if (!string.IsNullOrWhiteSpace(ActionText))
        {
            var button = new Button
            {
                Text = ActionText,
                Command = ActionCommand,
                VerticalOptions = LayoutOptions.Center
            };
            button.SetDynamicResource(StyleProperty, "ButtonSecondary");
            _actionHost.Content = button;
            _actionHost.IsVisible = true;
            return;
        }

        if (ActionContent is { } custom)
        {
            _actionHost.Content = null;
            _actionHost.Content = custom;
            _actionHost.IsVisible = true;
            return;
        }

        _actionHost.Content = null;
        _actionHost.IsVisible = false;
    }
}
