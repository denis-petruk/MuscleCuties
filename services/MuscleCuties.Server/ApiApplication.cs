using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Amazon;
using Amazon.Lambda;
using Amazon.SimpleEmailV2;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Core.Domain.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Account.EmailChallenge;
using MuscleCuties.Infrastructure.PostgreSql.Account.MigrationClaims;
using MuscleCuties.Infrastructure.PostgreSql.Account.Registration;
using MuscleCuties.Infrastructure.PostgreSql.CheckInAndInjury;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.History;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Cycle.PhaseLog;
using MuscleCuties.Infrastructure.PostgreSql.Dashboard;
using MuscleCuties.Infrastructure.PostgreSql.Hydration;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.BatchAndCopy;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.CatalogSearch;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Diary;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Overview;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Recipes;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.SharedFoods;
using MuscleCuties.Infrastructure.PostgreSql.Nutrition.Targets;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.PhotoVault;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.Infrastructure.PostgreSql.Profile.UnitsDisplay;
using MuscleCuties.Infrastructure.PostgreSql.Progress;
using MuscleCuties.Infrastructure.PostgreSql.Workout.ActiveSession;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Archive;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Injury;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Planning;
using MuscleCuties.Infrastructure.PostgreSql.Workout.Session;
using MuscleCuties.Server.Account.Registration;
using MuscleCuties.Server.CheckInAndInjury;
using MuscleCuties.Server.Cycle;
using MuscleCuties.Server.Dashboard;
using MuscleCuties.Server.Hydration;
using MuscleCuties.Server.Nutrition;
using MuscleCuties.Server.Profile.PhotoVault;
using MuscleCuties.Server.Workout.ActiveSession;
using MuscleCuties.Server.Workout.Archive;
using MuscleCuties.Server.Workout.Injury;
using MuscleCuties.Server.Workout.Planning;
using MuscleCuties.Server.Workout.Session;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Account.Deletion;
using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;
using MuscleCuties.UseCases.Features.Account.EmailChallenge;
using MuscleCuties.UseCases.Features.Account.MigrationClaims;
using MuscleCuties.UseCases.Features.Account.Registration;
using MuscleCuties.UseCases.Features.Account.Registration.Contracts;
using MuscleCuties.UseCases.Features.CheckInAndInjury;
using MuscleCuties.UseCases.Features.Cycle.History;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Cycle.PhaseLog;
using MuscleCuties.UseCases.Features.Dashboard.Overview;
using MuscleCuties.UseCases.Features.Hydration;
using MuscleCuties.UseCases.Features.Nutrition.Barcode;
using MuscleCuties.UseCases.Features.Nutrition.BatchAndCopy;
using MuscleCuties.UseCases.Features.Nutrition.CatalogSearch;
using MuscleCuties.UseCases.Features.Nutrition.CustomFoods;
using MuscleCuties.UseCases.Features.Nutrition.Diary;
using MuscleCuties.UseCases.Features.Nutrition.Overview;
using MuscleCuties.UseCases.Features.Nutrition.Recipes;
using MuscleCuties.UseCases.Features.Nutrition.SharedFoods;
using MuscleCuties.UseCases.Features.Nutrition.Targets;
using MuscleCuties.UseCases.Features.Profile.PhotoVault;
using MuscleCuties.UseCases.Features.Profile.PhotoVault.Contracts;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using MuscleCuties.UseCases.Features.Progress.BodyMeasurements;
using MuscleCuties.UseCases.Features.Workout.ActiveSession;
using MuscleCuties.UseCases.Features.Workout.Archive;
using MuscleCuties.UseCases.Features.Workout.Injury;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;

namespace MuscleCuties.Server;

/// <summary>Builds the whole HTTP surface: authentication, the endpoint groups, the error shape and the health checks, so</summary>
/// the host and the tests stand up the same app.</summary>
public static class ApiApplication
{
    private const string AuthenticationSectionName = "Authentication";
    private const string SigningKeySettingName = "SigningKey";
    private const string IssuerSettingName = "Issuer";
    private const string AudienceSettingName = "Audience";
    private const string TrustedProxiesSettingName = "Authentication:TrustedProxies";
    private const int TrustedProxyForwardLimit = 1;
    private const int MinimumSigningKeyBytes = 32;
    private const int PasswordRecoveryEmailReceiptPurpose = 2;
    private const string ApiVersion = "v1";
    private const string RequestIdHeader = "X-Request-Id";
    private const string SessionRoute = "/api/v1/session";
    private const string LiveRoute = "/health/live";
    private const string ReadyRoute = "/health/ready";
    private const string HealthStatusContentType = "text/plain; charset=utf-8";
    private const string HealthStatusNoStore = "no-store";
    private const string HealthStatusHealthy = "Healthy";
    private const string HealthStatusDegraded = "Degraded";
    private const string HealthStatusUnhealthy = "Unhealthy";
    private const string AuthenticationRoute = "/api/v1/auth";
    private const string EmailChallengeRoute = "/api/v1/email-challenges";
    private const string ProfileUnitsRoute = "/api/v1/profile/units";

