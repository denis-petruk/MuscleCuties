using MuscleCuties.Core.Services;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Core.Services.Nutrition;
using MuscleCuties.Core.Services.Profile;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Caching;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.Infrastructure.Nutrition.DailyLog;
using MuscleCuties.Infrastructure.Nutrition.Recipes;
using MuscleCuties.Infrastructure.Services.Nutrition;
using MuscleCuties.UI.Services;
using MuscleCuties.UI.Services.Auth;
using MuscleCuties.UI.Services.Configuration;
using MuscleCuties.UI.Services.Privacy;
using MuscleCuties.UI.Services.Localization;
using MuscleCuties.UI.Services.Security;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;

namespace MuscleCuties.UI.Composition;

/// <summary>Registers the HTTP layer: the backend client with its timeout and retry handlers.</summary>
public static class TransportCompositionExtensions
{
#if DEBUG
    private const string DebugBackendBaseUrlPreferenceKey = "backend_api_base_url";
#endif
    private const int BackendRequestTimeoutSeconds = 15;
    // API Gateway/Lambda can run for 27–29 seconds; allow time to receive its answer.
    private const int AccountDeletionRequestTimeoutSeconds = 35;
    private const string BackendClientName = "MuscleCutiesBackend";
    private const string AccountDeletionClientName = "MuscleCutiesAccountDeletion";

    /// <summary>Registers the named HTTP clients and the caching and session handlers they share. The backend base</summary>
    /// address can be overridden from preferences in debug builds only.</summary>
    public static IServiceCollection RegisterTransportServices(this IServiceCollection services)
    {
        services.AddScoped<IAuthService, CloudAuthService>();
        // A verified sign-up, without its password, stays in the keychain of this device until the account exists.
        var signUpKey = "pending_registration_" + AppEndpointConfiguration.ActiveEnvironment.ToString().ToLowerInvariant();
        services.AddSingleton(new SavedRegistrationStore(
            () => SecureStorage.Default.GetAsync(signUpKey),
#if IOS || MACCATALYST
            value => SecureStorage.Default.SetAsync(signUpKey, value, Security.SecAccessible.WhenUnlockedThisDeviceOnly),
#else
            value => SecureStorage.Default.SetAsync(signUpKey, value),
#endif
            () => SecureStorage.Default.Remove(signUpKey)));
        services.AddSingleton<IPendingRegistrationService, PendingRegistrationService>();

        services.AddSingleton<IAppAccountPurgeService>(sp => new AppAccountPurgeService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            new Lazy<IAppPreloadService>(sp.GetRequiredService<IAppPreloadService>),
            sp.GetRequiredService<AccountSessionGate>(),
            sp.GetRequiredService<ILocalPhotoCacheService>(),
            sp.GetRequiredService<IBackendSessionLostSignal>(),
            () => MainThread.InvokeOnMainThreadAsync(() => Shell.Current.DisplayAlertAsync(
                UiTextCatalog.Get("Profile_DeleteAccount_AppleManualTitle"),
                UiTextCatalog.Get("Profile_DeleteAccount_AppleManualConfirmation"),
                UiTextCatalog.Get("Profile_DeleteAccount_AppleManualContinue"),
                UiTextCatalog.Get("Profile_DeleteAccount_AppleManualCancel")))));

        services.AddSingleton<IProtectedPhotoCacheKeyStore, SecureStoragePhotoCacheKeyStore>();
        services.AddSingleton<ILocalPhotoCacheService>(sp => new EncryptedLocalPhotoCacheService(
            FileSystem.AppDataDirectory,
            sp.GetRequiredService<IProtectedPhotoCacheKeyStore>(),
            ProfileMediaProtection.Apply));

        services.AddSingleton<ISnapshotCacheKeyStore, SecureStorageSnapshotCacheKeyStore>();
        services.AddSingleton<IBackendSessionTokenStore>(_ => new SecureStorageBackendSessionTokenStore(
            AppEndpointConfiguration.GetSessionTokenKey(AppEndpointConfiguration.ActiveEnvironment),
            allowLegacyMigration: AppEndpointConfiguration.ActiveEnvironment == AppTargetEnvironment.Beta));
        // Screen snapshots: nothing is returned until the access gate says the session owner is in.
        services.AddSingleton<ISnapshotAccessGate>(sp => new SnapshotAccessGate(
            sp.GetRequiredService<IBackendSessionTokenStore>()));
        services.AddSingleton<ILocalCacheService>(sp => new EncryptedLocalSnapshotCacheService(
            FileSystem.AppDataDirectory,
            sp.GetRequiredService<ISnapshotCacheKeyStore>(),
            ProfileMediaProtection.Apply,
            environmentName: AppEndpointConfiguration.ActiveEnvironment.ToString().ToLowerInvariant(),
            screenAccessGate: sp.GetRequiredService<ISnapshotAccessGate>(),
            timeProvider: sp.GetRequiredService<TimeProvider>()));
        // Prefetch of the screens after sign-in: at most two at a time.
        services.AddSingleton(_ => new ScreenPrefetcher(maximumConcurrency: 2));

        services.AddSingleton<ICloudAuthorityGate>(_ => new VersionedCloudAuthorityGate());

        services.AddHttpClient(BackendClientName, client => ConfigureBackendClient(client, BackendRequestTimeoutSeconds));
        services.AddHttpClient(AccountDeletionClientName, client => ConfigureBackendClient(client, AccountDeletionRequestTimeoutSeconds));
        services.AddTransient<IMuscleCutiesBackendApiClient>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new MuscleCutiesBackendApiClient(
                factory.CreateClient(BackendClientName),
                sp.GetRequiredService<IBackendSessionTokenStore>(),
                sp.GetRequiredService<ILocalCacheService>(),
                sp.GetRequiredService<ICloudAuthorityGate>(),
                sp.GetRequiredService<IBackendSessionLostSignal>(),
                factory.CreateClient(AccountDeletionClientName));
        });

        // Public product database for barcodes our catalog does not know. It never gets a session or a name.
        services.AddSingleton<IPackagedFoodSource>(_ => new OpenFoodFactsClient(new HttpClient(),
            () => LocalizationService.ActiveLanguage == LocalizationService.RussianLanguageCode));

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<MobileJourneyCloudGateway>();

        services.AddSingleton<IPhotoCacheAccountLifecycle>(sp => new PhotoCacheAccountLifecycle(
            async () =>
            {
                await using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
                return await scope.ServiceProvider.GetRequiredService<IAuthService>()
                    .GetCurrentUserIdAsync().ConfigureAwait(false);
            },
            sp.GetRequiredService<ILocalPhotoCacheService>()));

        return services;
    }
    private static void ConfigureBackendClient(HttpClient client, int timeoutSeconds)
    {
        string? overrideUrl = null;
#if DEBUG
        overrideUrl = Preferences.Get(DebugBackendBaseUrlPreferenceKey, (string?)null);
#endif
        client.BaseAddress = new Uri(AppEndpointConfiguration.ResolveBackendBaseUrl(overrideUrl));
        client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
    }

}
