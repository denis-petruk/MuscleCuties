using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Server;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Account.Deletion;
using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;
using MuscleCuties.UseCases.Features.Account.Registration;
using MuscleCuties.UseCases.Features.Account.Registration.Contracts;
using Xunit;

namespace MuscleCuties.Server.Tests;

public sealed class RegistrationAuthenticationRouteTests
{
    private const string RegistrationRoute = "/api/v1/accounts/registration";
    private const string OnboardingCompleteRoute = "/api/v1/accounts/onboarding/complete";
    private const string PasswordRoute = "/api/v1/auth/password";
    private const string RefreshRoute = "/api/v1/auth/refresh";
    private const string SyntheticEmail = "registration@example.test";
    private const string SyntheticUsername = "syntheticregistration";
    private const string SyntheticPassword = "SyntheticRegistration123!";
    private const string SyntheticReceipt = "synthetic-receipt";
    private const string SyntheticFailureDetail = "Synthetic internal validation detail";
    private const string SyntheticRefreshToken = "synthetic-refresh";
    private const int SyntheticCycleDays = 28;
    private const int ConflictingCycleDays = 29;
    private const int SyntheticWorkoutDays = 3;
    private const int SyntheticActivity = 1;
    private const int SyntheticHeightCm = 170;
    private const int SyntheticWeightKg = 70;
    private const int SyntheticQuestionId = 1;
    private const int SyntheticAnswerId = 1;
    private const int SyntheticBirthYear = 1996;
    private const int SyntheticBirthMonth = 4;
    private const int SyntheticBirthDay = 12;
    private static readonly Guid SyntheticUserId = Guid.Parse("a3bef469-af83-48c3-b19f-710174691261");