    /// <summary>Builds the API pipeline: configuration, services, authentication, endpoints and health probes.</summary>
    public static WebApplication Build(
        WebApplicationBuilder builder,
        Action<IServiceCollection>? configureServices = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var connectionString = builder.Configuration.GetConnectionString("PostgreSql");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:PostgreSql must be configured.");

        if (LambdaHostingConfiguration.IsRunningInLambda())
        {
            var poolOptions = LambdaHostingConfiguration.ResolveOptions(builder.Configuration);
            connectionString = LambdaHostingConfiguration.BuildBoundedRdsProxyConnectionString(
                connectionString, poolOptions);
        }

        var auth = builder.Configuration.GetSection(AuthenticationSectionName);
        var signingKey = auth[SigningKeySettingName];
        var issuer = auth[IssuerSettingName];
        var audience = auth[AudienceSettingName];
        if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < MinimumSigningKeyBytes)
            throw new InvalidOperationException("Authentication:SigningKey must be configured with at least 32 UTF-8 bytes.");
        if (string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience))
            throw new InvalidOperationException("Authentication:Issuer and Authentication:Audience must be configured.");

        var trustedProxyAddresses = builder.Configuration.GetSection(TrustedProxiesSettingName).GetChildren()
            .Where(section => !string.IsNullOrWhiteSpace(section.Value))
            .Select(section => IPAddress.TryParse(section.Value, out var address)
                ? address
                : throw new InvalidOperationException("Authentication:TrustedProxies contains an invalid IP address."))
            .ToArray();
        if (trustedProxyAddresses.Length > 0)
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
                options.ForwardLimit = TrustedProxyForwardLimit;
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();
                foreach (var address in trustedProxyAddresses)
                    options.KnownProxies.Add(address);
            });

        builder.Services.AddPostgreSqlPersistence(connectionString);
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IRegistrationPasswordHasher, Pbkdf2RegistrationPasswordHasher>();
        var emailReceiptPublicKeys = builder.Configuration.GetSection("EmailReceipts:PublicKeys").GetChildren()
            .Where(section => !string.IsNullOrWhiteSpace(section.Value))
            .ToDictionary(section => section.Key, section => section.Value!, StringComparer.Ordinal);
        builder.Services.AddSingleton<IRegistrationEmailReceiptVerifier>(serviceProvider =>
        {
            return new SignedRegistrationEmailReceiptVerifier(
                emailReceiptPublicKeys,
                builder.Configuration["EmailReceipts:Issuer"] ?? string.Empty,
                builder.Configuration["EmailReceipts:Audience"] ?? string.Empty,
                serviceProvider.GetRequiredService<TimeProvider>());
        });
        builder.Services.AddScoped<PostgresCompleteAccountRegistrationStore>();
        builder.Services.AddScoped<ICompleteAccountRegistrationStore>(sp =>
            sp.GetRequiredService<PostgresCompleteAccountRegistrationStore>());
        builder.Services.AddScoped<ICompleteAccountOnboardingStore>(sp =>
            sp.GetRequiredService<PostgresCompleteAccountRegistrationStore>());
        builder.Services.AddScoped<ICompleteAccountRegistrationUseCase, CompleteAccountRegistrationUseCase>();
        builder.Services.AddScoped<ICompleteAccountOnboardingUseCase, CompleteAccountOnboardingUseCase>();
        builder.Services.AddScoped<GetRegistrationQuizUseCase>();
        builder.Services.AddScoped<IAccountPasswordResetStore, PostgresAccountPasswordResetStore>();
        builder.Services.AddScoped<IAccountPasswordResetUseCase>(serviceProvider => new CompletePasswordResetUseCase(
            new SignedRegistrationEmailReceiptVerifier(
                emailReceiptPublicKeys,
                builder.Configuration["EmailReceipts:Issuer"] ?? string.Empty,
                builder.Configuration["EmailReceipts:Audience"] ?? string.Empty,
                serviceProvider.GetRequiredService<TimeProvider>(),
                expectedPurpose: PasswordRecoveryEmailReceiptPurpose),
            serviceProvider.GetRequiredService<IRegistrationPasswordHasher>(),
            serviceProvider.GetRequiredService<IAccountPasswordResetStore>(),
            serviceProvider.GetRequiredService<TimeProvider>()));
        builder.Services.AddScoped<IAccountMigrationClaimStore, PostgresAccountMigrationClaimStore>();
        builder.Services.AddScoped<IAccountMigrationClaimUseCase, AccountMigrationClaimUseCase>();
        builder.Services.AddScoped<IServerProfileUnitsStore, PostgresProfileUnitsStore>();
        builder.Services.AddScoped<ServerProfileUnitsUseCase>();
        builder.Services.AddScoped<IServerProfileDataStore, PostgresProfileDataStore>();
        builder.Services.AddScoped<ServerProfileUseCase>();
        builder.Services.AddScoped<ICycleHistoryStore, PostgresCycleHistoryStore>();
        builder.Services.AddScoped<CycleHistoryUseCase>();
        builder.Services.AddScoped<ICyclePhaseLogStore, PostgresCyclePhaseLogStore>();
        builder.Services.AddScoped<ISaveCyclePhaseLogUseCase, SaveCyclePhaseLogUseCase>();
        builder.Services.AddScoped<RemoveCycleStartUseCase>();
        builder.Services.AddScoped<IServerNutritionTargetProjectionStore, PostgresNutritionTargetProjectionStore>();
        builder.Services.AddScoped<ServerNutritionTargetProjectionUseCase>();
        builder.Services.AddScoped<IServerCyclePhaseLogProjectionStore, PostgresCyclePhaseLogProjectionStore>();
        builder.Services.AddScoped<ServerCycleOverviewUseCase>();
        builder.Services.AddScoped<ICheckInAndInjuryStore, PostgresCheckInAndInjuryStore>();
        builder.Services.AddScoped<CheckInAndInjuryUseCase>();
        builder.Services.AddScoped<PostgresFoodCatalogStore>();
        builder.Services.AddScoped<IFoodCatalogSearchStore>(serviceProvider =>
            serviceProvider.GetRequiredService<PostgresFoodCatalogStore>());
        builder.Services.AddScoped<IBarcodeFoodLookupStore>(serviceProvider =>
            serviceProvider.GetRequiredService<PostgresFoodCatalogStore>());
        builder.Services.AddScoped<IFoodCatalogSearchUseCase, FoodCatalogSearchUseCase>();
        builder.Services.AddScoped<ILookupBarcodeUseCase, LookupBarcodeUseCase>();
        builder.Services.AddScoped<ICreateCustomFoodStore, PostgresCreateCustomFoodStore>();
        builder.Services.AddScoped<ICreateCustomFoodUseCase, CreateCustomFoodUseCase>();
        builder.Services.AddScoped<ISharedFoodStore, PostgresSharedFoodStore>();
        builder.Services.AddSingleton<PostgresIdempotencyExecutor>();
        builder.Services.AddScoped<PostgresNutritionDiaryStore>();
        builder.Services.AddScoped<INutritionDiaryStore>(serviceProvider =>
            serviceProvider.GetRequiredService<PostgresNutritionDiaryStore>());
        builder.Services.AddScoped<NutritionDiaryUseCase>();
        builder.Services.AddScoped<PostgresNutritionBatchAndCopyStore>();
        builder.Services.AddScoped<INutritionBatchAndCopyStore>(sp => sp.GetRequiredService<PostgresNutritionBatchAndCopyStore>());
        builder.Services.AddScoped<INutritionCopyPreviewStore>(sp => sp.GetRequiredService<PostgresNutritionBatchAndCopyStore>());
        builder.Services.AddScoped<INutritionBatchAndCopyChangeNotifier, ServerNutritionBatchAndCopyChangeNotifier>();
        builder.Services.AddScoped<NutritionBatchAndCopyUseCase>();
        builder.Services.AddScoped<NutritionCopyPreviewUseCase>();
        builder.Services.AddScoped<PostgresRecipeStore>();
        builder.Services.AddScoped<IRecipeStore>(sp => sp.GetRequiredService<PostgresRecipeStore>());
        builder.Services.AddScoped<ICreateRecipeUseCase, CreateRecipeUseCase>();
        builder.Services.AddScoped<IGetRecipesAndTemplatesUseCase, GetRecipesAndTemplatesUseCase>();
        builder.Services.AddScoped<ISaveMealTemplateUseCase, SaveMealTemplateUseCase>();
        builder.Services.AddSingleton<PlanFoodIdCache>();
        builder.Services.AddScoped<PostgresNutritionOverviewStore>();
        builder.Services.AddScoped<IServerNutritionOverviewStore>(sp => sp.GetRequiredService<PostgresNutritionOverviewStore>());
        builder.Services.AddScoped<INutritionOverviewStore>(sp => sp.GetRequiredService<PostgresNutritionOverviewStore>());
        builder.Services.AddScoped<ServerNutritionOverviewUseCase>();
        builder.Services.AddScoped<IWorkoutPlanningCatalogStore, PostgresWorkoutPlanningCatalogStore>();
        builder.Services.AddScoped<IWorkoutPlanReconciler, PostgresWorkoutPlanReconciler>();
        builder.Services.AddScoped<WorkoutPendingRevisionJobHandler>();
        builder.Services.AddScoped<IWorkoutProgressStore, PostgresWorkoutProgressStore>();
        builder.Services.AddScoped<GetWorkoutPlanningCatalogUseCase>();
        builder.Services.AddScoped<IStrengthPlanPreviewSourceV020, PostgresStrengthPlanPreviewSourceV020>();
        builder.Services.AddScoped<IReviewedExerciseExclusionCatalogV020Store,
            PostgresReviewedExerciseExclusionCatalogV020Store>();
        builder.Services.AddScoped<GetReviewedExerciseExclusionCatalogV020UseCase>();
        builder.Services.AddScoped<PreviewReadyWorkoutUseCase>();
        builder.Services.AddScoped<ResolveRollingPlanUseCase>();
        builder.Services.AddScoped<PostgresRollingPlanSource>();
        builder.Services.AddScoped<IOccurrencePrescriptionReader, OccurrencePrescriptionReader>();
        builder.Services.AddScoped<PreviewOccurrencePrescriptionUseCase>();
        builder.Services.AddSingleton(new OccurrenceAdjustmentWriteMode(
            builder.Configuration.GetValue<bool>("WorkoutPlanning:OccurrenceAdjustmentWritesEnabled")));
        builder.Services.AddScoped<IRollingPlanStore, PostgresRollingPlanStore>();
        builder.Services.AddScoped<PreviewStrengthPlanV020UseCase>();
        builder.Services.AddScoped<IStrengthPlanProposalStoreV020, PostgresStrengthPlanProposalStoreV020>();
        builder.Services.AddScoped<IHiitEvidenceCaptureStore, PostgresHiitEvidenceCaptureStore>();
        builder.Services.AddScoped<IStrengthStyleOfferStore, PostgresStrengthStyleOfferStore>();
        builder.Services.AddScoped<IAcceptStrengthPlanProposalStoreV020,
            PostgresAcceptStrengthPlanProposalStoreV020>();
        builder.Services.AddScoped<CreateStrengthPlanProposalV020UseCase>();
        builder.Services.AddScoped<AcceptStrengthPlanProposalV020UseCase>();
        builder.Services.AddSingleton<IPlanningClockPort, SystemPlanningClockPort>();
        builder.Services.AddSingleton<IPlanningCatalogPort, DefaultPlanningCatalogPort>();
        builder.Services.AddScoped<IWorkoutPlanningApplicationService, WorkoutPlanningApplicationService>();
        builder.Services.AddScoped<IWorkoutActiveSessionStore, PostgresWorkoutActiveSessionStore>();
        builder.Services.AddScoped<WorkoutActiveSessionUseCase>();
        builder.Services.AddScoped<IServerWorkoutArchiveStore, PostgresWorkoutArchiveStore>();
        builder.Services.AddScoped<ServerWorkoutArchiveUseCase>();
        builder.Services.AddScoped<IServerWorkoutInjuryStore, PostgresWorkoutInjuryStore>();
        builder.Services.AddScoped<ServerWorkoutInjuryUseCase>();
        builder.Services.AddScoped<PostgresWorkoutPlanAndSessionStore>();
        builder.Services.AddScoped<IServerDashboardOverviewStore, PostgresDashboardOverviewStore>();
        builder.Services.AddScoped<ServerDashboardOverviewUseCase>();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<PostgresHydrationStore>();
        builder.Services.AddScoped<IWaterPresetInitializationStore>(sp => sp.GetRequiredService<PostgresHydrationStore>());
        builder.Services.AddScoped<IWaterPresetStore>(sp => sp.GetRequiredService<PostgresHydrationStore>());
        builder.Services.AddScoped<IWaterIntakeStore>(sp => sp.GetRequiredService<PostgresHydrationStore>());
        builder.Services.AddScoped<IWaterReminderConfigurationStore>(sp => sp.GetRequiredService<PostgresHydrationStore>());
        builder.Services.AddScoped<InitializeWaterPresetsUseCase>();
        builder.Services.AddScoped<GetWaterPresetsUseCase>();
        builder.Services.AddScoped<CreateWaterPresetUseCase>();
        builder.Services.AddScoped<UpdateWaterPresetUseCase>();
        builder.Services.AddScoped<DeleteWaterPresetUseCase>();
        builder.Services.AddScoped<ReorderWaterPresetsUseCase>();
        builder.Services.AddScoped<GetWaterIntakeUseCase>();
        builder.Services.AddScoped<ChangeWaterIntakeUseCase>();
        builder.Services.AddScoped<GetWaterReminderConfigurationUseCase>();
        builder.Services.AddScoped<SaveWaterReminderConfigurationUseCase>();
        builder.Services.AddScoped<IBodyMeasurementSession, HttpContextBodyMeasurementSession>();
        builder.Services.AddScoped<IBodyMeasurementStore, PostgresBodyMeasurementStore>();
        builder.Services.AddScoped<CreateBodyMeasurementUseCase>();
        builder.Services.AddScoped<CorrectBodyMeasurementUseCase>();
        builder.Services.AddScoped<DeleteBodyMeasurementUseCase>();
        builder.Services.AddScoped<ReadBodyMeasurementHistoryUseCase>();
        if (DefaultS3PresignedUrlService.IsConfigured(builder.Configuration))
        {
            builder.Services.AddSingleton<IS3PresignedUrlService, DefaultS3PresignedUrlService>();
            builder.Services.AddHttpClient<IS3PhotoObjectInspector, DefaultS3PhotoObjectInspector>();
        }
        else
        {
            builder.Services.AddSingleton<IS3PresignedUrlService, UnavailableS3PresignedUrlService>();
            builder.Services.AddSingleton<IS3PhotoObjectInspector, UnavailableS3PhotoObjectInspector>();
        }
        builder.Services.AddScoped<IPhotoUploadIntentStore, PostgresPhotoUploadIntentStore>();
        builder.Services.AddSingleton<IPhotoByteSanitizer, SkiaPhotoByteSanitizer>();
        builder.Services.AddScoped<IServerPhotoVaultStore, PostgresPhotoVaultStore>();
        builder.Services.AddScoped<ServerPhotoVaultUseCase>();
        builder.Services.AddScoped<IAccountDeletionAuditStore, PostgresAccountDeletionAuditStore>();
        builder.Services.AddScoped<IServerAccountPurgeStore, PostgresAccountPurgeStore>();
        // One try only: Apple accepts an authorization code once, so a repeated invoke would fail anyway.
        builder.Services.AddSingleton<IAmazonLambda>(_ =>
            new AmazonLambdaClient(new AmazonLambdaConfig
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(builder.Configuration["AWS_REGION"] ?? "us-east-2"),
                UseDualstackEndpoint = true,
                MaxErrorRetry = 0
            }));
        builder.Services.AddHttpClient("AppleAccountTokenRevoker", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(services => CreateAppleHandler(services, builder.Configuration));
        builder.Services.AddScoped<IAppleAccountTokenRevoker>(serviceProvider =>
            new AppleAccountTokenRevoker(
                serviceProvider.GetRequiredService<PostgresDbContext>(),
                serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("AppleAccountTokenRevoker"),
                serviceProvider.GetRequiredService<TimeProvider>(),
                builder.Configuration["AppleSignIn:Audience"] ?? string.Empty,
                builder.Configuration["AppleSignIn:TeamId"],
                builder.Configuration["AppleSignIn:KeyId"],
                builder.Configuration["AppleSignIn:PrivateKeyPem"],
                new AppleIdentityTokenValidator(
                    builder.Configuration["AppleSignIn:Audience"] ?? string.Empty,
                    serviceProvider.GetRequiredService<IApplePublicKeySource>(),
                    serviceProvider.GetRequiredService<TimeProvider>())));
        builder.Services.AddScoped<ServerAccountDeletionUseCase>();
        builder.Services.AddScoped<IDeletionReplayService, PostgresDeletionReplayService>();
        var appleKeys = builder.Configuration.GetSection("AppleSignIn:PublicKeys").GetChildren()
            .Where(section => !string.IsNullOrWhiteSpace(section.Value))
            .ToDictionary(section => section.Key, section => section.Value!, StringComparer.Ordinal);
        // Apple rotates its signing keys; the JWKS is cached and the configured keys stay as an offline fallback.
        builder.Services.AddHttpClient("AppleJwks", client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(services => CreateAppleHandler(services, builder.Configuration));
        builder.Services.AddSingleton<IApplePublicKeySource>(serviceProvider =>
            new AppleJwksPublicKeySource(
                serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("AppleJwks"),
                new Uri(builder.Configuration["AppleSignIn:JwksUrl"] ?? "https://appleid.apple.com/auth/keys"),
                appleKeys,
                serviceProvider.GetRequiredService<TimeProvider>()));
        builder.Services.AddScoped<IAccountAuthenticationUseCase>(serviceProvider =>
            new PostgresAccountAuthenticationUseCase(
                serviceProvider.GetRequiredService<PostgresDbContext>(),
                serviceProvider.GetRequiredService<IRegistrationPasswordHasher>(),
                serviceProvider.GetRequiredService<TimeProvider>(),
                signingKey!, issuer!, audience!,
                builder.Configuration["AppleSignIn:Audience"] ?? string.Empty,
                serviceProvider.GetRequiredService<IApplePublicKeySource>(),
                serviceProvider.GetService<IAppleAccountTokenRevoker>(),
                serviceProvider.GetService<Microsoft.Extensions.Logging.ILogger<PostgresAccountAuthenticationUseCase>>()));
        builder.Services.AddHttpClient("FirstPartyEmailChallengeRelay", client => client.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        // AWS SES v2 is authorized by the Lambda execution role; no provider API key is stored.
        // The function's subnets leave only over IPv6, and only the dual-stack SES host has an IPv6 address.
        builder.Services.AddSingleton<IAmazonSimpleEmailServiceV2>(_ =>
            new AmazonSimpleEmailServiceV2Client(new AmazonSimpleEmailServiceV2Config
            {
                RegionEndpoint = RegionEndpoint.GetBySystemName(
                    builder.Configuration["Ses:Region"]
                    ?? builder.Configuration["AWS_REGION"]
                    ?? "us-east-2"),
                UseDualstackEndpoint = true
            }));
        builder.Services.AddSingleton<ISesEmailTransport>(serviceProvider =>
            new AmazonSesEmailTransport(serviceProvider.GetRequiredService<IAmazonSimpleEmailServiceV2>()));
        builder.Services.AddScoped<IEmailChallengeDelivery>(serviceProvider =>
        {
            var fromAddress = builder.Configuration["Ses:FromAddress"];
            var realDeliveryEnabled = builder.Configuration.GetValue<bool>("Ses:EnableRealDelivery");

            if (!string.IsNullOrWhiteSpace(fromAddress) &&
                (!builder.Environment.IsDevelopment() || realDeliveryEnabled))
            {
                return new SesEmailChallengeDelivery(
                    serviceProvider.GetRequiredService<ISesEmailTransport>(),
                    fromAddress,
                    builder.Configuration["Ses:ConfigurationSetName"],
                    serviceProvider.GetService<Microsoft.Extensions.Logging.ILogger<SesEmailChallengeDelivery>>());
            }

            // A local, disposable backend has no AWS identity; log the code so registration stays
            // testable end to end in Development. Every other environment keeps the relay-only path.
            if (builder.Environment.IsDevelopment())
                return new LocalDevelopmentEmailChallengeDelivery();

            return new FirstPartyEmailChallengeDelivery(
                serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("FirstPartyEmailChallengeRelay"),
                builder.Configuration["EmailChallenges:RelayEndpoint"],
                builder.Configuration["EmailChallenges:RelayBearerToken"]);
        });
        builder.Services.AddSingleton<IEmailReceiptTokenIssuer>(_ => new SignedEmailReceiptTokenIssuer(
            builder.Configuration["EmailReceipts:ActiveKeyId"] ?? string.Empty,
            builder.Configuration["EmailReceipts:PrivateKeyPem"] ?? string.Empty,
            builder.Configuration["EmailReceipts:Issuer"] ?? string.Empty,
            builder.Configuration["EmailReceipts:Audience"] ?? string.Empty,
            TimeProvider.System));
        var emailChallengeHmacKeys = builder.Configuration.GetSection("EmailChallenges:HmacKeys").GetChildren()
            .Where(section => !string.IsNullOrWhiteSpace(section.Value))
            .ToDictionary(section => section.Key, section => section.Value!, StringComparer.Ordinal);
        builder.Services.AddScoped<IEmailChallengeUseCase>(serviceProvider => new PostgresEmailChallengeUseCase(
            serviceProvider.GetRequiredService<PostgresDbContext>(),
            serviceProvider.GetRequiredService<IEmailChallengeDelivery>(),
            serviceProvider.GetRequiredService<IEmailReceiptTokenIssuer>(),
            serviceProvider.GetRequiredService<TimeProvider>(),
            emailChallengeHmacKeys,
            builder.Configuration["EmailChallenges:ActiveHmacKeyId"] ?? string.Empty));
        builder.Services.AddHealthChecks()
            .AddCheck<PostgreSqlReadinessCheck>("postgresql")
            .AddCheck<PostgreSqlSchemaCompatibilityCheck>("postgresql-schema");
        builder.Services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = audience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var subject = context.Principal?.FindFirst("sub")?.Value;
                        var tokenId = context.Principal?.FindFirst("jti")?.Value;
                        var sessionId = context.Principal?.FindFirst("sid")?.Value;
                        if (!Guid.TryParse(subject, out var userId) || userId == Guid.Empty ||
                            !Guid.TryParse(tokenId, out var parsedTokenId) || parsedTokenId == Guid.Empty ||
                            !Guid.TryParse(sessionId, out var parsedSessionId) || parsedSessionId == Guid.Empty)
                        {
                            context.Fail("The access token is missing required identity claims.");
                            return;
                        }

                        var authentication = context.HttpContext.RequestServices
                            .GetRequiredService<IAccountAuthenticationUseCase>();
                        if (await authentication.IsAccessTokenRevokedAsync(tokenId!, sessionId!, context.HttpContext.RequestAborted)
                                .ConfigureAwait(false))
                            context.Fail("The access token has been revoked.");
                    }
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.Configure<ExceptionHandlerOptions>(options =>
            options.SuppressDiagnosticsCallback = _ => true);

        configureServices?.Invoke(builder.Services);
        var app = builder.Build();
        app.UseRequestTimingTelemetry();
        app.UseResponseCompression();
        app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
        {
            var exceptionFeature = context.Features.Get<IExceptionHandlerFeature>();
            if (exceptionFeature is null)
                return;

            // A signed token still needs its database-backed revocation check. An unavailable
            // check never grants access, nor should it masquerade as invalid workout input.
            if (string.Equals(exceptionFeature.Path.TrimEnd('/'), WorkoutPlanningEndpointMappings.ReadyPreviewRoute,
                    StringComparison.OrdinalIgnoreCase) &&
                (exceptionFeature.Error is System.Data.Common.DbException ||
                 exceptionFeature.Error.GetBaseException() is System.Net.Sockets.SocketException or TimeoutException))
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(PreviewReadyWorkoutUseCase.Unavailable());
                return;
            }
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.Headers[RequestIdHeader] = context.TraceIdentifier;
            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "An unexpected server error occurred.",
                Extensions =
                {
                    ["requestId"] = context.TraceIdentifier,
                    ["code"] = ApiFailureClassifier.Classify(exceptionFeature.Error)
                }
            }, options: (JsonSerializerOptions?)null, contentType: "application/problem+json");
        }));
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers[RequestIdHeader] = context.TraceIdentifier;
                return Task.CompletedTask;
            });
            await next(context);
        });
        if (trustedProxyAddresses.Length > 0)
            app.UseForwardedHeaders();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet(LiveRoute, () => Results.Ok(new HealthResponse("live", ApiVersion)))
            .AllowAnonymous();
        /// <summary>Writes the bare health status word with no-store caching, disclosing nothing about the checks behind it.</summary>
        static Task WriteHealthStatusAsync(
            HttpContext healthContext,
            Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport report)
        {
            // Status word only. Health entries, descriptions, exception objects and check data are never
            // written: the probe is anonymous and must not disclose schema, identifiers or user data.
            healthContext.Response.ContentType = HealthStatusContentType;
            healthContext.Response.Headers.CacheControl = HealthStatusNoStore;
            var body = report.Status switch
            {
                Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy => HealthStatusHealthy,
                Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded => HealthStatusDegraded,
                _ => HealthStatusUnhealthy
            };
            return healthContext.Response.WriteAsync(body);
        }

        app.MapHealthChecks(ReadyRoute, new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
        {
            ResponseWriter = WriteHealthStatusAsync,
            AllowCachingResponses = false
        })
            .AllowAnonymous();
        app.MapGet(SessionRoute, (HttpContext context) => Results.Ok(new SessionResponse(
            IsAuthenticated: context.User.Identity?.IsAuthenticated == true,
            UserId: context.User.FindFirst("sub")?.Value,
            ApiVersion: ApiVersion)))
            .RequireAuthorization();
        app.MapGet(ProfileUnitsRoute, async (
                HttpContext context,
                ServerProfileUnitsUseCase profileUnits,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var userId))
                    return Results.Unauthorized();

                var settings = await profileUnits.LoadAsync(userId, cancellationToken).ConfigureAwait(false);
                return settings is null ? Results.NotFound() : Results.Ok(settings);
            })
            .RequireAuthorization();
        app.MapPut(ProfileUnitsRoute, async (
                UpdateProfileUnitsRequest request,
                HttpContext context,
                ServerProfileUnitsUseCase profileUnits,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var userId))
                    return Results.Unauthorized();

                var result = await profileUnits.SaveAsync(new SaveServerProfileUnitsRequest(
                    userId,
                    request.ExpectedVersion,
                    request.UseMetricSystem,
                    request.BodyWeightUnit,
                    request.FoodMassUnit,
                    request.HeightUnit,
                    request.DistanceUnit,
                    request.EnergyUnit), cancellationToken).ConfigureAwait(false);

                return result.Status switch
                {
                    SaveServerProfileUnitsStatus.Saved => Results.Ok(new { result.Version }),
                    SaveServerProfileUnitsStatus.ProfileMissing => Results.NotFound(),
                    SaveServerProfileUnitsStatus.VersionConflict => Results.Conflict(new { result.Version }),
                    _ => Results.BadRequest(new AccountRegistrationError("invalidProfileUnitsRequest"))
                };
            })
            .RequireAuthorization();
        app.MapGet("/api/v1/profile", async (
            HttpContext context, ServerProfileUseCase profile, CancellationToken cancellationToken) =>
        {
            if (!TryGetAuthenticatedUserId(context, out var userId)) return Results.Unauthorized();
            var snapshot = await profile.LoadAsync(userId, cancellationToken).ConfigureAwait(false);
            return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
        }).RequireAuthorization();
        app.MapPut("/api/v1/profile", async (
            UpdateServerProfileBody request, HttpContext context, ServerProfileUseCase profile, CancellationToken cancellationToken) =>
        {
            if (!TryGetAuthenticatedUserId(context, out var userId)) return Results.Unauthorized();
            var result = await profile.UpdateProfileAsync(new UpdateServerProfileRequest(userId, request.ExpectedVersion,
                request.Name, request.DateOfBirth, request.SetDateOfBirth, request.Height, request.Weight, request.Goal,
                request.WeightGoalPace, request.TrainingExperienceLevel,
                request.CycleLength, request.DietaryTags, request.EquipmentLevel,
                request.ReproductiveContextJson, request.ProfileImagePath), cancellationToken).ConfigureAwait(false);
            return MapProfileWrite(result);
        }).RequireAuthorization();
        app.MapPut("/api/v1/profile/photo", async (
            SetProfilePhotoRequest request, HttpContext context, ServerProfileUseCase profile,
            ServerPhotoVaultUseCase photoVault, CancellationToken cancellationToken) =>
        {
            if (!TryGetAuthenticatedUserId(context, out var userId)) return Results.Unauthorized();
            var current = await profile.LoadAsync(userId, cancellationToken).ConfigureAwait(false);
            if (current is null) return Results.NotFound();
            var photoId = request.PhotoId is { } requested && requested != Guid.Empty ? requested : (Guid?)null;
            PhotoDownloadUrlResponse? download = null;
            if (photoId is { } selected)
            {
                // Only a committed photo owned by this account may become its avatar.
                download = await photoVault.GetPhotoDownloadUrlAsync(userId, selected, cancellationToken)
                    .ConfigureAwait(false);
                if (download is null)
                    return Results.BadRequest(new AccountRegistrationError("profilePhotoUnavailable"));
            }

            var result = await profile.UpdateProfileAsync(new UpdateServerProfileRequest(userId,
                current.Version, null, null, false, null, null, null, null, null, null, null, null, null,
                photoId?.ToString("D") ?? string.Empty), cancellationToken).ConfigureAwait(false);
            return result.Status switch
            {
                ServerProfileWriteStatus.Saved => Results.Ok(new ProfilePhotoResponse(photoId,
                    download?.PresignedDownloadUrl ?? string.Empty, download?.ExpiresAtUtc)),
                ServerProfileWriteStatus.ProfileMissing => Results.NotFound(),
                ServerProfileWriteStatus.VersionConflict => Results.Conflict(),
                _ => Results.BadRequest(new AccountRegistrationError("invalidProfilePhotoRequest"))
            };
        }).RequireAuthorization();
        app.MapPut("/api/v1/profile/nutrition-preferences", async (
            UpdateServerNutritionPreferencesBody request, HttpContext context, ServerProfileUseCase profile, CancellationToken cancellationToken) =>
        {
            if (!TryGetAuthenticatedUserId(context, out var userId)) return Results.Unauthorized();
            return MapProfileWrite(await profile.UpdateNutritionPreferencesAsync(new UpdateServerNutritionPreferencesRequest(
                userId, request.ExpectedVersion, request.Goal, request.WeightGoalPace, request.DietaryTags), cancellationToken).ConfigureAwait(false));
        }).RequireAuthorization();
        app.MapPut("/api/v1/profile/workout-preferences", async (
            UpdateServerWorkoutPreferencesBody request, HttpContext context, ServerProfileUseCase profile, CancellationToken cancellationToken) =>
        {
            if (!TryGetAuthenticatedUserId(context, out var userId)) return Results.Unauthorized();
            return MapProfileWrite(await profile.UpdateWorkoutPreferencesAsync(new UpdateServerWorkoutPreferencesRequest(
                userId,
                request.ExpectedVersion,
                request.ActivityTypes,
                request.AvailableWeekdays,
                request.ActivitySessionDurationsMinutes,
                request.EquipmentLevel,
                request.RequestedSessionsPerWeek,
                request.ExcludedExerciseIds,
                request.GluteFocus,
                request.EquipmentCapabilities), cancellationToken).ConfigureAwait(false));
        }).RequireAuthorization();
        app.MapPut("/api/v1/profile/nutrition-targets", async (
            UpdateServerNutritionTargetsBody request, HttpContext context, ServerProfileUseCase profile, CancellationToken cancellationToken) =>
        {
            if (!TryGetAuthenticatedUserId(context, out var userId)) return Results.Unauthorized();
            var stringTargets = request.Targets?.ToDictionary(pair => pair.Key, pair => pair.Value.GetRawText()) ?? new Dictionary<string, string>();
            return MapProfileWrite(await profile.UpdateNutritionTargetsAsync(new UpdateServerNutritionTargetsRequest(
                userId, request.ExpectedVersion, stringTargets, request.ClearTargets ?? false), cancellationToken).ConfigureAwait(false));
        }).RequireAuthorization();
        // Development-only: lets an automated simulator journey read the code the local delivery just
        // generated. Registered only in Development; it is absent from every other environment.
        if (app.Environment.IsDevelopment())
        {
            app.MapGet("/api/v1/dev/email-challenge/latest", (string email, int purpose) =>
                MuscleCuties.Infrastructure.PostgreSql.Account.EmailChallenge
                    .LocalDevelopmentEmailChallengeDelivery.TryGetLatestCode(email, purpose, out var code)
                    ? Results.Ok(new { code })
                    : Results.NotFound());
        }

        app.MapGet("/api/v1/accounts/registration/quiz", async (
                GetRegistrationQuizUseCase quiz,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    return Results.Ok(await quiz.ExecuteAsync(cancellationToken).ConfigureAwait(false));
                }
                catch (InvalidOperationException)
                {
                    return Results.Problem("The registration quiz catalog is unavailable.",
                        statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            })
            .AllowAnonymous();

        app.MapPost("/api/v1/accounts/registration", async (
                AccountRegistrationBody request,
                ICompleteAccountRegistrationUseCase registration,
                CancellationToken cancellationToken) =>
            {
                if (request.Profile is { HasConflictingCycleLengths: true })
                    return Results.BadRequest(new AccountRegistrationError("conflictingCycleLengths"));

                var result = await registration.ExecuteAsync(request.ToInput(), cancellationToken).ConfigureAwait(false);
                return result.Status switch
                {
                    CompleteAccountRegistrationStatus.Created => Results.Created(
                        $"/api/v1/accounts/{result.UserId:D}",
                        new AccountRegistrationResponse(result.UserId!.Value, result.Succeeded)),
                    CompleteAccountRegistrationStatus.EmailAlreadyRegistered or
                        CompleteAccountRegistrationStatus.UsernameTaken or
                        CompleteAccountRegistrationStatus.EmailReceiptAlreadyUsed => Results.Conflict(
                            new AccountRegistrationError("registrationConflict")),
                    CompleteAccountRegistrationStatus.InvalidEmailVerification => Results.Unauthorized(),
                    CompleteAccountRegistrationStatus.PrivacyConsentRequired => Results.BadRequest(
                        new AccountRegistrationError("privacyConsentRequired")),
                    CompleteAccountRegistrationStatus.Failed => Results.Conflict(
                        new AccountRegistrationError(result.Status.ToString())),
                    _ => Results.BadRequest(new AccountRegistrationError(result.Status.ToString()))
                };
            })
            .AllowAnonymous();

        app.MapPost("/api/v1/accounts/onboarding/complete", async (
                CompleteAccountOnboardingBody request,
                HttpContext context,
                ICompleteAccountOnboardingUseCase onboarding,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var userId))
                    return Results.Unauthorized();
                if (request.Profile is { HasConflictingCycleLengths: true })
                    return Results.BadRequest(new AccountRegistrationError("conflictingCycleLengths"));

                var result = await onboarding.ExecuteAsync(userId, request.ToInput(), cancellationToken)
                    .ConfigureAwait(false);
                return result.Status switch
                {
                    CompleteAccountOnboardingStatus.Completed => Results.Ok(
                        new AccountRegistrationResponse(userId, OnboardingComplete: true)),
                    CompleteAccountOnboardingStatus.AlreadyCompleted => Results.Conflict(
                        new AccountRegistrationError("onboardingAlreadyCompleted")),
                    CompleteAccountOnboardingStatus.AccountNotFound => Results.NotFound(),
                    CompleteAccountOnboardingStatus.Failed => Results.Conflict(
                        new AccountRegistrationError(result.Status.ToString())),
                    _ => Results.BadRequest(new AccountRegistrationError(result.Status.ToString()))
                };
            })
            .RequireAuthorization();

        app.MapPost($"{AuthenticationRoute}/apple/nonce", async (
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            {
                var nonce = await authentication.CreateAppleNonceAsync(cancellationToken).ConfigureAwait(false);
                return Results.Ok(new AppleNonceResponse(nonce.ChallengeId, nonce.Nonce));
            })
            .AllowAnonymous();
        app.MapPost($"{AuthenticationRoute}/password", async (
                PasswordLoginRequest request,
                HttpContext httpContext,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            SessionOperationHttpResults.OkOrUnauthorized(await authentication.LoginWithPasswordAsync(
                request, httpContext.Connection.RemoteIpAddress?.ToString(), cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();
        app.MapPost($"{AuthenticationRoute}/apple", async (
                AppleLoginRequest request,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            {
                var result = await authentication.LoginWithAppleAsync(request, cancellationToken).ConfigureAwait(false);
                return result.Status switch
                {
                    SessionOperationStatus.Succeeded when result.Tokens is not null => Results.Ok(result.Tokens),
                    // A refused Apple credential carries a stable code so the app can name the cause.
                    _ => Results.Json(
                        new AccountRegistrationError(result.FailureCode ?? "appleInvalidToken"),
                        statusCode: StatusCodes.Status401Unauthorized)
                };
            })
            .AllowAnonymous();
        app.MapPost($"{AuthenticationRoute}/refresh", async (
                RefreshSessionRequest request,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            SessionOperationHttpResults.OkOrUnauthorized(await authentication.RefreshAsync(request, cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();
        app.MapPost($"{AuthenticationRoute}/password/reset", async (
                ResetPasswordRequest request,
                IAccountPasswordResetUseCase passwordReset,
                CancellationToken cancellationToken) =>
            {
                var result = await passwordReset.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    PasswordResetStatus.Succeeded => Results.NoContent(),
                    PasswordResetStatus.InvalidRequest => Results.BadRequest(new AccountRegistrationError("invalidResetRequest")),
                    _ => Results.Unauthorized()
                };
            })
            .AllowAnonymous();
        app.MapPost($"{AuthenticationRoute}/password/change", async (
                ChangePasswordBody request,
                HttpContext context,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var userId))
                    return Results.Unauthorized();
                var result = await authentication.ChangePasswordAsync(
                        userId, request.CurrentPassword, request.NewPassword, cancellationToken)
                    .ConfigureAwait(false);
                return result switch
                {
                    PasswordChangeStatus.Succeeded => Results.NoContent(),
                    PasswordChangeStatus.InvalidCurrentPassword => Results.BadRequest(new { error = "Current password is incorrect." }),
                    PasswordChangeStatus.AccountNotFound => Results.NotFound(new { error = "Account not found." }),
                    _ => Results.BadRequest(new { error = "Please provide a valid new password." })
                };
            })
            .RequireAuthorization();
        app.MapGet($"{AuthenticationRoute}/email-exists", async (
                string? email,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            Results.Ok(await authentication.EmailExistsAsync(email ?? string.Empty, cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();
        app.MapGet($"{AuthenticationRoute}/username-exists", async (
                string? username,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            Results.Ok(await authentication.UsernameExistsAsync(username ?? string.Empty, cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();
        app.MapPost("/api/v1/accounts/migration-claims", async (
                CreateMigrationClaimRequest request,
                HttpContext context,
                IAccountMigrationClaimUseCase migrationClaims,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var destinationUserId))
                    return Results.Forbid();
                var claim = await migrationClaims.CreateAsync(destinationUserId, request, cancellationToken)
                    .ConfigureAwait(false);
                return claim is null
                    ? Results.BadRequest(new AccountRegistrationError("invalidMigrationClaim"))
                    : Results.Ok(claim);
            })
            .RequireAuthorization();
        app.MapPost("/api/v1/accounts/migration-claims/redeem", async (
                RedeemMigrationClaimRequest request,
                HttpContext context,
                IAccountMigrationClaimUseCase migrationClaims,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var destinationUserId))
                    return Results.Forbid();
                var result = await migrationClaims.RedeemAsync(destinationUserId, request, cancellationToken)
                    .ConfigureAwait(false);
                return result.Succeeded
                    ? Results.Ok(result)
                    : Results.Conflict(new AccountRegistrationError("migrationClaimConflict"));
            })
            .RequireAuthorization();
        app.MapDelete("/api/v1/accounts/me", async (
                [FromBody] AccountDeletionRequest request,
                HttpContext context,
                ServerAccountDeletionUseCase accountDeletion,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var userId))
                    return Results.Forbid();
                var result = await accountDeletion.DeleteAccountAsync(userId, cancellationToken, request)
                    .ConfigureAwait(false);
                return Results.Ok(result);
            })
            .RequireAuthorization();
        app.MapPost($"{AuthenticationRoute}/revoke", async (
                RevokeSessionBody request,
                HttpContext context,
                IAccountAuthenticationUseCase authentication,
                CancellationToken cancellationToken) =>
            {
                if (!TryGetAuthenticatedUserId(context, out var userId))
                    return Results.Forbid();
                var tokenId = context.User.FindFirst("jti")?.Value;
                var expirationClaim = context.User.FindFirst("exp")?.Value;
                DateTimeOffset? accessExpiration = long.TryParse(expirationClaim, out var expirationSeconds)
                    ? DateTimeOffset.FromUnixTimeSeconds(expirationSeconds)
                    : null;
                return await authentication.RevokeAsync(
                    new RevokeSessionRequest(userId, request.RefreshToken, tokenId, accessExpiration), cancellationToken).ConfigureAwait(false)
                    ? Results.NoContent()
                    : Results.NotFound();
            })
            .RequireAuthorization();

        app.MapPost($"{EmailChallengeRoute}/start", async (
                StartEmailChallengeRequest request,
                IEmailChallengeUseCase emailChallenges,
                CancellationToken cancellationToken) =>
            MapChallengeStart(await emailChallenges.StartAsync(request, cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();
        app.MapPost($"{EmailChallengeRoute}/resend", async (
                ResendEmailChallengeRequest request,
                IEmailChallengeUseCase emailChallenges,
                CancellationToken cancellationToken) =>
            MapChallengeStart(await emailChallenges.ResendAsync(request, cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();
        app.MapPost($"{EmailChallengeRoute}/verify", async (
                VerifyEmailChallengeRequest request,
                IEmailChallengeUseCase emailChallenges,
                CancellationToken cancellationToken) =>
            MapChallengeVerification(await emailChallenges.VerifyAsync(request, cancellationToken).ConfigureAwait(false)))
            .AllowAnonymous();

        app.MapFoodCatalogEndpoints();
        app.MapFoodMatchEndpoints();
        app.MapNutritionDiaryEndpoints();
        app.MapNutritionBatchAndCopyEndpoints();
        app.MapRecipeEndpoints();
        app.MapWorkoutPlanningEndpoints();
        app.MapRollingPlanEndpoints();
        app.MapWorkoutProgressEndpoints();
        app.MapWorkoutActiveSessionEndpoints();
        app.MapWorkoutArchiveEndpoints();
        app.MapWorkoutInjuryEndpoints();
        app.MapWorkoutPlanAndSessionEndpoints();
        app.MapCycleHistoryEndpoints();
        app.MapCyclePhaseLogEndpoints();
        app.MapServerOverviewEndpoints();
        app.MapCheckInAndInjuryEndpoints();
        app.MapDashboardEndpoints();
        app.MapPhotoVaultEndpoints();
        app.MapHydrationAndProgressEndpoints();

        return app;
    }

    /// <summary>The liveness answer: a status word and the API version the process is running.</summary>
    private sealed record HealthResponse(string Status, string ApiVersion);
    /// <summary>Server requests refresh their diary through API reads, so there are no process-local observers to notify.</summary>
    private sealed class ServerNutritionBatchAndCopyChangeNotifier : INutritionBatchAndCopyChangeNotifier
    {
        /// <summary>Deliberately empty: a server request reloads its diary through the API, so there is no in-process observer to</summary>
        /// notify.</summary>
        public void NotifyNutritionChanged(Guid userId, DateOnly date)
        {
            if (userId == Guid.Empty)
                throw new ArgumentException("A nutrition change requires an owner.", nameof(userId));
            if (date == default)
                throw new ArgumentException("A nutrition change requires a diary date.", nameof(date));
        }
    }

    /// <summary>Whether the caller holds a valid session, and for whom, plus the API version.</summary>
    private sealed record SessionResponse(bool IsAuthenticated, string? UserId, string ApiVersion);
    /// <summary>The current and the wanted password, both required so a session alone cannot change the password.</summary>
    private sealed record ChangePasswordBody(string CurrentPassword, string NewPassword);
    /// <summary>The created account's id and whether it still has to finish onboarding.</summary>
    private sealed record AccountRegistrationResponse(Guid UserId, bool OnboardingComplete);
    /// <summary>A refused registration as a stable code the client translates.</summary>
    private sealed record AccountRegistrationError(string Code);
    /// <summary>The challenge and its nonce, so an Apple sign-in can be completed without a nonce being reused.</summary>
    private sealed record AppleNonceResponse(string ChallengeId, string Nonce);
    /// <summary>The refresh token to revoke on sign-out.</summary>
    private sealed record RevokeSessionBody(string RefreshToken);
    /// <summary>The unit choices with the version the client edited, so an edit made against stale state is refused.</summary>
    private sealed record UpdateProfileUnitsRequest(
        int ExpectedVersion,
        bool UseMetricSystem,
        string? BodyWeightUnit,
        string? FoodMassUnit,
        string? HeightUnit,
        string? DistanceUnit,
        string? EnergyUnit);
    /// <summary>The editable profile fields; the date-of-birth flag distinguishes clearing it from leaving it alone, which a</summary>
    /// nullable date cannot.</summary>
    private sealed record UpdateServerProfileBody(
        int ExpectedVersion, string? Name, DateOnly? DateOfBirth, bool SetDateOfBirth, decimal? Height, decimal? Weight,
        string? Goal, string? WeightGoalPace, string? TrainingExperienceLevel,
        int? CycleLength, string? DietaryTags, string? EquipmentLevel,
        string? ReproductiveContextJson = null, string? ProfileImagePath = null);
    /// <summary>The nutrition preferences with the version they were read at.</summary>
    private sealed record UpdateServerNutritionPreferencesBody(int ExpectedVersion, string Goal, string WeightGoalPace, string DietaryTags);
    /// <summary>The workout preferences with the version they were read at; the exclusions and capabilities are optional so an</summary>
    /// older client can still send the rest.</summary>
    private sealed record UpdateServerWorkoutPreferencesBody(int ExpectedVersion, IReadOnlyList<int> ActivityTypes,
        IReadOnlyList<int> AvailableWeekdays, IReadOnlyDictionary<int, int> ActivitySessionDurationsMinutes,
        string? EquipmentLevel = null,
        IReadOnlyDictionary<int, int>? RequestedSessionsPerWeek = null,
        HashSet<int>? ExcludedExerciseIds = null,
        bool? GluteFocus = null,
        MuscleCuties.Core.Domain.Workout.Planning.EquipmentCapabilities? EquipmentCapabilities = null);
    /// <summary>The complete nutrition target overrides keyed by name, kept as raw JSON so the use case validates each value as a number.</summary>
    private sealed record UpdateServerNutritionTargetsBody(int ExpectedVersion, IReadOnlyDictionary<string, JsonElement> Targets, bool? ClearTargets = null);

    /// <summary>In Lambda, Apple is reached through the relay function; anywhere else, directly.</summary>
    private static HttpMessageHandler CreateAppleHandler(IServiceProvider services, IConfiguration configuration) =>
        !string.IsNullOrWhiteSpace(configuration["AWS_LAMBDA_FUNCTION_NAME"]) &&
        configuration["AppleSignIn:RelayFunctionName"] is { Length: > 0 } relayFunctionName
            ? new AppleRelayHandler(services.GetRequiredService<IAmazonLambda>(), relayFunctionName)
            : new HttpClientHandler { AllowAutoRedirect = false };

    private static readonly JsonSerializerOptions ChallengeJsonOptions = new() { PropertyNamingPolicy = null };

    /// <summary>Maps an email-challenge start outcome onto its HTTP result, including rate-limit and delivery failures.</summary>
    private static IResult MapChallengeStart(EmailChallengeOperationResult result) => result.Status switch
    {
        EmailChallengeStatus.Succeeded => Results.Json(new
        {
            ChallengeId = result.ChallengeId,
            ResendCooldownSeconds = result.ResendCooldownSeconds,
            ExpiresInSeconds = result.ExpiresInSeconds
        }, ChallengeJsonOptions),
        EmailChallengeStatus.RateLimited or EmailChallengeStatus.Cooldown => Results.StatusCode(StatusCodes.Status429TooManyRequests),
        EmailChallengeStatus.DeliveryUnavailable => Results.StatusCode(StatusCodes.Status503ServiceUnavailable),
        _ => Results.BadRequest(new AccountRegistrationError("invalidChallengeRequest"))
    };

    /// <summary>Maps an email-challenge verification outcome onto its HTTP result.</summary>
    private static IResult MapChallengeVerification(EmailChallengeOperationResult result) => result.Status switch
    {
        EmailChallengeStatus.Succeeded => Results.Json(new
        {
            Verified = true,
            VerificationToken = result.VerificationToken,
            ReceiptExpiresInSeconds = result.ReceiptExpiresInSeconds
        }, ChallengeJsonOptions),
        EmailChallengeStatus.InvalidRequest => Results.BadRequest(new AccountRegistrationError("invalidChallengeRequest")),
        _ => Results.Unauthorized()
    };

    /// <summary>
    /// Single reading of the caller's subject. Thirteen endpoint-mapping classes carried their own copy, and two
    /// inlined it again; every one of them parsed the NameIdentifier claim with "sub" as the fallback and treated an
    /// empty GUID as unauthenticated. Endpoints call this instead.
    /// </summary>
    public static bool TryGetUserId(ClaimsPrincipal principal, out Guid userId)
    {
        var subject = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        return Guid.TryParse(subject, out userId) && userId != Guid.Empty;
    }

    /// <summary>Reads the caller's user id from the HTTP context's principal.</summary>
    private static bool TryGetAuthenticatedUserId(HttpContext context, out Guid userId) =>
        TryGetUserId(context.User, out userId);

    /// <summary>Maps a profile write outcome onto its HTTP result, including version conflicts and unknown catalog references.</summary>
    private static IResult MapProfileWrite(ServerProfileWriteResult result) => result.Status switch
    {
        ServerProfileWriteStatus.Saved => Results.Ok(new { result.Version }),
        ServerProfileWriteStatus.ProfileMissing => Results.NotFound(),
        ServerProfileWriteStatus.VersionConflict => Results.Conflict(new { result.Version }),
        ServerProfileWriteStatus.InvalidCatalogReference => Results.UnprocessableEntity(new AccountRegistrationError("invalidCatalogReference")),
        _ => Results.BadRequest(new AccountRegistrationError("invalidProfileRequest"))
    };
}

/// <summary>Maps the account operations' outcomes onto one HTTP result each, so every endpoint answers a refused session</summary>
/// the same way.</summary>
internal static class SessionOperationHttpResults
{
    /// <summary>Answers a session operation with its tokens, or 401 for every refused status.</summary>
    public static IResult OkOrUnauthorized(SessionOperationResult result) => result.Status switch
    {
        SessionOperationStatus.Succeeded when result.Tokens is not null => Results.Ok(result.Tokens),
        _ => Results.Unauthorized()
    };
}

/// <summary>The readiness probe: the process is only reported ready when the database answers, so a deploy is not routed to</summary>
/// an instance that cannot serve.</summary>
internal sealed class PostgreSqlReadinessCheck(PostgresDbContext dbContext) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    /// <summary>Reports healthy only when the database answers a connection check.</summary>
    public async Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await dbContext.Database.CanConnectAsync(cancellationToken)
                ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy()
                : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy();
        }
    }
}

/// <summary>
/// Deployment-order guard. Connectivity alone reported Healthy while dashboard and injuries returned
/// HTTP 500 for a missing column, so readiness now compares the deployed EF model with the schema the
/// database was initialized from, and confirms the security script's objects are present. The
/// description names no schema objects.
/// </summary>
internal sealed class PostgreSqlSchemaCompatibilityCheck(PostgresDbContext dbContext) : Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck
{
    // Fixed descriptions only: no object names, identifiers, counts or user data may leave this check.
    private const string CompatibleDescription = "Database schema matches the deployed model.";
    private const string IncompatibleDescription = "Database schema does not match the deployed model.";
    private const string UnreadableDescription = "Database schema is unreadable.";

    /// <summary>Compares the deployed model with the database schema and reports one fixed description either way.</summary>
    public async Task<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult> CheckHealthAsync(
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var report = await PostgresSchemaDriftInspector.InspectAsync(dbContext, cancellationToken)
                .ConfigureAwait(false);
            return report.IsCompatible
                ? Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(CompatibleDescription)
                : Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy(IncompatibleDescription);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception is deliberately not attached: provider exceptions can carry connection strings,
            // object names and SQL text, and health results are serialised and logged by hosting.
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy(UnreadableDescription);
        }
    }
}

/// <summary>
/// Maps a server failure to a stable, non-sensitive code. The code names the failure class only:
/// no SQL text, table or column names and no user data, so it is safe to return to the client.
/// </summary>
internal static class ApiFailureClassifier
{
    private const string MissingTableSqlState = "42P01";
    private const string MissingColumnSqlState = "42703";
    private const string PermissionDeniedSqlState = "42501";
    private const string DatabaseMissingTableCode = "databaseMissingTable";
    private const string DatabaseMissingColumnCode = "databaseMissingColumn";
    private const string DatabasePermissionDeniedCode = "databasePermissionDenied";
    private const string DatabaseErrorCode = "databaseError";
    private const string DatabaseUnavailableCode = "databaseUnavailable";
    private const string RequestTimeoutCode = "requestTimeout";
    private const string RequestCancelledCode = "requestCancelled";
    private const string InternalErrorCode = "internalError";

    /// <summary>Reduces an exception to the stable error code the API returns, so no message or SQL detail leaks.</summary>
    public static string Classify(Exception exception) => exception switch
    {
        Npgsql.PostgresException { SqlState: MissingTableSqlState } => DatabaseMissingTableCode,
        Npgsql.PostgresException { SqlState: MissingColumnSqlState } => DatabaseMissingColumnCode,
        Npgsql.PostgresException { SqlState: PermissionDeniedSqlState } => DatabasePermissionDeniedCode,
        Npgsql.PostgresException => DatabaseErrorCode,
        Npgsql.NpgsqlException => DatabaseUnavailableCode,
        TimeoutException => RequestTimeoutCode,
        OperationCanceledException => RequestCancelledCode,
        _ => InternalErrorCode
    };
}

