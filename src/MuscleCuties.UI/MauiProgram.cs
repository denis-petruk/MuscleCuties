using CommunityToolkit.Maui;
using MauiIcons.Fluent;
using Microsoft.Maui.Storage;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Data;
using MuscleCuties.Core.Services.Notifications;
using MuscleCuties.Core.Models.Workout.Planning;
using MuscleCuties.Core.Services;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Services.Health;
using MuscleCuties.Core.Services.Quiz;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.Composition;
using MuscleCuties.UI.Navigation;
using MuscleCuties.UI.Pages;
using MuscleCuties.UI.Pages.Auth;
using MuscleCuties.UI.Pages.Cycle;
using MuscleCuties.UI.Pages.Dashboard;
using MuscleCuties.UI.Pages.Nutrition;
using MuscleCuties.UI.Pages.Onboarding;
using MuscleCuties.UI.Pages.Profile;
using MuscleCuties.UI.Pages.Startup;
using MuscleCuties.UI.Pages.Workout;
using MuscleCuties.UI.Services;
using MuscleCuties.UI.Services.Auth;
using MuscleCuties.UI.Services.Dashboard;
using MuscleCuties.UI.Services.Navigation;
using MuscleCuties.UI.Services.Nutrition;
using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.Services.Notifications;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.Services.Workout;
using MuscleCuties.UI.ViewModels.Auth;
using MuscleCuties.UI.ViewModels.Cycle;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UI.ViewModels.Nutrition;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UI.ViewModels.Quiz;
using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Account.Otp;
using MuscleCuties.UseCases.Features.Account.Otp.Contracts;
using MuscleCuties.UseCases.Features.Account.Recovery;
using MuscleCuties.UseCases.Features.Account.Recovery.Contracts;
using MuscleCuties.UseCases.Features.Account.Registration;
using MuscleCuties.UseCases.Features.Account.Registration.Contracts;
using MuscleCuties.UseCases.Features.Account.SignIn;
using MuscleCuties.UseCases.Features.Account.SignIn.Contracts;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Cycle.DailyLog;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseEdit;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn;
using MuscleCuties.UseCases.Features.Dashboard.CheckIn.Contracts;
using MuscleCuties.UseCases.Features.Dashboard.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Hydration;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.DailyLog;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using MuscleCuties.UseCases.Features.Onboarding.ProfileSetup;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using MuscleCuties.UseCases.Features.Profile.Feedback;
using MuscleCuties.UseCases.Features.Profile.NutritionSettings;
using MuscleCuties.UseCases.Features.Profile.Overview;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.UseCases.Features.Profile.WorkoutPreferences;
using MuscleCuties.UseCases.Features.Workout.Archive;
using MuscleCuties.UseCases.Features.Workout.Contracts;
using MuscleCuties.UseCases.Features.Workout.Injury;
using MuscleCuties.UseCases.Features.Workout.Overview;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Session;

namespace MuscleCuties.UI;

/// <summary>Builds the MAUI app: fonts and icons, handler tweaks, every service, view model and page, then the</summary>
/// navigation callbacks the view models are given instead of a navigation service.</summary>
public static class MauiProgram
{
    private const string WorkoutPreferencesAfterOnboardingContextKey = "workout-preferences-after-onboarding";