    [Fact]
    public async Task MobileRegistrationPayloadPreservesProfileAndReceiptWithoutClientPlan()
    {
        await using var fixture = await Fixture.StartAsync();

        var response = await fixture.Client.PostAsJsonAsync(RegistrationRoute, MobileRequest());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var request = Assert.IsType<CompleteAccountRegistrationRequest>(fixture.Registration.LastRequest);
        Assert.Equal(SyntheticCycleDays, request.Profile.CycleLength);
        Assert.Equal(SyntheticHeightCm, request.Profile.HeightCm);
        Assert.Equal(SyntheticWeightKg, request.Profile.WeightKg);
        Assert.Equal(new DateTime(SyntheticBirthYear, SyntheticBirthMonth, SyntheticBirthDay), request.Profile.BirthDate);
        Assert.Equal(SyntheticReceipt, request.EmailVerificationToken);
        Assert.Equal(SyntheticUserId.ToString("D"), request.EmailChallengeId);
        Assert.True(request.PrivacyConsent?.Accepted);
        Assert.Null(request.InitialWorkoutPlanDays);
        Assert.Null(request.InitialWorkoutPlanName);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(SyntheticUserId, body.GetProperty("userId").GetGuid());
        Assert.True(body.GetProperty("onboardingComplete").GetBoolean());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingCycleLengthFieldRemainsCompatible(bool includeMobileField)
    {
        await using var fixture = await Fixture.StartAsync();
        var payload = JsonSerializer.SerializeToNode(MobileRequest())!;
        var profile = payload["profile"]!.AsObject();
        profile["cycleLength"] = SyntheticCycleDays;
        if (!includeMobileField)
            profile.Remove("cycleLengthDays");

        var response = await fixture.Client.PostAsJsonAsync(RegistrationRoute, payload);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(SyntheticCycleDays, fixture.Registration.LastRequest?.Profile.CycleLength);
    }

    [Fact]
    public async Task ConflictingCycleLengthFieldsAreRejectedBeforeRegistration()
    {
        await using var fixture = await Fixture.StartAsync();
        var payload = JsonSerializer.SerializeToNode(MobileRequest())!;
        payload["profile"]!["cycleLength"] = ConflictingCycleDays;

        var response = await fixture.Client.PostAsJsonAsync(RegistrationRoute, payload);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(fixture.Registration.LastRequest);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("conflictingCycleLengths", body.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData(CompleteAccountRegistrationStatus.InvalidEmailVerification, HttpStatusCode.Unauthorized)]
    [InlineData(CompleteAccountRegistrationStatus.PrivacyConsentRequired, HttpStatusCode.BadRequest)]
    [InlineData(CompleteAccountRegistrationStatus.InvalidProfile, HttpStatusCode.BadRequest)]
    [InlineData(CompleteAccountRegistrationStatus.InvalidQuiz, HttpStatusCode.BadRequest)]
    [InlineData(CompleteAccountRegistrationStatus.EmailAlreadyRegistered, HttpStatusCode.Conflict)]
    [InlineData(CompleteAccountRegistrationStatus.UsernameTaken, HttpStatusCode.Conflict)]
    [InlineData(CompleteAccountRegistrationStatus.EmailReceiptAlreadyUsed, HttpStatusCode.Conflict)]
    public async Task RegistrationMapsApplicationFailures(CompleteAccountRegistrationStatus status, HttpStatusCode expected)
    {
        await using var fixture = await Fixture.StartAsync();
        fixture.Registration.Status = status;

        var response = await fixture.Client.PostAsJsonAsync(RegistrationRoute, MobileRequest());

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task RegistrationValidationUsesStableStatusCodeInsteadOfFreeFormDetail()
    {
        await using var fixture = await Fixture.StartAsync();
        fixture.Registration.Status = CompleteAccountRegistrationStatus.InvalidQuiz;
        fixture.Registration.ErrorMessage = SyntheticFailureDetail;

        var response = await fixture.Client.PostAsJsonAsync(RegistrationRoute, MobileRequest());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(nameof(CompleteAccountRegistrationStatus.InvalidQuiz), body.GetProperty("code").GetString());
        Assert.DoesNotContain(SyntheticFailureDetail, body.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PasswordLoginAndRefreshAcceptMobilePayloadAndReturnSessionEnvelope()
    {
        await using var fixture = await Fixture.StartAsync();

        var login = await fixture.Client.PostAsJsonAsync(PasswordRoute,
            new { emailOrUsername = SyntheticEmail, password = SyntheticPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(new PasswordLoginRequest(SyntheticEmail, SyntheticPassword), fixture.Authentication.LastLogin);
        var session = await login.Content.ReadFromJsonAsync<SessionTokens>();
        Assert.NotNull(session);
        Assert.Equal(SyntheticUserId, session.UserId);

        var refresh = await fixture.Client.PostAsJsonAsync(RefreshRoute, new { refreshToken = session.RefreshToken });
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.Equal(new RefreshSessionRequest(SyntheticRefreshToken), fixture.Authentication.LastRefresh);
        Assert.Equal(session, await refresh.Content.ReadFromJsonAsync<SessionTokens>());
    }

    [Theory]
    [InlineData(PasswordRoute)]
    [InlineData(RefreshRoute)]
    public async Task InvalidCredentialsDoNotReturnSessionTokens(string route)
    {
        await using var fixture = await Fixture.StartAsync();
        fixture.Authentication.Status = SessionOperationStatus.InvalidCredentials;

        var response = await fixture.Client.PostAsJsonAsync(route,
            new { emailOrUsername = SyntheticEmail, password = SyntheticPassword, refreshToken = SyntheticRefreshToken });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.DoesNotContain(SyntheticRefreshToken, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static object MobileRequest() => new
    {
        email = SyntheticEmail,
        username = SyntheticUsername,
        password = SyntheticPassword,
        emailVerificationToken = SyntheticReceipt,
        emailChallengeId = SyntheticUserId.ToString("D"),
        privacyConsent = new { noticeVersion = "synthetic-notice", accepted = true, acceptedAtUtc = DateTimeOffset.UnixEpoch },
        profile = new
        {
            name = "Synthetic Registration",
            birthDate = new DateOnly(SyntheticBirthYear, SyntheticBirthMonth, SyntheticBirthDay),
            heightCm = SyntheticHeightCm,
            weightKg = SyntheticWeightKg,
            workoutDaysPerWeek = SyntheticWorkoutDays,
            cycleLengthDays = SyntheticCycleDays,
            selectedActivityTypes = new[] { SyntheticActivity },
            useMetricSystem = true
        },
        quizResponses = new[] { new { questionId = SyntheticQuestionId, answerId = SyntheticAnswerId } }
    };

    [Fact]
    public async Task AuthenticatedOnboardingCompleteRequiresAuthorizationAndReturnsOnboardingComplete()
    {
        await using var fixture = await Fixture.StartAsync();
        var payload = new
        {
            profile = new
            {
                name = "Synthetic Member",
                birthDate = $"{SyntheticBirthYear:D4}-{SyntheticBirthMonth:D2}-{SyntheticBirthDay:D2}",
                heightCm = SyntheticHeightCm,
                weightKg = SyntheticWeightKg,
                cycleLengthDays = SyntheticCycleDays,
                selectedActivityTypes = new[] { SyntheticActivity },
                useMetricSystem = true
            },
            quizResponses = new[] { new { questionId = SyntheticQuestionId, answerId = SyntheticAnswerId } }
        };

        var unauthenticated = await fixture.Client.PostAsJsonAsync(OnboardingCompleteRoute, payload);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using var authenticatedRequest = new HttpRequestMessage(HttpMethod.Post, OnboardingCompleteRoute)
        {
            Content = JsonContent.Create(payload)
        };
        authenticatedRequest.Headers.Authorization =
            new AuthenticationHeaderValue("Bearer", fixture.CreateAccessToken(SyntheticUserId));

        var authenticated = await fixture.Client.SendAsync(authenticatedRequest);

        Assert.Equal(HttpStatusCode.OK, authenticated.StatusCode);
        Assert.Equal(SyntheticUserId, fixture.Onboarding.LastUserId);
        Assert.NotNull(fixture.Onboarding.LastRequest);
        Assert.Equal(SyntheticCycleDays, fixture.Onboarding.LastRequest!.Profile.CycleLength);
        var body = await authenticated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(SyntheticUserId, body.GetProperty("userId").GetGuid());
        Assert.True(body.GetProperty("onboardingComplete").GetBoolean());
    }

    [Fact]
    public async Task DeleteRouteRequiresAuthenticationAndBindsExpectedIdentityBeforeManualPurge()
    {
        var store = new DeletionStoreSpy();
        var revoker = new DeletionRevokerSpy();
        await using var fixture = await Fixture.StartAsync(services =>
        {
            services.RemoveAll<ServerAccountDeletionUseCase>();
            services.AddSingleton(new ServerAccountDeletionUseCase(store, TimeProvider.System, appleTokenRevoker: revoker));
        });

        async Task<HttpResponseMessage> DeleteAsync(Guid? expected, bool authenticated, bool manual)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/accounts/me")
            {
                Content = JsonContent.Create(new { expectedAccountId = expected, allowManualAppleRevocation = manual })
            };
            if (authenticated)
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", fixture.CreateAccessToken(SyntheticUserId));
            return await fixture.Client.SendAsync(request);
        }

        using var anonymous = await DeleteAsync(SyntheticUserId, false, true);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var wrong = await DeleteAsync(Guid.NewGuid(), true, true);
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        var mismatch = await wrong.Content.ReadFromJsonAsync<AccountDeletionResult>();
        Assert.False(mismatch!.Succeeded);
        Assert.Equal(AccountDeletionFailureCode.AccountIdentityChanged, mismatch.FailureCode);
        foreach (var missingOrEmpty in new Guid?[] { null, Guid.Empty })
        {
            using var unbound = await DeleteAsync(missingOrEmpty, true, true);
            var refusal = await unbound.Content.ReadFromJsonAsync<AccountDeletionResult>();
            Assert.False(refusal!.Succeeded);
            Assert.Equal(AccountDeletionFailureCode.AccountIdentityChanged, refusal.FailureCode);
        }
        Assert.Null(store.User);
        Assert.Empty(revoker.Users);

        using var withoutConsent = await DeleteAsync(SyntheticUserId, true, false);
        var needsConsent = await withoutConsent.Content.ReadFromJsonAsync<AccountDeletionResult>();
        Assert.False(needsConsent!.Succeeded);
        Assert.Equal(AccountDeletionFailureCode.AppleAuthorizationRequired, needsConsent.FailureCode);
        Assert.Null(store.User);

        using var confirmed = await DeleteAsync(SyntheticUserId, true, true);
        var deleted = await confirmed.Content.ReadFromJsonAsync<AccountDeletionResult>();
        Assert.True(deleted!.Succeeded);
        Assert.Equal(AppleAccountRevocationStatus.ManualActionRequired, deleted.AppleRevocationStatus);
        Assert.Equal(SyntheticUserId, store.User);
        Assert.All(revoker.Users, user => Assert.Equal(SyntheticUserId, user));
    }

    private sealed class DeletionStoreSpy : IServerAccountPurgeStore
    {
        public Guid? User { get; private set; }
        public Task<AccountDeletionResult> PurgeAccountDataAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            User = userId;
            return Task.FromResult(new AccountDeletionResult(true, 1, [], "Synthetic deletion"));
        }
    }

    private sealed class DeletionRevokerSpy : IAppleAccountTokenRevoker
    {
        public List<Guid> Users { get; } = [];
        public Task<AppleTokenRevocationResult> RevokeAccountTokenAsync(Guid userId,
            AccountDeletionRequest request, CancellationToken cancellationToken = default)
        {
            Users.Add(userId);
            return Task.FromResult(new AppleTokenRevocationResult(false, true,
                "No usable Apple token", AccountDeletionFailureCode.AppleAuthorizationRequired, CanUseManualRevocation: true));
        }
        public Task<string?> ExchangeAuthorizationCodeForRefreshTokenAsync(string? authorizationCode,
            string expectedAppleUserId, string nonce, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Fixture(
        WebApplication app,
        RegistrationSpy registration,
        OnboardingSpy onboarding,
        AuthenticationSpy authentication) : IAsyncDisposable
    {
        private const string TestSigningKey = "synthetic-registration-test-signing-key-only";
        private const string TestIssuer = "synthetic-registration-tests";
        private const string TestAudience = "synthetic-registration-client";

        public HttpClient Client { get; } = app.GetTestClient();
        public RegistrationSpy Registration { get; } = registration;
        public OnboardingSpy Onboarding { get; } = onboarding;
        public AuthenticationSpy Authentication { get; } = authentication;

        public string CreateAccessToken(Guid userId)
        {
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey)),
                SecurityAlgorithms.HmacSha256);
            var token = new JwtSecurityToken(
                issuer: TestIssuer,
                audience: TestAudience,
                claims:
                [
                    new Claim("sub", userId.ToString("D")),
                    new Claim("jti", Guid.CreateVersion7().ToString("D")),
                    new Claim("sid", Guid.CreateVersion7().ToString("D"))
                ],
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(10),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        public static async Task<Fixture> StartAsync(Action<IServiceCollection>? configure = null)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:PostgreSql"] = "Host=127.0.0.1;Port=1;Database=synthetic;Username=synthetic;Password=synthetic",
                ["Authentication:SigningKey"] = TestSigningKey,
                ["Authentication:Issuer"] = TestIssuer,
                ["Authentication:Audience"] = TestAudience
            });
            var registration = new RegistrationSpy();
            var onboarding = new OnboardingSpy();
            var authentication = new AuthenticationSpy();
            var app = ApiApplication.Build(builder, services =>
            {
                services.RemoveAll<ICompleteAccountRegistrationUseCase>();
                services.AddSingleton<ICompleteAccountRegistrationUseCase>(registration);
                services.RemoveAll<ICompleteAccountOnboardingUseCase>();
                services.AddSingleton<ICompleteAccountOnboardingUseCase>(onboarding);
                services.RemoveAll<IAccountAuthenticationUseCase>();
                services.AddSingleton<IAccountAuthenticationUseCase>(authentication);
                configure?.Invoke(services);
            });
            await app.StartAsync();
            return new Fixture(app, registration, onboarding, authentication);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class OnboardingSpy : ICompleteAccountOnboardingUseCase
    {
        public CompleteAccountOnboardingStatus Status { get; set; } = CompleteAccountOnboardingStatus.Completed;
        public Guid? LastUserId { get; private set; }
        public CompleteAccountOnboardingRequest? LastRequest { get; private set; }

        public Task<CompleteAccountOnboardingResult> ExecuteAsync(
            Guid userId,
            CompleteAccountOnboardingRequest request,
            CancellationToken cancellationToken = default)
        {
            LastUserId = userId;
            LastRequest = request;
            return Task.FromResult(new CompleteAccountOnboardingResult(Status, userId));
        }
    }

    [Fact]
    public void TryGetUserIdReadsTheNameIdentifierClaimFirst()
    {
        var userId = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
            new Claim("sub", Guid.NewGuid().ToString())
        }, "synthetic"));

        Assert.True(ApiApplication.TryGetUserId(principal, out var resolved));
        Assert.Equal(userId, resolved);
    }

    [Fact]
    public void TryGetUserIdFallsBackToTheSubjectClaim()
    {
        var userId = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("sub", userId.ToString()) }, "synthetic"));

        Assert.True(ApiApplication.TryGetUserId(principal, out var resolved));
        Assert.Equal(userId, resolved);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void TryGetUserIdRejectsAMissingInvalidOrEmptySubject(string subject)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            string.IsNullOrEmpty(subject) ? Array.Empty<Claim>() : new[] { new Claim("sub", subject) },
            "synthetic"));

