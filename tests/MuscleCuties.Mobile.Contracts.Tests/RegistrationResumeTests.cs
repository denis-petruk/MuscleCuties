using System.Net;
using System.Text;
using System.Text.Json;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.Infrastructure.Account.SignIn;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Caching;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Account.SignIn;
using MuscleCuties.UseCases.Features.Onboarding.ProfileSetup;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A verified sign-up survives an app restart until it completes, expires or is cancelled.</summary>
[Collection(nameof(SessionEndCollection))]
public sealed class RegistrationResumeTests
{
    private const string Email = "first@example.test";
    private const string Password = "synthetic-Password1!";

    [Fact]
    public async Task ClosedBeforeSave_ReopensTheFormAndCompletes()
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);
        var form = app.OpenForm();
        await form.LoadDataCommand.ExecuteAsync(null);
        Assert.Equal("first_user", form.Name);
        form.Name = "Mia";
        form.BirthDate = new DateTime(1996, 4, 12);
        form.BirthDateConfirmed = true;
        form.UseMetricSystem = false;
        form.SelectedFeet = 5;
        form.SelectedInches = 6;
        form.SelectTrainingGoalCommand.Execute("Strength");
        form.SelectCyclePhaseCommand.Execute("Luteal");
        form.SelectEquipmentCommand.Execute("Bodyweight");
        form.ToggleWorkoutActivityCommand.Execute(form.WorkoutActivityOptions[0]);
        await device.WaitForAsync(app, () => app.Pending.FormDraft?.Contains("\"Activities\":[") == true
            && !app.Pending.FormDraft.Contains("\"Activities\":[]"));

        var next = device.Start();
        var resume = await next.Pending.ResumeAsync();
        var restored = next.OpenForm();
        await restored.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(RegistrationResumeStatus.Resumed, resume.Status);
        Assert.Equal("Mia", restored.Name);
        Assert.True(restored.BirthDateConfirmed);
        Assert.Equal(new DateTime(1996, 4, 12), restored.BirthDate);
        Assert.False(restored.UseMetricSystem);
        Assert.Equal((5, 6), (restored.SelectedFeet, restored.SelectedInches));
        Assert.True(restored.IsStrengthGoalSelected);
        Assert.True(restored.IsLutealSelected);
        Assert.True(restored.IsNoEquipmentSelected);
        Assert.True(restored.WorkoutActivityOptions[0].IsSelected);
        Assert.False(restored.HasAnsweredWeight);
        Assert.True(restored.IsPasswordRequired);
        Assert.False(form.IsPasswordRequired);

        restored.Password = "tooshort";
        await restored.ContinueCommand.ExecuteAsync(null);
        Assert.Equal("Auth_Register_PasswordRequirements", restored.PasswordError);
        Assert.True(next.Pending.NeedsPassword);
        restored.Password = Password;
        Assert.Empty(restored.PasswordError);
        restored.SelectedWeightLbs = 132;
        Assert.False(restored.IsConsentAsked);
        await restored.ContinueCommand.ExecuteAsync(null);
        Assert.False(next.Pending.NeedsPassword);
        await restored.LoadDataCommand.ExecuteAsync(null);
        await next.Pending.SaveFormDraftAsync("{}");
        Assert.DoesNotContain(Password, device.Secret);

        Assert.True((await next.CompleteAsync()).Succeeded);
        Assert.Equal(Email, next.Server.Registered!.Value.GetProperty("email").GetString());
        Assert.Equal(Password, next.Server.Registered.Value.GetProperty("password").GetString());
        Assert.Equal("receipt-1", next.Server.Registered.Value.GetProperty("emailVerificationToken").GetString());
        await next.Pending.WhenSavedAsync();
        Assert.Null(device.Secret);
        Assert.Equal(RegistrationResumeStatus.None, (await device.Start().Pending.ResumeAsync()).Status);
    }

    [Fact]
    public async Task ExpiredVerification_ForgetsThePasswordAndKeepsOnlyTheEmailForTheForm()
    {
        var device = new Device();
        await device.Start().VerifyAsync(Email);
        Assert.Contains(Email, device.Secret);

        device.Clock.Now += TimeSpan.FromHours(24);
        var next = device.Start();
        var resume = await next.Pending.ResumeAsync();

        Assert.Equal(new RegistrationResume(RegistrationResumeStatus.Expired, Email), resume);
        Assert.False(next.Pending.HasPendingRegistration);
        Assert.Null(device.Secret);
        Assert.Equal(RegistrationResumeStatus.None, (await device.Start().Pending.ResumeAsync()).Status);
    }

    [Fact]
    public async Task PasswordKeptByAnEarlierVersion_IsRemovedOnTheFirstStart()
    {
        var device = new Device();
        await device.Start().VerifyAsync(Email);
        Assert.DoesNotContain(Password, device.Secret);
        device.Secret = device.Secret!.Replace("\"Password\":null", $"\"Password\":\"{Password}\"");
        Assert.Contains(Password, device.Secret);

        var next = device.Start();
        var resume = await next.Pending.ResumeAsync();

        Assert.Equal(RegistrationResumeStatus.Resumed, resume.Status);
        Assert.True(next.Pending.NeedsPassword);
        Assert.Contains(Email, device.Secret);
        Assert.DoesNotContain(Password, device.Secret);
    }

    [Fact]
    public async Task ExpiredWhileInTheBackground_IsForgottenOnReturnOnce()
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);
        Assert.False(app.Pending.TryExpire(out _));

        device.Clock.Now += TimeSpan.FromHours(24);

        Assert.True(app.Pending.TryExpire(out var email));
        Assert.Equal(Email, email);
        await app.Pending.WhenSavedAsync();
        Assert.Null(device.Secret);
        Assert.False(app.Pending.HasPendingRegistration);
        Assert.False(app.Pending.TryExpire(out _));
    }

    [Theory]
    [InlineData("registrationConflict", true)]
    [InlineData("otherConflict", false)]
    public async Task OnlyATakenRegistration_ForgetsTheSignUpAndOffersLogIn(string code, bool taken)
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);
        app.Server.RegistrationConflict = code;

        var result = await app.CompleteAsync();
        await app.Pending.WhenSavedAsync();

        Assert.False(result.Succeeded);
        Assert.Equal(taken ? Email : null, result.SignInEmail);
        Assert.Equal(!taken, app.Pending.HasPendingRegistration);
        Assert.Equal(taken, device.Secret is null);
    }

    [Fact]
    public async Task Cancelled_ForgetsEverythingAndALateFormSaveCannotBringItBack()
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);

        app.Pending.Clear();
        await app.Pending.SaveFormDraftAsync("{}");
        await app.Pending.WhenSavedAsync();

        Assert.Null(device.Secret);
        Assert.Null(app.Pending.FormDraft);
        Assert.Equal(RegistrationResumeStatus.None, (await device.Start().Pending.ResumeAsync()).Status);
    }

    [Fact]
    public async Task SecondAccount_ReplacesTheFirstAndInheritsNothing()
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);
        await app.Pending.SaveFormDraftAsync("{\"Name\":\"Mia\"}");

        await app.StartAsync("second@example.test");
        await app.Pending.WhenSavedAsync();
        // Not verified yet: neither password is on the device.
        Assert.Null(device.Secret);

        await app.EnterCodeAsync();
        var next = device.Start();
        var resume = await next.Pending.ResumeAsync();

        Assert.Equal(new RegistrationResume(RegistrationResumeStatus.Resumed, "second@example.test"), resume);
        Assert.Null(next.Pending.FormDraft);
        Assert.DoesNotContain(Email, device.Secret);
    }

    [Fact]
    public async Task SameEmailCanRegisterAgainRightAway()
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);
        app.Pending.Clear();

        await app.VerifyAsync(Email);

        Assert.True((await app.CompleteAsync()).Succeeded);
        Assert.Equal("receipt-2", app.Server.Registered!.Value.GetProperty("emailVerificationToken").GetString());
    }

    [Fact]
    public async Task SigningInToAnAccount_ForgetsTheUnfinishedSignUp()
    {
        var device = new Device();
        var app = device.Start();
        await app.VerifyAsync(Email);
        await app.Pending.SaveFormDraftAsync("{\"Name\":\"Mia\"}");

        app.Server.RefusesPassword = true;
        Assert.Null(await app.SignInAsync("second@example.test"));
        Assert.True(app.Pending.HasPendingRegistration);

        app.Server.RefusesPassword = false;
        Assert.NotNull(await app.SignInAsync("second@example.test"));
        await app.Pending.WhenSavedAsync();

        Assert.False(app.Pending.HasPendingRegistration);
        Assert.Equal(RegistrationResumeStatus.None, (await device.Start().Pending.ResumeAsync()).Status);
    }

    [Fact]
    public async Task UnreadableStorage_StartsSignedOutInsteadOfFailing()
    {
        var device = new Device { Secret = "not json" };

        Assert.Equal(RegistrationResumeStatus.None, (await device.Start().Pending.ResumeAsync()).Status);
    }

    /// <summary>The keychain level and the check on return live in code that only runs on the device.</summary>
    [Fact]
    public void DeviceWiring_UsesTheUnlockedKeychainAndChecksExpiryOnReturn()
    {
        var transport = ReadSource("Composition", "TransportCompositionExtensions.cs");
        Assert.Contains("SetAsync(signUpKey, value, Security.SecAccessible.WhenUnlockedThisDeviceOnly)", transport);

        var app = ReadSource("App.xaml.cs");
        var resumed = app[app.IndexOf("void OnWindowResumed(", StringComparison.Ordinal)..];
        resumed = resumed[..resumed.IndexOf("void OnWindowStopped(", StringComparison.Ordinal)];
        Assert.Contains("HandleExpiredSignUpAsync()", resumed);
    }

    private static string ReadSource(params string[] relative) => ReadSource(relative, ThisFile());

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    private static string ReadSource(string[] relative, string thisFile) => File.ReadAllText(Path.Combine(
        [Path.GetDirectoryName(thisFile)!, "..", "..", "src", "MuscleCuties.UI", .. relative]));

    /// <summary>One phone: its secure storage and clock outlive each app start.</summary>
    private sealed class Device
    {
        public string? Secret { get; set; }
        public Clock Clock { get; } = new();
        public App Start() => new(this);

        public async Task WaitForAsync(App app, Func<bool> saved)
        {
            for (var attempt = 0; attempt < 200 && !saved(); attempt++)
                await Task.Delay(10);
            Assert.True(saved());
            await app.Pending.WhenSavedAsync();
        }
    }

    private sealed class App
    {
        private readonly MuscleCutiesBackendApiClient _api;
        private readonly MemoryTokens _tokens = new();
        private readonly CloudAccountRegistrationGateway _registration;
        private readonly CloudRegistrationOtpGateway _otp;

        public App(Device device)
        {
            Pending = new PendingRegistrationService(new SavedRegistrationStore(
                () => Task.FromResult(device.Secret),
                value => { device.Secret = value; return Task.CompletedTask; },
                () => device.Secret = null), device.Clock);
            _api = new MuscleCutiesBackendApiClient(
                new HttpClient(Server) { BaseAddress = new Uri("https://api.example.test") },
                _tokens, new TestSnapshotCache(), new VersionedCloudAuthorityGate());
            _registration = new CloudAccountRegistrationGateway(Pending, _api);
            _otp = new CloudRegistrationOtpGateway(Pending, _api, device.Clock);
        }

        public PendingRegistrationService Pending { get; }
        public FakeServer Server { get; } = new();

        public async Task VerifyAsync(string email)
        {
            await StartAsync(email);
            await EnterCodeAsync();
        }

        public async Task StartAsync(string email)
        {
            var started = await _registration.StageAndStartChallengeAsync(email, "first_user", Password,
                CancellationToken.None,
                new RegistrationPrivacyConsent(PrivacyNotice.CurrentVersion, true, DateTimeOffset.UtcNow));
            Assert.True(started.Started);
        }

        public async Task EnterCodeAsync() =>
            Assert.True((await _otp.VerifyAsync(_otp.OpenSession().SessionId, "123456", CancellationToken.None)).Verified);

        public ProfileSetupViewModel OpenForm() => new(
            new SetupUseCase(new CloudProfileSetupStore(Pending)), () => Task.CompletedTask,
            readFormDraft: () => Pending.FormDraft,
            saveFormDraftAsync: Pending.SaveFormDraftAsync,
            formDraftDelay: TimeSpan.FromMilliseconds(1),
            needsPassword: () => Pending.NeedsPassword, setPassword: Pending.SetPassword);

        public Task<SignedInAccount?> SignInAsync(string email) => new CloudAccountSignInStore(
                new MobileJourneyCloudGateway(_api, _tokens, new TestSnapshotCache(), TimeProvider.System), Pending)
            .SignInWithPasswordAsync(email, Password);

        public async Task<QuizCommitResult> CompleteAsync()
        {
            await new CloudProfileSetupStore(Pending).SaveAndPrepareQuizAsync(new ProfileSetupDraft(
                "Mia", new DateTime(1996, 4, 12), 168, 60, string.Empty, 28, [1], true), CancellationToken.None);
            var gateway = new MobileJourneyCloudGateway(_api, _tokens, new TestSnapshotCache(), TimeProvider.System);
            return await new CloudOnboardingQuizStore(Pending, gateway, _api).CommitAsync([], CancellationToken.None);
        }
    }

    private sealed class SetupUseCase(CloudProfileSetupStore store) : IProfileSetupUseCase
    {
        public Task<ProfileSetupLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            store.LoadAsync(cancellationToken);

        public Task<ProfileSetupResult> SaveAndPrepareQuizAsync(ProfileSetupDraft draft,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProfileSetupResult(ProfileSetupError.AccountMissing));
    }

    /// <summary>Answers like the server: 24-hour receipts, one per verified code.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        private int _receipts;
        public JsonElement? Registered { get; private set; }
        public string? RegistrationConflict { get; set; }
        public bool RefusesPassword { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/v1/email-challenges/start":
                    return Json(new { challengeId = Guid.NewGuid(), resendCooldownSeconds = 60, expiresInSeconds = 600 });
                case "/api/v1/email-challenges/verify":
                    return Json(new
                    {
                        verified = true, verificationToken = $"receipt-{++_receipts}", receiptExpiresInSeconds = 86_400
                    });
                case "/api/v1/auth/password" when RefusesPassword:
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                case "/api/v1/accounts/registration" when RegistrationConflict is not null:
                    var refused = Json(new { code = RegistrationConflict });
                    refused.StatusCode = HttpStatusCode.Conflict;
                    return refused;
                case "/api/v1/accounts/registration":
                    Registered = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))
                        .RootElement;
                    return Json(new { });
                default:
                    return Json(new
                    {
                        userId = Guid.NewGuid(), accessToken = "access", refreshToken = "refresh",
                        accessExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(15), isOnboardingComplete = true
                    });
            }
        }

        private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MemoryTokens : IBackendSessionTokenStore
    {
        private BackendSessionTokens? _tokens;

        public Task<BackendSessionTokens?> ReadTokensAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_tokens);

        public Task WriteTokensAsync(BackendSessionTokens tokens, CancellationToken cancellationToken = default)
        {
            _tokens = tokens;
            return Task.CompletedTask;
        }

        public Task ClearTokensAsync(CancellationToken cancellationToken = default)
        {
            _tokens = null;
            return Task.CompletedTask;
        }
    }
}