    /// <summary>Composes the app and returns it to the platform entry point.</summary>
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();

        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseFluentMauiIcons()
            .ConfigurePlatformInputHandlers()
#if IOS
            .ConfigureMauiHandlers(handlers => handlers.AddHandler<
                MuscleCuties.UI.Controls.Exercise.ExerciseLoopView,
                MuscleCuties.UI.Platforms.iOS.Handlers.ExerciseLoopViewHandler>()
                .AddHandler<MuscleCuties.UI.Controls.Shared.TileArtView,
                    MuscleCuties.UI.Platforms.iOS.Handlers.TileArtViewHandler>()
                .AddHandler<Shell, MuscleCuties.UI.Platforms.iOS.Handlers.BloomShellRenderer>())
#endif
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("Nunito-Regular.ttf", "Nunito");
                fonts.AddFont("Nunito-SemiBold.ttf", "NunitoSemibold");
                fonts.AddFont("Literata-SemiBold.ttf", "LiterataSemibold");
            });

        var services = builder.Services;
        services.RegisterPlatformServices();
        services.RegisterTransportServices();
        services.RegisterDomainAndApplicationServices();
        services.RegisterWorkoutPlanningServices();
        services.AddSingleton<IRollingPlanGateway>(sp => new CloudRollingPlanStore(
            sp.GetRequiredService<IMuscleCutiesBackendApiClient>(),
            sp.GetRequiredService<ILocalCacheService>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp =>
        {
            var gateway = new CloudWorkoutSessionActionStore(sp.GetRequiredService<IMuscleCutiesBackendApiClient>());
            return new WorkoutFinishRecovery(sp.GetRequiredService<ITokenStorage>(), RollingAccountIdProvider(sp),
                gateway.ReadExactAsync, new WorkoutSessionActionUseCase(gateway));
        });
        services.AddSingleton<MuscleCuties.UI.ViewModels.Workout.ReadyWorkoutStateTracker>(sp =>
            new MuscleCuties.UI.ViewModels.Workout.ReadyWorkoutStateTracker(
                sp.GetRequiredService<IRollingPlanGateway>(), RollingAccountIdProvider(sp),
                recoverFinish: sp.GetRequiredService<WorkoutFinishRecovery>().RecoverAsync,
                acceptTimeZone: token => sp.GetRequiredService<IWorkoutAccountCalendarClient>()
                    .UpdateForegroundTimeZoneAsync(token)));
        services.AddSingleton<WorkoutStartIntent>(sp =>
        {
            var gateway = new CloudWorkoutSessionActionStore(sp.GetRequiredService<IMuscleCutiesBackendApiClient>());
            return new(gateway.ReadExactAsync, gateway.StartReadyAsync,
                route => NavigateWithContextAsync(sp, nameof(WorkoutSessionPage), "readySession", route),
                sp.GetRequiredService<ITokenStorage>(), sp.GetRequiredService<WorkoutSessionCopies>(),
                (route, opening) =>
                {
                    if (opening is not null)
                        sp.GetRequiredService<INavigationContextService>().Set("workoutOpening", opening);
                    return NavigateWithContextAsync(sp, nameof(WorkoutSessionPage), "readySession", route);
                });
        });
        // The workouts Today and Train offer, read ahead so the session page opens with its exercises.
        services.AddSingleton(sp =>
        {
            var gateway = new CloudWorkoutSessionActionStore(sp.GetRequiredService<IMuscleCutiesBackendApiClient>());
            var sessions = new WorkoutSessionActionUseCase(gateway);
            var clock = sp.GetRequiredService<TimeProvider>();
            var copies = new WorkoutSessionCopies(sessions.GetDetailAsync,
                new CachedScreen<WorkoutDetailCopies>(sp.GetRequiredService<ILocalCacheService>(), clock,
                    "workout-details", schemaVersion: 1, dateBound: true,
                    comparer: JsonValueEqualityComparer<WorkoutDetailCopies>.Instance),
                RollingAccountIdProvider(sp), clock);
            sp.GetRequiredService<ReadyWorkoutStateTracker>().Changed +=
                state => _ = copies.FollowAsync(state, gateway.ReadExactAsync);
            return copies;
        });
        services.AddSingleton<IProtectedPhaseVisibilityStorage, SecureStoragePhaseVisibilityStorage>();
        services.AddSingleton<PhaseVisibilityStore>();
        services.AddSingleton<IDeviceAuthenticator, LocalDeviceAuthenticator>();
        services.AddSingleton(sp => new PhotoLock(
            sp.GetRequiredService<IDeviceAuthenticator>(),
            sp.GetRequiredService<IProtectedPhaseVisibilityStorage>(),
            sp.GetRequiredService<ICurrentProfileUserIdProvider>().GetCurrentUserIdAsync));
        services.AddTransient<PhotoLockSettingViewModel>();
        services.AddSingleton<ReminderSettings>();
        services.AddSingleton(sp => new ReminderScheduler(
            sp.GetRequiredService<ReminderSettings>(),
            sp.GetRequiredService<ILocalNotificationService>(),
            (userId, on) => ApplyDailyRemindersAsync(sp, userId, on),
            async () => await sp.GetRequiredService<HydrationClient>().ReadReminderAsync(CancellationToken.None)
                is { OptedIn: true } water ? water.LocalTimes : [],
            () => ReadWorkoutDaysAsync(sp)));
        services.AddTransient(sp => new RemindersViewModel(
            sp.GetRequiredService<ReminderSettings>(),
            () => ((App)Application.Current!).RescheduleRemindersAsync()));
        services.AddSingleton(sp => new AdaptivePhaseContext(
            sp.GetRequiredService<ICurrentProfileUserIdProvider>(),
            sp.GetRequiredService<ICycleOverviewUseCase>(),
            sp.GetRequiredService<PhaseVisibilityStore>(),
            () => DateTime.Today));
        RegisterViewModels(services);
        RegisterPages(services);

        builder.ConfigureAppLogging();

        return builder.Build();
    }

    private static async Task ApplyDailyRemindersAsync(IServiceProvider services, int userId, bool on)
    {
        using var scope = services.CreateScope();
        var cycle = scope.ServiceProvider.GetRequiredService<ICyclePhaseNotificationService>();
        if (!on)
        {
            await cycle.CancelAsync(userId);
            await services.GetRequiredService<ILocalNotificationService>()
                .CancelAsync(DailyCheckInNotificationService.CheckInReminderId);
            return;
        }

        var checkIn = scope.ServiceProvider.GetRequiredService<IDailyCheckInNotificationService>();
        await DataLoadScheduler.RunAsync(() => cycle.NotifyIfPhaseChangedAsync(userId));
        await DataLoadScheduler.RunAsync(() => checkIn.ScheduleCheckInReminderAsync(userId));
    }

    private static async Task<IReadOnlyList<DayOfWeek>> ReadWorkoutDaysAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var preferences = await scope.ServiceProvider
            .GetRequiredService<IProfileWorkoutPreferencesUseCase>().LoadAsync();
        return preferences?.AvailableWeekdays.Select(day => (DayOfWeek)day).ToArray() ?? [];
    }

    /// <summary>Registers the view models and the navigation callbacks they call. Each callback decides the route and</summary>
    /// any context the destination needs, so a view model never names a page.</summary>
    private static void RegisterViewModels(IServiceCollection services)
    {
        services.AddTransient<LoginViewModel>(sp => new LoginViewModel(
            sp.GetRequiredService<IAccountSignInUseCase>(),
            sp.GetRequiredService<IAccountLoginScheduler>(),
            () => NavigateAfterLoginAsync(sp),
            () => NavigateToProfileSetupAfterLoginAsync(sp),
            () => NavigateToAsync(nameof(RegisterPage)),
            sp.GetRequiredService<IPlatformAccountSignInAdapter>(),
            () => NavigateToAsync(nameof(PasswordRecoveryPage)),
            sp.GetRequiredService<IPhotoCacheAccountLifecycle>()));

        services.AddTransient<PasswordRecoveryViewModel>(sp => new PasswordRecoveryViewModel(
            sp.GetRequiredService<IAccountRecoveryUseCase>(),
            () => NavigateToAsync(".."),
            email => _ = NavigateToPasswordUpdatedLoginAsync(sp, email)));

        services.AddTransient<OtpVerificationViewModel>(sp => new OtpVerificationViewModel(
            sp.GetRequiredService<IRegistrationOtpUseCase>(),
            () => NavigateAuthenticatedAsync($"//{nameof(ProfileSetupPage)}"),
            () => NavigateToAsync("..")));

        services.AddTransient<RegisterViewModel>(sp => new RegisterViewModel(
            sp.GetRequiredService<IAccountRegistrationUseCase>(),
            sp.GetRequiredService<IAccountSignInUseCase>(),
            sp.GetRequiredService<IPlatformAccountSignInAdapter>(),
            () => NavigateAuthenticatedAsync($"//{nameof(ProfileSetupPage)}"),
            () => NavigateToAsync(".."),
            () => NavigateThenPreloadDashboardAsync(sp, preloadRemaining: false),
            email => NavigateToExistingLoginAsync(sp, email),
            () => NavigateToAsync(nameof(OtpVerificationPage)),
            () => NavigateToAsync(nameof(ProfilePrivacyPage)),
            photoCacheAccountLifecycle: sp.GetRequiredService<IPhotoCacheAccountLifecycle>(),
            navigateToLoginAsync: () => NavigateToAsync("//LoginPage")));

        services.AddSingleton<QuizQuestionCache>();

        services.AddTransient<QuizViewModel>(sp => new QuizViewModel(
            sp.GetRequiredService<IOnboardingQuizUseCase>(),
            () => NavigateAfterOnboardingAsync(sp),
            () => NavigateToAsync("//LoginPage"),
            () => NavigateAuthenticatedAsync($"//{nameof(ProfileSetupPage)}"),
            () => sp.GetRequiredService<INavigationContextService>()
                .Set(WorkoutPreferencesAfterOnboardingContextKey, true),
            weekdays => sp.GetRequiredService<INavigationContextService>()
                .Set(ProfileWorkoutPreferencesViewModel.OnboardingWeekdaysContextKey, weekdays),
            /// <summary>Saves the glute-focus answer the quiz collected.</summary>
            async gluteFocus =>
            {
                var preferencesUseCase = sp.GetRequiredService<IProfileWorkoutPreferencesUseCase>();
                var preferences = await preferencesUseCase.LoadAsync();
                return preferences is not null && (preferences.GluteFocus == gluteFocus ||
                    await preferencesUseCase.SaveAsync(preferences with { GluteFocus = gluteFocus }) ==
                    WorkoutPreferencesSaveOutcome.Saved);
            }));

        services.AddTransient<ProfileSetupViewModel>(sp => new ProfileSetupViewModel(
            sp.GetRequiredService<IProfileSetupUseCase>(),
            () =>
            {
                sp.GetRequiredService<FirstEntryOffer>().Arm();
                return NavigateThenPreloadDashboardAsync(sp, preloadRemaining: false);
            },
            () => LeaveProfileSetupAsync(sp),
            sp.GetRequiredService<IOnboardingQuizUseCase>(),
            () => NavigateToAsync("//LoginPage"),
            () => sp.GetRequiredService<IPendingRegistrationService>().FormDraft,
            draft => sp.GetRequiredService<IPendingRegistrationService>().SaveFormDraftAsync(draft),
            needsPassword: () => sp.GetRequiredService<IPendingRegistrationService>().NeedsPassword,
            setPassword: password => sp.GetRequiredService<IPendingRegistrationService>().SetPassword(password),
            navigateToExistingLoginAsync: email =>
            {
                sp.GetRequiredService<INavigationContextService>().Set(LoginPage.ExistingEmailContextKey, email);
                return NavigateToAsync("//LoginPage");
            }));

        services.AddSingleton(new FirstEntryOffer(
            () => Preferences.Default.Get(FirstEntryOffer.PreferenceKey, false),
            value => Preferences.Default.Set(FirstEntryOffer.PreferenceKey, value)));
        services.AddSingleton<DashboardViewModel>(sp => new DashboardViewModel(
            sp.GetRequiredService<IDashboardOverviewUseCase>(),
            sp.GetRequiredService<IWorkoutInjuryUseCase>(),
            sp.GetRequiredService<IDailyCheckInUseCase>(),
            sp.GetRequiredService<ICyclePhaseProjectionUseCase>(),
            sp.GetRequiredService<IProfileUnitsUseCase>(),
            () => NavigateToAsync("//CyclePage"),
            () => NavigateToAsync("//WorkoutPage"),
            workoutDayId => NavigateWithContextAsync(sp, nameof(WorkoutSessionPage), "workoutDayId", workoutDayId),
            () => NavigateToAsync("//NutritionPage"),
            () => sp.GetRequiredService<IAppPreloadService>().InvalidateDashboard(),
            sp.GetService<UseCases.Features.Nutrition.DailyLog.INutritionChangeNotifier>(),
            () => NavigateToAsync(nameof(PhotoJourneyVaultPage)),
            healthSync: sp.GetService<IHealthSyncService>(),
            userIdProvider: sp.GetService<ICurrentProfileUserIdProvider>(),
            personalInfo: sp.GetService<IProfilePersonalInfoUseCase>(),
            phaseContext: sp.GetRequiredService<AdaptivePhaseContext>(),
            rollingGateway: sp.GetService<IRollingPlanGateway>(),
            rollingAccountIdProvider: RollingAccountIdProvider(sp),
            readyWorkoutTracker: sp.GetRequiredService<MuscleCuties.UI.ViewModels.Workout.ReadyWorkoutStateTracker>(),
            startIntent: sp.GetRequiredService<MuscleCuties.UI.ViewModels.Workout.WorkoutStartIntent>(),
            openWorkoutHistoryAsync: () => NavigateToAsync(nameof(WorkoutHistoryPage)),
            openQuickAddMealAsync: () => NavigateToAsync("//NutritionPage?quickAdd=meal"),
            openTrainingSetupAsync: () => NavigateToAsync(nameof(ProfileWorkoutPreferencesPage)),
            signInAgainAsync: () => (Application.Current as App)?.SignInAgainAsync() ?? Task.CompletedTask,
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            firstEntryOffer: sp.GetRequiredService<FirstEntryOffer>(),
            readSavedWeekAsync: token => sp.GetRequiredService<WorkoutViewModel>().ReadSavedWeekAsync(token),
            sessionCopies: sp.GetRequiredService<WorkoutSessionCopies>(),
            nutrition: sp.GetRequiredService<NutritionViewModel>()));

        services.AddSingleton(sp => new CachedScreen<MuscleCuties.UI.Models.UI.Cycle.CycleTabSnapshot>(
            sp.GetRequiredService<ILocalCacheService>(),
            sp.GetRequiredService<TimeProvider>(),
            "cycle-tab",
            schemaVersion: 1,
            dateBound: true,
            comparer: JsonValueEqualityComparer<MuscleCuties.UI.Models.UI.Cycle.CycleTabSnapshot>.Instance));
        services.AddSingleton<CycleViewModel>(sp => new CycleViewModel(
            sp.GetRequiredService<ICycleOverviewUseCase>(),
            sp.GetRequiredService<ICyclePhaseProjectionUseCase>(),
            sp.GetRequiredService<ICycleDailyLogUseCase>(),
            sp.GetRequiredService<ICyclePhaseEditUseCase>(),
            sp.GetRequiredService<IProfileRefreshNotifier>(),
            sp.GetRequiredService<IDashboardOverviewUseCase>(),
            phase => NavigateWithContextAsync(sp, nameof(CyclePhaseDetailPage), "phase", phase),
            () => DateTime.Today,
            () => NavigateToAsync(nameof(ProfilePersonalInfoPage)),
            sp.GetRequiredService<AdaptivePhaseContext>(),
            sp.GetRequiredService<CachedScreen<MuscleCuties.UI.Models.UI.Cycle.CycleTabSnapshot>>(),
            RollingAccountIdProvider(sp)));

        services.AddTransient<CyclePhaseDetailViewModel>(sp =>
            new CyclePhaseDetailViewModel(
                () => NavigateToAsync(".."),
                () => NavigateToAsync("//CyclePage?quickLog=1"),
                sp.GetRequiredService<ICycleOverviewUseCase>(),
                sp.GetRequiredService<ICyclePhaseProjectionUseCase>(),
                tabScreen: sp.GetRequiredService<CachedScreen<MuscleCuties.UI.Models.UI.Cycle.CycleTabSnapshot>>()));

        services.AddSingleton(_ => new MuscleCuties.UI.Models.UI.Nutrition.LoadedNutritionDay());
        services.AddSingleton<NutritionViewModel>(sp => new NutritionViewModel(
            sp.GetRequiredService<INutritionOverviewUseCase>(),
            sp.GetRequiredService<IFoodCatalogSearchUseCase>(),
            sp.GetRequiredService<IRecipePortionUseCase>(),
            NavigateToAsync,
            sp.GetService<UseCases.Features.Nutrition.DailyLog.INutritionChangeNotifier>(),
            sp.GetRequiredService<ILookupBarcodeUseCase>(),
            sp.GetRequiredService<IBarcodeScannerHardwareService>(),
            sp.GetRequiredService<IGetRecipesAndTemplatesUseCase>(),
            healthSync: sp.GetService<IHealthSyncService>(),
            userIdProvider: sp.GetService<ICurrentProfileUserIdProvider>(),
            personalInfoUseCase: sp.GetService<IProfilePersonalInfoUseCase>(),
            phaseContext: sp.GetRequiredService<AdaptivePhaseContext>(),
            dailyLogUseCase: sp.GetRequiredService<INutritionDailyLogUseCase>(),
            clock: sp.GetRequiredService<TimeProvider>(),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            accountIdProvider: RollingAccountIdProvider(sp),
            loadedDay: sp.GetRequiredService<MuscleCuties.UI.Models.UI.Nutrition.LoadedNutritionDay>(),
            createAddFood: sp.GetRequiredService<FoodLogViewModel>));

        services.AddSingleton(sp => new CachedScreen<MuscleCuties.UseCases.Features.Workout.Overview.Contracts.WorkoutOverviewResponse>(
            sp.GetRequiredService<ILocalCacheService>(),
            sp.GetRequiredService<TimeProvider>(),
            "workout-overview",
            schemaVersion: 1,
            dateBound: true,
            comparer: JsonValueEqualityComparer<MuscleCuties.UseCases.Features.Workout.Overview.Contracts.WorkoutOverviewResponse>.Instance));
        services.AddSingleton(sp => new CachedScreen<MuscleCuties.UI.Models.UI.Workout.WorkoutAdvisoryCopy>(
            sp.GetRequiredService<ILocalCacheService>(),
            sp.GetRequiredService<TimeProvider>(),
            "workout-advisories",
            schemaVersion: 1,
            dateBound: true,
            comparer: JsonValueEqualityComparer<MuscleCuties.UI.Models.UI.Workout.WorkoutAdvisoryCopy>.Instance));
        services.AddSingleton<WorkoutViewModel>(sp => new WorkoutViewModel(
            sp.GetRequiredService<IWorkoutOverviewUseCase>(),
            sp.GetRequiredService<IWorkoutInjuryUseCase>(),
            NavigateToAsync,
            workoutDayId => NavigateWithContextAsync(sp, nameof(WorkoutSessionPage), "workoutDayId", workoutDayId),
            sp.GetRequiredService<IStrengthStyleOfferClient>(),
            /// <summary>Lets the user pick among the offered strength styles.</summary>
            async offer =>
            {
                var alternatives = offer.AlternativeStyleIds
                    .Select(id => (WorkoutActivityDto)id)
                    .Where(WorkoutPlanningConstants.StrengthActivities.Contains)
                    .Distinct()
                    .ToArray();
                if (alternatives.Length == 0) return null;
                if (alternatives.Length == 1) return alternatives[0];
                var labels = alternatives.ToDictionary(
                    style => StrengthPlanGenerationDisplayMapper.ActivityLabel(style), style => style);
                var selected = await MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayActionSheetAsync(
                    UiTextCatalog.Get("Workout_StyleOffer_Title"),
                    UiTextCatalog.Get("Workout_StyleOffer_Keep"), null, labels.Keys.ToArray()));
                return selected is not null && labels.TryGetValue(selected, out var style) ? style : null;
            },
            style => NavigateWithContextAsync(sp, nameof(StrengthPlanGenerationPage),
                StrengthPlanGenerationViewModel.OfferedStrengthStyleContextKey, style),
            sessionActions: sp.GetRequiredService<IWorkoutSessionActionUseCase>(),
            openCompletedWorkoutAsync: async sessionId =>
            {
                var context = sp.GetRequiredService<INavigationContextService>();
                context.Set(WorkoutHistoryViewModel.CompletedSessionContextKey, sessionId);
                try { await NavigateToAsync(nameof(WorkoutHistoryPage)); }
                catch
                {
                    context.TryTake<Guid>(WorkoutHistoryViewModel.CompletedSessionContextKey, out _);
                    throw;
                }
            },
            phaseContext: sp.GetRequiredService<AdaptivePhaseContext>(),
            rollingGateway: sp.GetService<IRollingPlanGateway>(),
            rollingAccountIdProvider: RollingAccountIdProvider(sp),
            readyWorkoutTracker: sp.GetRequiredService<MuscleCuties.UI.ViewModels.Workout.ReadyWorkoutStateTracker>(),
            startIntent: sp.GetRequiredService<MuscleCuties.UI.ViewModels.Workout.WorkoutStartIntent>(),
            overviewScreen: sp.GetRequiredService<CachedScreen<MuscleCuties.UseCases.Features.Workout.Overview.Contracts.WorkoutOverviewResponse>>(),
            advisoryScreen: sp.GetRequiredService<CachedScreen<MuscleCuties.UI.Models.UI.Workout.WorkoutAdvisoryCopy>>(),
            sessionCopies: sp.GetRequiredService<WorkoutSessionCopies>(),
            readSessionAsync: new CloudWorkoutSessionActionStore(sp.GetRequiredService<IMuscleCutiesBackendApiClient>()).ReadExactAsync)
        {
            PlanAdjusted = () => sp.GetRequiredService<DashboardViewModel>().Invalidate()
        });

        services.AddTransient<StrengthPlanGenerationViewModel>(sp => new StrengthPlanGenerationViewModel(
            sp.GetRequiredService<IStrengthPlanProposalClientV020>(),
            sp.GetRequiredService<IProfileWorkoutPreferencesUseCase>(),
            sp.GetRequiredService<IWorkoutArchiveUseCase>(),
            sp.GetRequiredService<IProfileRefreshNotifier>(),
            () => NavigateToAsync(".."),
            async () =>
            {
                await NavigateToAsync("//WorkoutPage");
                _ = PreloadTabsAsync(sp.GetRequiredService<IAppPreloadService>());
            },
            NavigateFromPlanToWorkoutPreferencesAsync,
            sp.GetRequiredService<INavigationContextService>(),
            summary => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(
                UiTextCatalog.Get("Workout_Generation_ReplacementTitle"), summary,
                UiTextCatalog.Get("Workout_Generation_ApplyPlan"),
                UiTextCatalog.Get("Workout_Generation_ReplacementCancel"))),
            async () =>
            {
                await NavigateToAsync("//DashboardPage");
                await ResetTrainStackAsync();
                _ = PreloadTabsAsync(sp.GetRequiredService<IAppPreloadService>());
            },
            sp.GetRequiredService<IWorkoutAccountCalendarClient>(),
            overview: sp.GetRequiredService<IWorkoutOverviewUseCase>(),
            personalInfo: sp.GetService<IProfilePersonalInfoUseCase>(),
            showCoverageNoticeAsync: message => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(
                UiTextCatalog.Get("Workout_Generation_CoverageNoticeTitle"), message,
                UiTextCatalog.Get("Common_Done"))),
            formScreen: new CachedScreen<StrengthPlanFormCopy>(sp.GetRequiredService<ILocalCacheService>(),
                TimeProvider.System, "plan-form", 1),
            accountIdProvider: RollingAccountIdProvider(sp),
            hasPlanOnTrain: sp.GetRequiredService<WorkoutViewModel>().ReadyWorkout.PlanId is not null));

        // P10: one shared haptic channel. The session view model fires it only on set logged, pain tap and stop tap.
        services.AddSingleton<IHapticFeedback>(HapticFeedback.Default);
        services.AddTransient<WorkoutSessionViewModel>(sp => new WorkoutSessionViewModel(
            sp.GetRequiredService<IWorkoutSessionActionUseCase>(),
            sp.GetRequiredService<ICycleOverviewUseCase>(),
            route => NavigateToAsync(route),
            sp.GetRequiredService<IStrengthPlanProposalClientV020>(),
            ConfirmHiitHistoryAsync,
            () => NavigateToAsync(nameof(StrengthPlanGenerationPage)),
            workoutDayId =>
            {
                sp.GetRequiredService<DashboardViewModel>().InvalidateFinishedWorkout(workoutDayId);
                // Mark the planned day locally so Train shows Completed on return, without a reload.
                sp.GetRequiredService<WorkoutViewModel>().MarkSessionCompleted(workoutDayId);
                return Task.CompletedTask;
            },
            rollingGateway: sp.GetService<IRollingPlanGateway>(),
            rollingAccountIdProvider: RollingAccountIdProvider(sp),
            startReadyAsync: command => new CloudWorkoutSessionActionStore(
                sp.GetRequiredService<IMuscleCutiesBackendApiClient>()).StartReadyAsync(command),
            protectedRecovery: sp.GetRequiredService<ITokenStorage>(),
            finishRecovery: sp.GetRequiredService<WorkoutFinishRecovery>(),
            clock: sp.GetRequiredService<TimeProvider>(),
            planAdjustedAsync: () =>
            {
                // Both roots re-read the shared ready decision on their next appearance.
                sp.GetRequiredService<WorkoutViewModel>().Invalidate();
                sp.GetRequiredService<DashboardViewModel>().Invalidate();
                return Task.CompletedTask;
            },
            accountCancellation: sp.GetRequiredService<ProfileViewModel>().AccountCancellationToken,
            copies: sp.GetRequiredService<WorkoutSessionCopies>(),
            haptics: sp.GetRequiredService<IHapticFeedback>(),
            openHistoryAsync: async sessionId =>
            {
                var context = sp.GetRequiredService<INavigationContextService>();
                context.Set(WorkoutHistoryViewModel.CompletedSessionContextKey, sessionId);
                try { await NavigateToAsync(nameof(WorkoutHistoryPage)); }
                catch
                {
                    context.TryTake<Guid>(WorkoutHistoryViewModel.CompletedSessionContextKey, out _);
                    throw;
                }
            }));

        services.AddTransient<HydrationClient>();
        services.AddTransient<BodyMeasurementClient>();
        services.AddTransient<FoodLogViewModel>(sp => new FoodLogViewModel(
            sp.GetRequiredService<INutritionDailyLogUseCase>(),
            sp.GetRequiredService<IRecipePortionUseCase>(),
            MuscleCuties.UI.Services.Nutrition.NutritionPresentationMapper.FromWaterQuickAddDefaults(
                sp.GetRequiredService<IGetWaterQuickAddDefaultsUseCase>().Execute()),
            () => NavigateToAsync(".."),
            sp.GetService<UseCases.Features.Nutrition.DailyLog.INutritionChangeNotifier>(),
            sp.GetRequiredService<ILookupBarcodeUseCase>(),
            sp.GetRequiredService<IBarcodeScannerHardwareService>(),
            sp.GetRequiredService<ISaveMealTemplateUseCase>(),
            sp.GetRequiredService<IGetRecipesAndTemplatesUseCase>(),
            sp.GetRequiredService<ICreateRecipeUseCase>(),
            sp.GetRequiredService<INutritionOverviewUseCase>(),
            sp.GetRequiredService<HydrationClient>(),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            accountIdProvider: RollingAccountIdProvider(sp),
            clock: sp.GetRequiredService<TimeProvider>(),
            loadedDay: sp.GetRequiredService<MuscleCuties.UI.Models.UI.Nutrition.LoadedNutritionDay>(),
            userIdProvider: sp.GetService<ICurrentProfileUserIdProvider>()));

        services.AddSingleton(sp => new CachedScreen<MuscleCuties.UI.Models.UI.Workout.WorkoutHistoryFirstPage>(
            sp.GetRequiredService<ILocalCacheService>(),
            sp.GetRequiredService<TimeProvider>(),
            "workout-history-first",
            schemaVersion: 1,
            comparer: JsonValueEqualityComparer<MuscleCuties.UI.Models.UI.Workout.WorkoutHistoryFirstPage>.Instance));
        services.AddTransient<WorkoutHistoryViewModel>(sp => new WorkoutHistoryViewModel(
            sp.GetRequiredService<IWorkoutArchiveUseCase>(),
            () => NavigateToAsync(".."),
            firstPageScreen: sp.GetRequiredService<CachedScreen<MuscleCuties.UI.Models.UI.Workout.WorkoutHistoryFirstPage>>(),
            accountIdProvider: RollingAccountIdProvider(sp)));

        services.AddSingleton<ProfileViewModel>(sp => new ProfileViewModel(
            sp.GetRequiredService<IProfileOverviewUseCase>(),
            sp.GetRequiredService<IProfileRefreshNotifier>(),
            () => NavigateToAsync("//LoginPage"),
            NavigateToAsync,
            sp.GetRequiredService<ILocalPhotoCacheService>(),
            sp.GetRequiredService<AdaptivePhaseContext>(),
            sp.GetRequiredService<PhotoLock>(),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            accountIdProvider: RollingAccountIdProvider(sp),
            navigateAfterDeletionAsync: async manualAppleRevocationRequired =>
            {
                using var accountLease = await sp.GetRequiredService<AccountSessionGate>().EnterAsync();
                if ((await sp.GetRequiredService<IBackendSessionTokenStore>().ReadTokensAsync())?.AccountId is { } replacement && replacement != Guid.Empty)
                    return;
                sp.GetRequiredService<INavigationContextService>().Set(LoginPage.AccountDeletedContextKey, manualAppleRevocationRequired);
                await NavigateToAsync("//LoginPage");
            }));

        services.AddTransient<PhotoJourneyVaultViewModel>(sp => new PhotoJourneyVaultViewModel(
            sp.GetRequiredService<IPhotoVaultUseCase>(),
            () => NavigateToAsync(".."),
            sp.GetRequiredService<PhotoLock>(),
            () => sp.GetRequiredService<ProfileViewModel>().AccountRevision,
            () => sp.GetRequiredService<ProfileViewModel>().AccountCancellationToken,
            () => NavigateToAsync(nameof(ProfilePrivacyPage)),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            accountIdProvider: RollingAccountIdProvider(sp)));

        services.AddTransient<ProfilePersonalInfoViewModel>(sp => new ProfilePersonalInfoViewModel(
            sp.GetRequiredService<IProfilePersonalInfoUseCase>(),
            sp.GetRequiredService<IProfileRefreshNotifier>(),
            sp.GetRequiredService<IProfileUnitsUseCase>(),
            () => NavigateToAsync(".."),
            sp.GetRequiredService<BodyMeasurementClient>(),
            navigatePrivacyAsync: () => NavigateToAsync(nameof(ProfilePrivacyPage)),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            accountIdProvider: RollingAccountIdProvider(sp)));

        services.AddTransient<ProfileNutritionSettingsViewModel>(sp => new ProfileNutritionSettingsViewModel(
            sp.GetRequiredService<IProfileNutritionSettingsUseCase>(),
            sp.GetRequiredService<IProfileRefreshNotifier>(),
            () => NavigateToAsync("//ProfilePage"),
            () => NavigateToAsync("//NutritionPage"),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            accountIdProvider: RollingAccountIdProvider(sp)));

        services.AddTransient<ProfileWorkoutPreferencesViewModel>(sp =>
            CreateWorkoutPreferences(sp, sp.GetRequiredService<INavigationContextService>()));

        services.AddTransient<ProfileUnitsDisplayViewModel>(sp => new ProfileUnitsDisplayViewModel(
            sp.GetRequiredService<IProfileUnitsUseCase>(),
            () => NavigateToAsync("//ProfilePage"),
            sp.GetRequiredService<IProfileRefreshNotifier>(),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            accountIdProvider: RollingAccountIdProvider(sp)));

        services.AddTransient<ProfileFeedbackViewModel>(sp => new ProfileFeedbackViewModel(
            sp.GetRequiredService<IProfileFeedbackUseCase>(),
            () => NavigateToAsync("//ProfilePage"),
            $"{AppInfo.Current.VersionString} ({AppInfo.Current.BuildString})"));

        services.AddSingleton(sp => new SessionPrefetch(
            sp.GetRequiredService<ScreenPrefetcher>(),
            sp.GetRequiredService<TimeProvider>(),
            RollingAccountIdProvider(sp),
            MainThread.InvokeOnMainThreadAsync));
        services.AddSingleton<IAppPreloadService>(sp => new AppPreloadCoordinator(
            sp.GetRequiredService<DashboardViewModel>(),
            sp.GetRequiredService<CycleViewModel>(),
            sp.GetRequiredService<WorkoutViewModel>(),
            sp.GetRequiredService<NutritionViewModel>(),
            sp.GetRequiredService<ProfileViewModel>(),
            sp.GetRequiredService<SessionPrefetch>(),
            SubPagePrefetchJobs(sp)));
    }

    /// <summary>The pages behind the tabs that keep a saved copy. The private photo album is left out: its data stays
    /// behind the photo lock.</summary>
    private static IReadOnlyList<PrefetchJob> SubPagePrefetchJobs(IServiceProvider services) =>
    [
        new("workout-history", async _ =>
        {
            var history = services.GetRequiredService<WorkoutHistoryViewModel>();
            await history.InitializeAsync();
            return !history.IsError;
        }),
        new("profile-nutrition-settings", _ => LoadSubPageAsync(
            services.GetRequiredService<ProfileNutritionSettingsViewModel>())),
        new("profile-personal-info", _ => LoadSubPageAsync(
            services.GetRequiredService<ProfilePersonalInfoViewModel>())),
        // Without the navigation context: a warm-up must not consume a draft meant for the opened page.
        new("profile-workout-preferences", _ => LoadSubPageAsync(
            CreateWorkoutPreferences(services, navigationContext: null))),
        new("profile-units", _ => LoadSubPageAsync(
            services.GetRequiredService<ProfileUnitsDisplayViewModel>()))
    ];

    private static async Task<bool> LoadSubPageAsync(MuscleCuties.UI.ViewModels.Common.IPageLoadAware page)
    {
        await page.LoadDataCommand.ExecuteAsync(null);
        return !page.IsLoadError;
    }

    private static ProfileWorkoutPreferencesViewModel CreateWorkoutPreferences(
        IServiceProvider sp, INavigationContextService? navigationContext)
    {
        // Read ahead: the page is built before it is opened, and its form waits for this list.
        var exclusions = sp.GetRequiredService<GetReviewedExerciseExclusionCatalogV020UseCase>();
        _ = exclusions.ExecuteAsync();
        return new ProfileWorkoutPreferencesViewModel(
            sp.GetRequiredService<IProfileWorkoutPreferencesUseCase>(),
            exclusions,
            () => NavigateToAsync(".."),
            () => NavigateToAsync(nameof(StrengthPlanGenerationPage)),
            navigationContext,
            personalInfo: sp.GetService<IProfilePersonalInfoUseCase>(),
            saveFuturePreferenceAsync: (preference, ct) =>
                sp.GetRequiredService<WorkoutViewModel>().SaveFuturePreferenceChangeAsync(preference, ct),
            snapshotCache: sp.GetRequiredService<ILocalCacheService>(),
            timeProvider: sp.GetRequiredService<TimeProvider>(),
            accountIdProvider: RollingAccountIdProvider(sp),
            readyWorkout: () => sp.GetRequiredService<MuscleCuties.UI.ViewModels.Workout.ReadyWorkoutStateTracker>().State);
    }

    /// <summary>Keeps the per-account hide flag in protected local storage, never in plain preferences.</summary>
    private sealed class SecureStoragePhaseVisibilityStorage : IProtectedPhaseVisibilityStorage
    {
        public Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return SecureStorage.Default.GetAsync(key);
        }

        public Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return SecureStorage.Default.SetAsync(key, value);
        }

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SecureStorage.Default.Remove(key);
            return Task.CompletedTask;
        }
    }

    /// <summary>Reads the current backend account ID for rolling-plan requests and cache isolation.</summary>
    private static Func<CancellationToken, Task<Guid?>> RollingAccountIdProvider(IServiceProvider services) =>
        async cancellationToken =>
            (await services.GetRequiredService<IBackendSessionTokenStore>()
                .ReadTokensAsync(cancellationToken).ConfigureAwait(false))?.AccountId;

    /// <summary>Registers the pages with their view models, so a page is constructed already bound.</summary>
    private static void RegisterPages(IServiceCollection services)
    {
        services.AddTransient<WorkoutSessionPage>();
        services.AddTransient<StrengthPlanGenerationPage>();
        services.AddTransient<LoginPage>();
        services.AddTransient<AppStartupPage>();
        services.AddTransient<RegisterPage>();
        services.AddTransient<OtpVerificationPage>();
        services.AddTransient<QuizPage>();
        services.AddTransient(sp =>
            PageLoadExtensions.CreateWithTiming<ProfileSetupPage, ProfileSetupViewModel>(sp,
                vm => new ProfileSetupPage(vm)));
        services.AddSingleton(sp => PageLoadExtensions.CreateWithTiming<DashboardPage, DashboardViewModel>(sp,
            vm => new DashboardPage(vm)));
        services.AddSingleton(sp =>
            PageLoadExtensions.CreateWithTiming<CyclePage, CycleViewModel>(sp, vm => new CyclePage(vm)));
        services.AddTransient<CyclePhaseDetailPage>();
        services.AddSingleton(sp => PageLoadExtensions.CreateWithTiming<NutritionPage, NutritionViewModel>(
            sp,
            vm => new NutritionPage(vm, sp.GetRequiredService<IFoodSearchDictation>())));
        services.AddSingleton(sp =>
            PageLoadExtensions.CreateWithTiming<WorkoutPage, WorkoutViewModel>(sp,
                vm => new WorkoutPage(vm)));
        services.AddSingleton(sp =>
            PageLoadExtensions.CreateWithTiming<ProfilePage, ProfileViewModel>(sp, vm => new ProfilePage(vm)));
        services.AddTransient<ProfilePersonalInfoPage>();
        services.AddTransient<ProfileNutritionSettingsPage>();
        services.AddTransient<ProfileWorkoutPreferencesPage>();
        services.AddTransient<ProfileUnitsDisplayPage>();
        services.AddTransient<ProfileFeedbackPage>();
        services.AddTransient<ProfileHealthSyncViewModel>(sp => new ProfileHealthSyncViewModel(
            sp.GetService<IHealthSyncService>(),
            sp.GetService<ICurrentProfileUserIdProvider>()));
        services.AddTransient<ProfilePhaseVisibilityViewModel>(sp =>
            new ProfilePhaseVisibilityViewModel(sp.GetRequiredService<AdaptivePhaseContext>()));
        services.AddTransient<ProfilePrivacyPage>();
        services.AddTransient<FoodLogPage>();
        services.AddTransient<WorkoutHistoryPage>();
        services.AddTransient<PhotoJourneyVaultPage>();
        services.AddTransient<PasswordRecoveryPage>();

        services.AddSingleton<AppShell>();
    }

    /// <summary>Signs out an unfinished onboarding session so Back cannot leave a half-authenticated account active, then
    /// shows sign-in; signing in again resumes Profile Setup because the account is still incomplete.</summary>
    private static async Task LeaveProfileSetupAsync(IServiceProvider services)
    {
        // Password signup does not create an account until the profile form completes onboarding; drop the staged
        // registration and its kept copy first, so neither outlives a sign-out that fails.
        services.GetService<IPendingRegistrationService>()?.Clear();
        try
        {
            using var scope = services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IAuthService>().LogoutAsync();
        }
        catch (Exception exception)
        {
            Trace.WriteLine($"[MauiProgram] Leaving profile setup failed ({exception.GetType().Name}).");
        }

        await NavigateToAsync("//LoginPage");
    }

    /// <summary>Pushes a route, or re-activates the shell root when the route is the sign-in root. Runs on the main</summary>
    /// thread because Shell navigation requires it.</summary>
    private static Task NavigateToAsync(string route)
    {
        if (ShellNavigationRoute.IsLoginRoot(route))
        {
            var app = Application.Current as App
                ?? throw new InvalidOperationException("The active application is unavailable.");
            return app.ActivateRootAsync(nameof(LoginPage));
        }

        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var shell = Shell.Current ?? throw new InvalidOperationException("Shell is not available.");
            // Keep the query: the diary reads entryId through IQueryAttributable.
            // Stripping it here silently drops the requested entry.
            await shell.GoToAsync(ShellNavigationRoute.ForShell(route), false);
        });
    }

    /// <summary>Returns to an actual preferences predecessor, or opens the editor from any other plan entry.</summary>
    private static Task NavigateFromPlanToWorkoutPreferencesAsync() =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var shell = Shell.Current ?? throw new InvalidOperationException("Shell is not available.");
            var stack = shell.Navigation.NavigationStack;
            var route = stack.Count >= 2 && stack[^2] is ProfileWorkoutPreferencesPage
                ? ".."
                : nameof(ProfileWorkoutPreferencesPage);
            await NavigateToAsync(route);
        });

    /// <summary>Pops the Train tab back to its agenda root, so a completed plan builder does not sit on top of the agenda.
    /// The plan is already applied here, so a stack-pop failure is logged and not surfaced as an apply error.</summary>
    private static Task ResetTrainStackAsync() =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            try
            {
                var shell = Shell.Current;
                if (shell is null)
                    return;

                var trainSection = shell.Items
                    .SelectMany(item => item.Items)
                    .FirstOrDefault(section => section.CurrentItem?.Route == nameof(WorkoutPage));
                if (trainSection is not null)
                    await trainSection.Navigation.PopToRootAsync(false);
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[MauiProgram] Train stack reset after plan accept failed: {exception.GetType().Name}.");
            }
        });

    /// <summary>Navigates to a route with a value passed through the navigation context.</summary>
    private static Task NavigateWithContextAsync<T>(
        IServiceProvider services,
        string route,
        string key,
        T value)
    {
        services.GetRequiredService<INavigationContextService>().Set(key, value);
        return NavigateToAsync(route);
    }

    /// <summary>Opens the dashboard and starts its background preloading.</summary>
    /// <returns>False when the session ended meanwhile and sign-in is shown instead.</returns>
    private static async Task<bool> NavigateThenPreloadDashboardAsync(
        IServiceProvider services, bool preloadRemaining = true)
    {
        var app = Application.Current as App
            ?? throw new InvalidOperationException("The active application is unavailable.");
        // The sign-in button stays busy through the hold inside, so the dashboard is never shown empty.
        if (!await app.OpenDashboardAsync())
            return false;

        // The dashboard's load gate is shared, so this joins its load and then warms the other screens.
        _ = PreloadTabsAsync(services.GetRequiredService<IAppPreloadService>(), hasPlan: preloadRemaining);
        return true;
    }

    /// <summary>Asks the user whether the saved HIIT answers still hold, showing the recorded history first. Answers</summary>
    /// missing evidence as "update" rather than assuming a clearance the user never confirmed.</summary>
    private static async Task<HiitConfirmationChoice> ConfirmHiitHistoryAsync(SavedActivityAnswersDto saved)
    {
        var evidence = saved.HiitEligibilityEvidence;
        var history = evidence?.UnderlyingCardioHistory;
        var weeks = evidence?.PreviousFourWeeksAerobicEvidence;
        if (history is null || weeks is null || saved.HiitUnderlyingCardioActivity is null ||
            evidence?.ExistingClearanceScreeningSatisfied is null)
            return HiitConfirmationChoice.Update;

        var summary = UiTextCatalog.Format("Workout_Session_HiitConfirmationSummary",
            saved.HiitUnderlyingCardioActivity, history.ConsistentParticipationWeeks,
            history.AverageSessionsPerWeekInRecentFourWeeks, history.LastCompletedSessionDate,
            string.Join(", ", weeks.OrderBy(week => week.WeekOffsetFromCurrent)
                .Select(week => week.QualifyingManageableAerobicSessionCount)),
            UiTextCatalog.Get(evidence.ExistingClearanceScreeningSatisfied == true
                ? "Workout_Session_HiitAnswerYes" : "Workout_Session_HiitAnswerNo"));
        var confirm = UiTextCatalog.Get("Workout_Session_HiitConfirm");
        var update = UiTextCatalog.Get("Workout_Session_HiitUpdate");
        var selected = await MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayActionSheetAsync(
            summary, UiTextCatalog.Get("Workout_Session_HiitCancel"), null, confirm, update));
        return selected == confirm ? HiitConfirmationChoice.Confirm :
            selected == update ? HiitConfirmationChoice.Update : HiitConfirmationChoice.Cancel;
    }

    /// <summary>After onboarding, clears the one-shot weekday context and opens plan generation.</summary>
    private static async Task NavigateAfterOnboardingAsync(IServiceProvider services)
    {
        services.GetRequiredService<FirstEntryOffer>().Arm();
        if (!await NavigateThenPreloadDashboardAsync(services, preloadRemaining: false))
            return;
        services.GetRequiredService<INavigationContextService>()
            .TryTake<int[]>(ProfileWorkoutPreferencesViewModel.OnboardingWeekdaysContextKey, out _);
        services.GetRequiredService<INavigationContextService>()
            .Set(StrengthPlanGenerationViewModel.OnboardingPlanStepContextKey, true);
        await NavigateToAsync(nameof(StrengthPlanGenerationPage));
    }

    /// <summary>After sign-in, continues to plan generation when onboarding had queued it, otherwise opens the</summary>
    /// dashboard.</summary>
    private static Task NavigateAfterLoginAsync(IServiceProvider services)
    {
        var navigationContext = services.GetRequiredService<INavigationContextService>();
        if (navigationContext.TryTake<bool>(WorkoutPreferencesAfterOnboardingContextKey, out var pending) && pending)
            return NavigateAfterOnboardingAsync(services);

        return NavigateThenPreloadDashboardAsync(services, preloadRemaining: true);
    }

    /// <summary>Drops the queued post-onboarding navigation, because this account still owes its profile setup.</summary>
    private static Task NavigateToProfileSetupAfterLoginAsync(IServiceProvider services)
    {
        services.GetRequiredService<INavigationContextService>()
            .TryTake<bool>(WorkoutPreferencesAfterOnboardingContextKey, out _);
        return NavigateAuthenticatedAsync($"//{nameof(ProfileSetupPage)}");
    }

    /// <summary>Returns to sign-in with the email prefilled, for an account that already exists.</summary>
    private static Task NavigateToExistingLoginAsync(IServiceProvider services, string email)
    {
        services.GetRequiredService<INavigationContextService>()
            .Set(LoginPage.ExistingEmailContextKey, email);
        return NavigateToAsync("..");
    }

    /// <summary>Returns to sign-in with the password-updated banner and the email prefilled.</summary>
    private static Task NavigateToPasswordUpdatedLoginAsync(IServiceProvider services, string email)
    {
        // Route back to LoginPage with the password-updated confirmation banner (PrepareForPasswordUpdated).
        services.GetRequiredService<INavigationContextService>()
            .Set(LoginPage.PasswordUpdatedEmailContextKey, email);
        return NavigateToAsync("..");
    }

    /// <summary>Warms the other screens in the background, logging a failure by type only.</summary>
    internal static async Task PreloadTabsAsync(IAppPreloadService preloadService, bool hasPlan = true)
    {
        try
        {
            await preloadService.PreloadRemainingAsync(hasPlan);
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"[Preload] Hidden-tab preparation failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Makes an authenticated route the app root, dropping any query so the root is a plain page.</summary>
    private static Task NavigateAuthenticatedAsync(string route)
    {
        var app = Application.Current as App
            ?? throw new InvalidOperationException("The active application is unavailable.");
        return app.ActivateRootAsync(ShellNavigationRoute.WithoutQuery(route).TrimStart('/'));
    }
}