        Assert.False(ApiApplication.TryGetUserId(principal, out var resolved));
        Assert.Equal(Guid.Empty, resolved);
    }

    private sealed class RegistrationSpy : ICompleteAccountRegistrationUseCase
    {
        public CompleteAccountRegistrationStatus Status { get; set; } = CompleteAccountRegistrationStatus.Created;
        public string? ErrorMessage { get; set; }
        public CompleteAccountRegistrationRequest? LastRequest { get; private set; }

        public Task<CompleteAccountRegistrationResult> ExecuteAsync(CompleteAccountRegistrationRequest request,
            CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            return Task.FromResult(new CompleteAccountRegistrationResult(Status, SyntheticUserId, ErrorMessage));
        }
    }

    private sealed class AuthenticationSpy : IAccountAuthenticationUseCase
    {
        public SessionOperationStatus Status { get; set; } = SessionOperationStatus.Succeeded;
        public PasswordLoginRequest? LastLogin { get; private set; }
        public RefreshSessionRequest? LastRefresh { get; private set; }
        private readonly SessionTokens tokens = new(SyntheticUserId, "synthetic-access", SyntheticRefreshToken, DateTimeOffset.MaxValue);

        public Task<SessionOperationResult> LoginWithPasswordAsync(PasswordLoginRequest request, string? trustedSourceAddress,
            CancellationToken cancellationToken)
        {
            LastLogin = request;
            return Task.FromResult(new SessionOperationResult(Status, Status == SessionOperationStatus.Succeeded ? tokens : null));
        }

        public Task<SessionOperationResult> RefreshAsync(RefreshSessionRequest request, CancellationToken cancellationToken)
        {
            LastRefresh = request;
            return Task.FromResult(new SessionOperationResult(Status, Status == SessionOperationStatus.Succeeded ? tokens : null));
        }

        public Task<(string ChallengeId, string Nonce)> CreateAppleNonceAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<SessionOperationResult> LoginWithAppleAsync(AppleLoginRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> RevokeAsync(RevokeSessionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> IsAccessTokenRevokedAsync(string tokenId, string sessionId, CancellationToken cancellationToken) => Task.FromResult(false);
    }
}
