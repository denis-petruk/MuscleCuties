using System.ComponentModel;
using System.Windows.Input;
using Microsoft.Maui.Accessibility;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.ViewModels.Common;

namespace MuscleCuties.UI.Controls.Shared;

/// <summary>The shared first-load state of a page. While content is pending the page's own layout stays visible, the
/// form it names is held still and its unknown inputs are blank; nothing covers the page. A failed first load adds one
/// card with Retry.</summary>
public partial class PageLoadingOverlay : ContentView
{
    public static readonly BindableProperty SuppressErrorProperty = BindableProperty.Create(
        nameof(SuppressError), typeof(bool), typeof(PageLoadingOverlay), false,
        propertyChanged: (bindable, _, _) => ((PageLoadingOverlay)bindable).UpdateVisibility());

    /// <summary>Leaves a page's existing content visible when it presents refresh errors inline.</summary>
    public bool SuppressError
    {
        get => (bool)GetValue(SuppressErrorProperty);
        set => SetValue(SuppressErrorProperty, value);
    }

    public static readonly BindableProperty BackCommandProperty = BindableProperty.Create(
        nameof(BackCommand), typeof(ICommand), typeof(PageLoadingOverlay),
        propertyChanged: (bindable, _, _) => ((PageLoadingOverlay)bindable).OnPropertyChanged(nameof(HasBackCommand)));

    /// <summary>
    /// Optional page-specific failure copy. When it is absent the shared generic line is used, so
    /// pages that do not classify their load failure keep the existing appearance.
    /// </summary>
    public static readonly BindableProperty MessageTextProperty = BindableProperty.Create(
        nameof(MessageText), typeof(string), typeof(PageLoadingOverlay), default(string),
        propertyChanged: (bindable, _, _) => ((PageLoadingOverlay)bindable).NotifyErrorSurfaceChanged());

    /// <summary>
    /// Optional retry command. A page that classifies its failure supplies a command that is absent
    /// when repeating the request cannot succeed, instead of an unconditional retry affordance.
    /// </summary>
    public static readonly BindableProperty RetryCommandProperty = BindableProperty.Create(
        nameof(RetryCommand), typeof(ICommand), typeof(PageLoadingOverlay), default(ICommand),
        propertyChanged: (bindable, _, _) => ((PageLoadingOverlay)bindable).NotifyErrorSurfaceChanged());

    public ICommand? BackCommand
    {
        get => (ICommand?)GetValue(BackCommandProperty);
        set => SetValue(BackCommandProperty, value);
    }

    /// <summary>True when the overlay has a back command.</summary>
    public bool HasBackCommand => BackCommand is not null;

    public string? MessageText
    {
        get => (string?)GetValue(MessageTextProperty);
        set => SetValue(MessageTextProperty, value);
    }

    public ICommand? RetryCommand
    {
        get => (ICommand?)GetValue(RetryCommandProperty);
        set => SetValue(RetryCommandProperty, value);
    }

    /// <summary>The failure copy actually shown: the page's classified message, or the shared line.</summary>
    public string ErrorMessage => string.IsNullOrWhiteSpace(MessageText)
        ? UiTextCatalog.Get(DefaultErrorMessageKey)
        : MessageText!;

    /// <summary>The retry the page allows, or null when no retry can succeed.</summary>
    public ICommand? EffectiveRetryCommand =>
        IsSet(RetryCommandProperty)
            ? RetryCommand
            : (BindingContext as IPageLoadAware)?.LoadDataCommand;

    /// <summary>True when the overlay can retry.</summary>
    public bool HasRetryCommand => EffectiveRetryCommand is not null;

    private const string DefaultErrorMessageKey = "Dashboard_Shared_CouldNotLoadData";
    /// <summary>The form that must not be edited, and must not show default values, before its content is there.</summary>
    public static readonly BindableProperty FormProperty = BindableProperty.Create(
        nameof(Form), typeof(View), typeof(PageLoadingOverlay),
        propertyChanged: (bindable, _, _) => ((PageLoadingOverlay)bindable).UpdateVisibility());

    public View? Form
    {
        get => (View?)GetValue(FormProperty);
        set => SetValue(FormProperty, value);
    }

    /// <summary>The pinned actions of the form, held together with it.</summary>
    public static readonly BindableProperty FormFooterProperty = BindableProperty.Create(
        nameof(FormFooter), typeof(View), typeof(PageLoadingOverlay),
        propertyChanged: (bindable, _, _) => ((PageLoadingOverlay)bindable).UpdateVisibility());

    public View? FormFooter
    {
        get => (View?)GetValue(FormFooterProperty);
        set => SetValue(FormFooterProperty, value);
    }

    private readonly List<VisualElement> _blankedInputs = [];
    private bool _isFormHeld;
    private bool _wasError;

    /// <summary>Initializes the control and follows its view model's loading state.</summary>
    public PageLoadingOverlay()
    {
        InitializeComponent();
        _ = ViewModelSubscriptionBinding.BindToControl<INotifyPropertyChanged>(this,
            OnViewModelPropertyChanged);
        BindingContextChanged += (_, _) =>
        {
            NotifyErrorSurfaceChanged();
            UpdateVisibility();
        };
        UpdateVisibility();
    }

    /// <summary>Follows the page's load state.</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(IPageLoadAware.IsPageLoading) or nameof(IPageLoadAware.IsContentPending)
            or nameof(IPageLoadAware.IsLoadError))
            UpdateVisibility();
    }

    /// <summary>Republishes the error text and actions after one of them changed.</summary>
    private void NotifyErrorSurfaceChanged()
    {
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(EffectiveRetryCommand));
        OnPropertyChanged(nameof(HasRetryCommand));
    }

    /// <summary>Applies the state on the UI thread.</summary>
    private void UpdateVisibility()
    {
        if (MainThread.IsMainThread)
        {
            ApplyVisibility();
            return;
        }

        MainThread.BeginInvokeOnMainThread(ApplyVisibility);
    }

    /// <summary>Holds or releases the form and shows the error card. There is no loading surface.</summary>
    private void ApplyVisibility()
    {
        var state = PageFirstLoadState.For(BindingContext as IPageLoadAware, SuppressError);
        HoldForm(state.HoldsForm);
        IsVisible = state.ShowsError;
        if (state.ShowsError && !_wasError)
            SemanticScreenReader.Default.Announce(ErrorMessage);
        _wasError = state.ShowsError;
    }

    /// <summary>Keeps every input's place while its value is unknown, so nothing moves when the value arrives.</summary>
    private void HoldForm(bool hold)
    {
        if (Form is null || hold == _isFormHeld)
            return;

        _isFormHeld = hold;
        Form.InputTransparent = hold;
        if (FormFooter is not null)
            FormFooter.InputTransparent = hold;
        if (hold)
        {
            BlankInputs(Form);
            return;
        }

        foreach (var input in _blankedInputs)
            input.Opacity = 1;
        _blankedInputs.Clear();
    }

    private void BlankInputs(VisualElement element)
    {
        if (element is InputView or ThemedPicker or Microsoft.Maui.Controls.Switch)
        {
            element.Opacity = 0;
            _blankedInputs.Add(element);
            return;
        }

        foreach (var child in AnimatedModalView.EnumerateChildren(element))
            BlankInputs(child);
    }
}
