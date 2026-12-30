using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Platform;
using MuscleCuties.Core.Services;
using MuscleCuties.UI.Pages.Nutrition;
using MuscleCuties.UI.Pages.Profile;
using MuscleCuties.UI.Pages.Workout;
using MuscleCuties.UI.Services;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.ViewModels.Common;
using MuscleCuties.UI.ViewModels.Profile;

namespace MuscleCuties.UI.Pages;

/// <summary>
///     Builds the pages behind a tab while the tab is being read, so a tap only has to show them. Building a page is
///     the longest part of opening it. A prepared page is shown once and reads its data again when it is opened.
/// </summary>
internal abstract class PreparedPage : RouteFactory
{
    private static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan BetweenPages = TimeSpan.FromMilliseconds(150);

    private static readonly Dictionary<Type, PreparedPage[]> PagesBehind = new()
    {
        [typeof(WorkoutPage)] = [For<WorkoutSessionPage>(), For<StrengthPlanGenerationPage>()],
        [typeof(NutritionPage)] = [For<FoodLogPage>()],
        [typeof(ProfilePage)] =
        [
            For<ProfilePersonalInfoPage>(), For<ProfileNutritionSettingsPage>(), For<ProfileWorkoutPreferencesPage>(),
            For<ProfileUnitsDisplayPage>(), For<ProfileFeedbackPage>()
        ]
    };

    /// <summary>The one factory of a page type, shared by its route and by the tab that prepares it.</summary>
    public static PreparedPage For<TPage>() where TPage : Page => PreparedPage<TPage>.Factory;

    /// <summary>Prepares the pages behind this tab, one at a time so a touch is never held up by more than one.</summary>
    public static void PrepareBehind(Page tab)
    {
        if (PagesBehind.TryGetValue(tab.GetType(), out var pages))
            PrepareNext(tab, pages, 0, QuietTime);
    }

    /// <summary>Creates the native views of a page that is not on screen yet and lays them out once.</summary>
    public static void Warm(Page page, Page visible)
    {
        if (page.Handler is not null || visible.Handler?.MauiContext is not { } context)
            return;
        var view = page.ToPlatform(context);
        view.Frame = visible.ToPlatform(context).Frame;
        view.LayoutIfNeeded();
    }

    private static void PrepareNext(Page tab, PreparedPage[] pages, int index, TimeSpan delay)
    {
        if (index < pages.Length)
            tab.Dispatcher.DispatchDelayed(delay, () =>
            {
                if (Shell.Current?.CurrentPage != tab)
                    return;
                pages[index].Prepare(tab);
                PrepareNext(tab, pages, index + 1, BetweenPages);
            });
    }

    /// <summary>Builds the page unless one that still fits is already waiting.</summary>
    protected abstract void Prepare(Page tab);
}

/// <summary>A tab with sheets that open from it. They are built ahead with the tab, so the first tap only shows one.</summary>
internal interface ISheetHost
{
    Task PrepareSheetsAsync();
}

/// <summary>The route factory of one page type.</summary>
internal sealed class PreparedPage<TPage> : PreparedPage where TPage : Page
{
    private TPage? _ready;
    private Look? _look;

    private PreparedPage()
    {
    }

    public static PreparedPage<TPage> Factory { get; } = new();

    // The page's view model takes the account's cancellation token when it is built, so a page prepared before a
    // sign-out could not save for the next sign-in. Saved settings and a new day change what a page starts with.
    private sealed record Look(string Language, AppTheme Theme, int Account, int DataRevision, DateTime Day);

    private static Look CurrentLook(IServiceProvider services) =>
        new(LocalizationService.ActiveLanguage, Application.Current?.RequestedTheme ?? AppTheme.Unspecified,
            services.GetRequiredService<ProfileViewModel>().AccountRevision,
            services.GetRequiredService<IAppPreloadService>().DataRevision, DateTime.Today);

    public override Element GetOrCreate() =>
        GetOrCreate(IPlatformApplication.Current?.Services
                    ?? throw new InvalidOperationException("The app services are not ready."));

    /// <summary>Hands the prepared page over once; without one that still fits, builds it now.</summary>
    public override Element GetOrCreate(IServiceProvider services)
    {
        var page = _look == CurrentLook(services) ? _ready : null;
        _ready = null;
        return page ?? services.GetRequiredService<TPage>();
    }

    protected override void Prepare(Page tab)
    {
        if (tab.Handler?.MauiContext is not { } context ||
            (_ready is not null && _look == CurrentLook(context.Services)))
            return;
        _look = CurrentLook(context.Services);
        _ready = context.Services.GetRequiredService<TPage>();
        Warm(_ready, tab);
        // These are short forms with a saved copy: filled ahead, they open with her settings in place.
        if (tab is ProfilePage && _ready.BindingContext is IPageLoadAware form)
            form.LoadDataCommand.Execute(null);
    }
}
