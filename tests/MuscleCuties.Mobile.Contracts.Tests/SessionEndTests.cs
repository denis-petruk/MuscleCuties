using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using MuscleCuties.Core.Services;
using MuscleCuties.Core.Services.Auth;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.Infrastructure.ApiClient;
using MuscleCuties.Infrastructure.Caching;
using MuscleCuties.Infrastructure.Cloud;
using MuscleCuties.UI.ViewModels.Dashboard;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.Overview;
using MuscleCuties.UseCases.Features.Cycle.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview;
using MuscleCuties.UseCases.Features.Dashboard.Overview.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Ending a session moves the process-wide account gate, which cancels writes in flight, so these tests run
/// apart from the ones that write through it.</summary>
[CollectionDefinition(nameof(SessionEndCollection), DisableParallelization = true)]
public sealed class SessionEndCollection;

/// <summary>A refused refresh token ends the session once; every other failure keeps it.</summary>
[Collection(nameof(SessionEndCollection))]
public sealed class SessionEndTests
{
    private const string Route = "/api/v1/dashboard/overview";
    private const string Email = "qa@example.test";
    private static readonly Guid Account = Guid.NewGuid();

    [Fact]
    public async Task RefusedRefresh_ClearsTheSessionAndShowsSignInOnceWithTheEmail()
    {
        var app = new Harness(refresh: _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var result = await app.Client.GetAsync<JsonElement>(Route);
        await app.SettleAsync();

        Assert.Equal(BackendApiStatus.Unauthorized, result.Status);
        Assert.Null(app.Store.Tokens);
        Assert.Equal(1, app.Cache.Clears);
        Assert.Equal(1, app.DeviceCleanups);
        Assert.Equal([Email], app.SignInPages);
        // The tokens were already refused, so the normal sign-out has nothing left to revoke.
        Assert.Equal(0, app.SignOuts);
        Assert.False(await app.Coordinator.HasSessionAsync());
        Assert.True(await app.Coordinator.JoinEndingAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefusedRefreshDuringAccountDeletion_SaysSessionEndedOnlyIfTheAccountRemains(bool deleted)
    {
        var app = new Harness(refresh: _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        app.Signal.Hold();
        await app.Client.GetAsync<JsonElement>(Route);
        Assert.False(await app.Coordinator.JoinEndingAsync());
        app.Signal.Release(accountDeleted: deleted);
        await app.SettleAsync();

        Assert.Equal(deleted ? [] : [Email], app.SignInPages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedDelete_CannotTargetChangedAccountOrSession(bool sameAccount)
    {
        var sends = 0;
        var app = new Harness(resource: _ =>
        {
            Interlocked.Increment(ref sends);
            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var auth = provider.GetRequiredService<IAuthService>();
        var id = await auth.GetCurrentUserIdAsync();
        Task<MuscleCuties.Core.Services.Profile.AccountPurgeResult> pending;
        var gate = AccountSessionGate.Shared;
        var replacement = sameAccount ? Account : Guid.NewGuid();
        using (await gate.EnterAsync())
        {
            pending = purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));
            Assert.False(pending.IsCompleted);
            gate.MarkChanged();
            app.Store.Tokens = Active(replacement);
        }

        Assert.False((await pending).Succeeded);
        Assert.Equal(0, sends);
        Assert.Equal(replacement, app.Store.Tokens!.AccountId);
        Assert.Equal(0, app.Cache.Clears);
        Assert.Equal(0, photos.Clears);
    }

    [Fact]
    public async Task ConcurrentDelete_OnlyFirstConfirmedOperationSendsDelete()
    {
        var deletes = 0;
        var app = new Harness(resource: request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                Interlocked.Increment(ref deletes);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"succeeded\":true,\"purgedRecordCount\":1,\"cleanedMediaKeys\":[]}", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();

        var first = purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));
        var second = purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));
        var results = await Task.WhenAll(first, second);

        Assert.True(results[0].Succeeded);
        Assert.False(results[1].Succeeded);
        Assert.Equal(1, deletes);
        Assert.Equal(1, photos.Clears);
        Assert.Null(app.Store.Tokens);
    }

    [Fact]
    public async Task SuccessfulSignIn_CannotPublishThroughHeldAccountGateAndChangesSameAccountRevision()
    {
        var responseReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new Harness(resource: request =>
        {
            Assert.Equal("/api/v1/auth/password", request.RequestUri!.AbsolutePath);
            responseReady.SetResult();
            return LoginResponse(Account);
        });
        app.Store.Tokens = Active(Account);
        var gateway = new MobileJourneyCloudGateway(app.Client, app.Store, app.Cache, TimeProvider.System);
        var gate = AccountSessionGate.Shared;
        var revision = gate.Version;

        Task<BackendApiResponse<BackendSessionTokens>> signingIn;
        using (await gate.EnterAsync())
        {
            signingIn = gateway.SignInWithPasswordAsync("qa@example.test", "synthetic-password");
            await responseReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("access-current", app.Store.Tokens!.AccessToken);
            Assert.False(signingIn.IsCompleted);
        }
        Assert.Equal(BackendApiStatus.Success, (await signingIn).Status);
        Assert.Equal("access-new", app.Store.Tokens!.AccessToken);
        Assert.Equal(revision + 1, gate.Version);
    }

    [Fact]
    public async Task InFlightDelete_DoesNotPublishConcurrentLoginOrClearNewAccount()
    {
        var deletionStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loginResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var permitDeletion = new ManualResetEventSlim();
        var app = new Harness(resource: request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                deletionStarted.SetResult();
                Assert.True(permitDeletion.Wait(TimeSpan.FromSeconds(5)));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"succeeded\":true,\"purgedRecordCount\":1,\"cleanedMediaKeys\":[]}", Encoding.UTF8, "application/json")
                };
            }
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/password")
            {
                loginResponse.SetResult();
                return LoginResponse(Guid.NewGuid());
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();
        var deletion = purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));
        await deletionStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var login = provider.GetRequiredService<MobileJourneyCloudGateway>()
            .SignInWithPasswordAsync("new@example.test", "synthetic-password");
        try
        {
            await loginResponse.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(Account, app.Store.Tokens!.AccountId);
            Assert.False(login.IsCompleted);
        }
        finally { permitDeletion.Set(); }

        Assert.True((await deletion).Succeeded);
        Assert.Equal(BackendApiStatus.Unauthorized, (await login).Status);
        Assert.Null(app.Store.Tokens);
        Assert.Equal(1, photos.Clears);
    }

    [Fact]
    public async Task AppleChallenge_HoldsAccountGateUntilDeletionCompletes()
    {
        var deletes = 0;
        var requests = new List<JsonElement>();
        var loginResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var app = new Harness(resource: request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                requests.Add(JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
                var first = Interlocked.Increment(ref deletes) == 1;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(first
                        ? "{\"succeeded\":false,\"purgedRecordCount\":0,\"cleanedMediaKeys\":[],\"failureCode\":\"appleAuthorizationRequired\"}"
                        : "{\"succeeded\":true,\"purgedRecordCount\":1,\"cleanedMediaKeys\":[]}", Encoding.UTF8, "application/json")
                };
            }
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/password")
            {
                loginResponse.SetResult();
                return LoginResponse(Account);
            }
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        app.Store.Tokens = Active(Account);
        var apple = new ChallengeAppleSignIn();
        using var provider = BuildPurgeProvider(app, out var purge, out var photos, apple);
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();
        var deletion = purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));
        await apple.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var login = provider.GetRequiredService<MobileJourneyCloudGateway>()
            .SignInWithPasswordAsync("qa@example.test", "synthetic-password");
        try
        {
            await loginResponse.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(login.IsCompleted);
            Assert.Equal("access-current", app.Store.Tokens!.AccessToken);
        }
        finally
        {
            apple.Answer.TrySetResult(new PlatformSignInResult("Apple", "synthetic-subject", null, null,
                IdentityToken: "synthetic-token", Nonce: "synthetic-nonce", NonceChallengeId: Guid.NewGuid().ToString(),
                AuthorizationCode: "synthetic-code"));
        }

        Assert.True((await deletion).Succeeded);
        Assert.Equal(2, deletes);
        Assert.All(requests, request => Assert.Equal(Account, request.GetProperty("expectedAccountId").GetGuid()));
        Assert.Equal("synthetic-code", requests[1].GetProperty("authorizationCode").GetString());
        Assert.Equal("synthetic-token", requests[1].GetProperty("identityToken").GetString());
        Assert.Equal("synthetic-nonce", requests[1].GetProperty("nonce").GetString());
        Assert.True(Guid.TryParse(requests[1].GetProperty("nonceChallengeId").GetString(), out _));
        Assert.False(requests[1].GetProperty("allowManualAppleRevocation").GetBoolean());
        Assert.Equal(BackendApiStatus.Unauthorized, (await login).Status);
        Assert.Equal(1, photos.Clears);
        Assert.Null(app.Store.Tokens);
    }

    private sealed class ChallengeAppleSignIn : IAppleSignInService
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<PlatformSignInResult?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PlatformSignInResult?> SignInAsync(CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return Answer.Task.WaitAsync(cancellationToken);
        }
        public Task<AppleCredentialState> GetCredentialStateAsync(string appleUserId) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoUsableAppleToken_RequiresManualConsentAndSendsNoProof(bool consent)
    {
        var requests = new List<JsonElement>();
        var confirmations = 0;
        var app = new Harness(resource: request =>
        {
            if (request.Method != HttpMethod.Delete)
                return new HttpResponseMessage(HttpStatusCode.OK);
            requests.Add(JsonSerializer.Deserialize<JsonElement>(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult()));
            var first = requests.Count == 1;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(first
                    ? "{\"succeeded\":false,\"purgedRecordCount\":0,\"cleanedMediaKeys\":[],\"failureCode\":\"appleAuthorizationRequired\"}"
                    : "{\"succeeded\":true,\"purgedRecordCount\":1,\"cleanedMediaKeys\":[],\"appleRevocationStatus\":\"manualActionRequired\"}", Encoding.UTF8, "application/json")
            };
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos, manualConsent: () =>
        {
            confirmations++;
            return Task.FromResult(consent);
        });
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();
        var result = await purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));

        Assert.Equal(consent, result.Succeeded);
        Assert.Equal(consent, result.ManualAppleRevocationRequired);
        Assert.Equal(1, confirmations);
        Assert.Equal(consent ? 2 : 1, requests.Count);
        Assert.All(requests, request =>
        {
            Assert.Equal(Account, request.GetProperty("expectedAccountId").GetGuid());
            foreach (var field in new[] { "authorizationCode", "identityToken", "nonce", "nonceChallengeId" })
                Assert.True(!request.TryGetProperty(field, out var value) || value.ValueKind == JsonValueKind.Null);
        });
        Assert.False(requests[0].GetProperty("allowManualAppleRevocation").GetBoolean());
        if (consent)
        {
            Assert.True(requests[1].GetProperty("allowManualAppleRevocation").GetBoolean());
            Assert.Null(app.Store.Tokens);
            Assert.Equal(1, photos.Clears);
        }
        else
        {
            Assert.Equal(Account, app.Store.Tokens!.AccountId);
            Assert.Equal(0, photos.Clears);
        }
    }

    [Fact]
    public async Task QueuedSignedOutCleanup_DoesNotClearNewAccount()
    {
        var app = new Harness(resource: _ => throw new InvalidOperationException("Unexpected request"));
        app.Store.Tokens = null;
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var replacement = Guid.NewGuid();
        Task cleanup;
        var gate = AccountSessionGate.Shared;
        using (await gate.EnterAsync())
        {
            cleanup = purge.PurgeAllAccountDataAndKeysAsync();
            Assert.False(cleanup.IsCompleted);
            gate.MarkChanged();
            app.Store.Tokens = Active(replacement);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => cleanup);
        Assert.Equal(replacement, app.Store.Tokens!.AccountId);
        Assert.Equal(0, photos.Clears);
        Assert.Equal(0, app.Cache.Clears);
    }

    [Fact]
    public async Task DelayedProfileLookup_CannotRetargetConfirmedDeletion()
    {
        var replacement = Guid.NewGuid();
        var app = new Harness(resource: request =>
        {
            Assert.Equal("/api/v1/auth/password", request.RequestUri!.AbsolutePath);
            return LoginResponse(replacement);
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var auth = provider.GetRequiredService<IAuthService>();
        var confirmed = new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version);
        var lookup = new DelayedProfileSession();
        var deletion = new LocalProfileAccountDeletion(purge, lookup);
        var coordinator = new ProfilePurgeCoordinator(lookup, deletion);
        var pending = coordinator.PurgeCurrentAccountAsync(confirmed, CancellationToken.None);
        await lookup.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Publish a genuinely new synthetic session via the real gateway while lookup is suspended.
        var gateway = provider.GetRequiredService<MobileJourneyCloudGateway>();
        Assert.Equal(BackendApiStatus.Success, (await gateway.SignInWithPasswordAsync("new@example.test", "synthetic")).Status);
        lookup.Answer.SetResult(await auth.GetCurrentUserIdAsync());

        var result = await pending;
        Assert.False(result.Succeeded);
        Assert.Equal(replacement, app.Store.Tokens!.AccountId);
        Assert.Equal(0, photos.Clears);
        Assert.Equal(0, app.Cache.Clears);
    }

    private sealed class DelayedProfileSession : IProfileAccountSession
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<int> GetCurrentUserIdAsync(CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return Answer.Task.WaitAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task RefusedBackgroundRefreshAfterConfirmedDeletion_CompletesManualAndLocalCleanup()
    {
        var deletes = 0;
        var manualDeleteWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var permitAcknowledgment = new ManualResetEventSlim();
        var app = new Harness(refresh: _ => new HttpResponseMessage(HttpStatusCode.Unauthorized), resource: request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                var first = Interlocked.Increment(ref deletes) == 1;
                if (!first)
                {
                    manualDeleteWaiting.SetResult();
                    Assert.True(permitAcknowledgment.Wait(TimeSpan.FromSeconds(5)));
                }
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(first
                        ? "{\"succeeded\":false,\"purgedRecordCount\":0,\"cleanedMediaKeys\":[],\"failureCode\":\"appleAuthorizationRequired\"}"
                        : "{\"succeeded\":true,\"purgedRecordCount\":1,\"cleanedMediaKeys\":[],\"appleRevocationStatus\":\"manualActionRequired\"}", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos, manualConsent: () => Task.FromResult(true));
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();
        var deletion = purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));
        await manualDeleteWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal(BackendApiStatus.Unauthorized, (await app.Client.GetAsync<JsonElement>(Route)).Status);
            Assert.Null(app.Store.Tokens);
        }
        finally { permitAcknowledgment.Set(); }

        var result = await deletion;
        Assert.True(result.Succeeded);
        Assert.True(result.ManualAppleRevocationRequired);
        Assert.Equal(2, deletes);
        Assert.Equal(1, photos.Clears);
        Assert.Null(app.Store.Tokens);
        Assert.Empty(app.SignInPages);
    }

    [Fact]
    public async Task ConfirmedDeletion_CompletesLocalCleanupWithoutRedundantNetworkRevocation()
    {
        var deletes = 0;
        var postAckRequests = 0;
        var app = new Harness(resource: request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                Interlocked.Increment(ref deletes);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"succeeded\":true,\"purgedRecordCount\":1,\"cleanedMediaKeys\":[],\"appleRevocationStatus\":\"revoked\"}", Encoding.UTF8, "application/json")
                };
            }

            Interlocked.Increment(ref postAckRequests);
            // Connectivity is lost immediately after the server acknowledges deletion.
            throw new HttpRequestException("synthetic network unavailable after confirmed deletion");
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();

        var result = await purge.PurgeAccountDataAsync(id, new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));

        Assert.True(result.Succeeded);
        Assert.False(result.ManualAppleRevocationRequired);
        Assert.Equal(1, deletes);
        Assert.Equal(0, postAckRequests);
        Assert.Null(app.Store.Tokens);
        Assert.Equal(1, app.Cache.Clears);
        Assert.Equal(1, photos.Clears);
    }

    [Theory]
    [InlineData("transport")]
    [InlineData("gatewayTimeout")]
    [InlineData("malformedAck")]
    [InlineData("streamFailure")]
    public async Task AmbiguousDeletionResult_KeepsDeviceDataAndDoesNotReplay(string failure)
    {
        var attempts = 0;
        var app = new Harness(resource: request =>
        {
            Assert.Equal(HttpMethod.Delete, request.Method);
            Interlocked.Increment(ref attempts);
            return failure switch
            {
                "transport" => throw new HttpRequestException("synthetic lost acknowledgment"),
                "gatewayTimeout" => new HttpResponseMessage(HttpStatusCode.GatewayTimeout),
                "malformedAck" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"succeeded\":", Encoding.UTF8, "application/json")
                },
                "streamFailure" => throw new IOException("synthetic response stream failed"),
                _ => throw new InvalidOperationException("Unexpected synthetic case")
            };
        });
        app.Store.Tokens = Active(Account);
        using var provider = BuildPurgeProvider(app, out var purge, out var photos);
        var id = await provider.GetRequiredService<IAuthService>().GetCurrentUserIdAsync();
        var result = await purge.PurgeAccountDataAsync(id,
            new ConfirmedAccountDeletion(Account, AccountSessionGate.Shared.Version));

        Assert.False(result.Succeeded);
        Assert.Contains(MuscleCuties.UI.Services.Localization.UiTextCatalog.Get("Profile_DeleteAccount_UnknownOutcome"), result.Errors);
        Assert.Equal(1, attempts);
        Assert.Equal(Account, app.Store.Tokens!.AccountId);
        Assert.Equal(0, photos.Clears);
        Assert.Equal(0, app.Cache.Clears);
    }

    private static HttpResponseMessage LoginResponse(Guid accountId) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                userId = accountId,
                accessToken = "access-new",
                refreshToken = "refresh-new",
                accessExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(15)
            }), Encoding.UTF8, "application/json")
        };

    private static BackendSessionTokens Active(Guid accountId) =>
        new(accountId, "access-current", "refresh-current", DateTimeOffset.UtcNow.AddMinutes(15));

    private static ServiceProvider BuildPurgeProvider(Harness app, out AppAccountPurgeService purge, out PurgePhotoCache photos,
        IAppleSignInService? appleSignIn = null, Func<Task<bool>>? manualConsent = null)
    {
        var gateway = new MobileJourneyCloudGateway(app.Client, app.Store, app.Cache, TimeProvider.System);
        var services = new ServiceCollection()
            .AddSingleton<IMuscleCutiesBackendApiClient>(app.Client)
            .AddSingleton<IBackendSessionTokenStore>(app.Store)
            .AddSingleton(gateway)
            .AddSingleton<IAuthService>(new CloudAuthService(app.Store, gateway, app.Client));
        if (appleSignIn is not null)
            services.AddSingleton(appleSignIn);
        var provider = services.BuildServiceProvider();
        photos = new PurgePhotoCache();
        purge = new AppAccountPurgeService(provider.GetRequiredService<IServiceScopeFactory>(),
            new Lazy<IAppPreloadService>(() => new PurgePreload()), AccountSessionGate.Shared, photos, app.Signal, manualConsent);
        return provider;
    }

    private sealed class PurgePhotoCache : ILocalPhotoCacheService
    {
        public int Clears { get; private set; }
        public Task ClearAsync(CancellationToken cancellationToken = default) { Clears++; return Task.CompletedTask; }
        public Task ActivateAccountAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task StoreAsync(Guid accountId, Guid photoId, Stream source, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(Guid accountId, Guid photoId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class PurgePreload : IAppPreloadService
    {
        public DateTime LastLoadedDate => default;
        public void InvalidateAll() { }
        public Task PreloadAllAsync() => throw new NotSupportedException();
        public Task PreloadDashboardAsync() => throw new NotSupportedException();
        public Task PreloadRemainingAsync(bool hasPlan = true) => throw new NotSupportedException();
        public Task RetryAfterReconnectAsync() => throw new NotSupportedException();
        public void CancelPreload() => throw new NotSupportedException();
        public Task RefreshAllAsync() => throw new NotSupportedException();
        public void InvalidateDashboard() => throw new NotSupportedException();
        public void InvalidateWorkout() => throw new NotSupportedException();
    }

    [Fact]
    public async Task ConcurrentRefusals_NavigateOnce()
    {
        var app = new Harness(refresh: _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => app.Client.GetAsync<JsonElement>(Route))));
        await app.Client.GetAsync<JsonElement>(Route);
        await app.SettleAsync();

        Assert.Equal(1, app.RefreshCalls);
        Assert.Single(app.SignInPages);
    }

    [Fact]
    public async Task CallerThatLeavesMeanwhile_StillEndsTheSession()
    {
        using var page = new CancellationTokenSource();
        var app = new Harness(refresh: _ =>
        {
            page.Cancel();
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });

        // The page has gone, so its own call may end as cancelled; the session must still be ended in full.
        await Record.ExceptionAsync(() => app.Client.GetAsync<JsonElement>(Route, page.Token));
        await app.SettleAsync();

        Assert.Null(app.Store.Tokens);
        Assert.Equal(1, app.Cache.Clears);
        Assert.Single(app.SignInPages);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task RefreshThatIsNotRefused_KeepsTheSessionAndTheSavedContent(HttpStatusCode status)
    {
        var app = new Harness(refresh: _ => new HttpResponseMessage(status));

        await app.Client.GetAsync<JsonElement>(Route);
        await app.SettleAsync();

        app.AssertSessionKept();
        Assert.Equal(0, app.SignOuts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RefreshThatNeverAnswers_KeepsTheSessionAndTheSavedContent(bool timeout)
    {
        var app = new Harness(refresh: _ => throw (timeout
            ? new TaskCanceledException("timeout")
            : new HttpRequestException("offline")));

        await Assert.ThrowsAnyAsync<Exception>(() => app.Client.GetAsync<JsonElement>(Route));
        await app.SettleAsync();

        app.AssertSessionKept();
    }

    [Fact]
    public async Task ExpiredAccessToken_IsRepairedByOneRotationForAllCallers()
    {
        var app = new Harness();

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => app.Client.GetAsync<JsonElement>(Route))));
        await app.SettleAsync();

        Assert.All(results, result => Assert.Equal(BackendApiStatus.Success, result.Status));
        // A second use of a rotated refresh token would revoke the whole session family on the server.
        Assert.Equal(1, app.RefreshCalls);
        app.AssertSessionKept();
        Assert.Equal("refresh-2", app.Store.Tokens!.RefreshToken);
        Assert.Equal(Email, app.Store.Tokens.SignInIdentifier);
    }

    [Fact]
    public async Task RouteThatStillRefusesAfterAGoodRefresh_DoesNotSignOut()
    {
        var app = new Harness(resource: _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var result = await app.Client.GetAsync<JsonElement>(Route);
        await app.SettleAsync();

        Assert.Equal(BackendApiStatus.Unauthorized, result.Status);
        app.AssertSessionKept();
    }

    [Fact]
    public async Task SecondSession_CanEndAgain()
    {
        var app = new Harness(refresh: _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await app.Client.GetAsync<JsonElement>(Route);
        await app.SettleAsync();

        app.Store.Tokens = Harness.Expired();
        Assert.True(await app.Coordinator.HasSessionAsync());
        Assert.False(await app.Coordinator.JoinEndingAsync());
        await app.Client.GetAsync<JsonElement>(Route);
        await app.SettleAsync();

        Assert.Equal(2, app.SignInPages.Count);
    }

    [Fact]
    public async Task SignInAgain_WithAStoredSession_SignsOutFirstAndKeepsTheEmail()
    {
        var app = new Harness();

        await app.Coordinator.EndAsync();

        Assert.Equal(1, app.SignOuts);
        Assert.Equal([Email], app.SignInPages);
    }

    [Fact]
    public async Task DashboardWithAnEndedSession_OffersSignInAgain()
    {
        var signIns = 0;
        using var today = Dashboard(new UnauthorizedAccessException("unauthorized"), () => signIns++);
        await today.LoadDataCommand.ExecuteAsync(null);

        Assert.True(today.IsPlanUnavailable);
        Assert.True(today.HasTodayRetryAction);
        Assert.Equal("Dashboard_Today_SignInAgain", today.TodayRecoveryActionText);
        Assert.Equal("Ui_Common_Error_SessionExpired", today.TodayLoadFailedBodyText);
        await today.RetryTodayCommand.ExecuteAsync(null);
        Assert.Equal(1, signIns);
    }

    [Fact]
    public async Task DashboardWithAConnectionProblem_OffersRetry()
    {
        var signIns = 0;
        using var today = Dashboard(new HttpRequestException("offline"), () => signIns++);
        await today.LoadDataCommand.ExecuteAsync(null);

        Assert.True(today.HasTodayRetryAction);
        Assert.Equal("Dashboard_Today_TryAgain", today.TodayRecoveryActionText);
        Assert.Equal("Dashboard_Today_LoadFailedBody", today.TodayLoadFailedBodyText);
        await today.RetryTodayCommand.ExecuteAsync(null);
        Assert.Equal(0, signIns);
    }

    private static DashboardViewModel Dashboard(Exception failure, Action signInAgain) => new(
        new FailingDashboard(failure),
        new AdaptivePhaseContextTests.NoopInjuryUseCase(),
        new AdaptivePhaseContextTests.NoopDailyCheckInUseCase(),
        new CyclePhaseProjectionUseCase(),
        new AdaptivePhaseContextTests.NoopProfileUnitsUseCase(),
        () => Task.CompletedTask,
        () => Task.CompletedTask,
        _ => Task.CompletedTask,
        () => Task.CompletedTask,
        () => { },
        signInAgainAsync: () =>
        {
            signInAgain();
            return Task.CompletedTask;
        });

    private sealed class FailingDashboard(Exception failure) : IDashboardOverviewUseCase
    {
        public Task<DashboardOverviewResponse> LoadAsync(DashboardOverviewRequest request,
            CancellationToken cancellationToken = default) => Task.FromException<DashboardOverviewResponse>(failure);

        public Task<DashboardCalendarResponse> LoadCalendarAsync(DashboardCalendarRequest request,
            CancellationToken cancellationToken = default) => Task.FromException<DashboardCalendarResponse>(failure);
    }

    /// <summary>The client, the signal and the coordinator wired as the app wires them, against a rotating server.</summary>
    private sealed class Harness
    {
        private int _refreshCalls;

        public Harness(Func<HttpRequestMessage, HttpResponseMessage>? refresh = null,
            Func<HttpRequestMessage, HttpResponseMessage>? resource = null)
        {
            var signal = Signal = new BackendSessionLostSignal();
            var http = new HttpClient(new Server(request =>
            {
                if (request.RequestUri!.AbsolutePath == "/api/v1/auth/refresh")
                {
                    var call = Interlocked.Increment(ref _refreshCalls);
                    return (refresh ?? (_ => Rotated(call + 1)))(request);
                }
                if (request.Headers.Authorization?.Parameter == "access-1")
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                return resource?.Invoke(request) ?? Json("{}");
            })) { BaseAddress = new Uri("https://api.example.test") };
            Client = new MuscleCutiesBackendApiClient(http, Store, Cache, new VersionedCloudAuthorityGate(), signal);
            Coordinator = new SessionEndCoordinator(signal, Store,
                () => { SignOuts++; Store.Tokens = null; return Task.CompletedTask; },
                () => { DeviceCleanups++; return Task.CompletedTask; },
                email => { SignInPages.Enqueue(email); return Task.CompletedTask; });
        }

        public BackendSessionLostSignal Signal { get; }
        public MuscleCutiesBackendApiClient Client { get; }
        public SessionEndCoordinator Coordinator { get; }
        public MemoryTokenStore Store { get; } = new() { Tokens = Expired() };
        public CountingCache Cache { get; } = new();
        public ConcurrentQueue<string?> SignInPages { get; } = new();
        public int RefreshCalls => _refreshCalls;
        public int SignOuts { get; private set; }
        public int DeviceCleanups { get; private set; }

        public static BackendSessionTokens Expired() =>
            new(Account, "access-1", "refresh-1", DateTimeOffset.UtcNow, SignInIdentifier: Email);

        public Task SettleAsync() => Coordinator.JoinEndingAsync();

        public void AssertSessionKept()
        {
            Assert.NotNull(Store.Tokens);
            Assert.Equal(0, Cache.Clears);
            Assert.Equal(0, DeviceCleanups);
            Assert.Empty(SignInPages);
        }

        private static HttpResponseMessage Rotated(int number) => Json(JsonSerializer.Serialize(new
        {
            userId = Account,
            accessToken = $"access-{number}",
            refreshToken = $"refresh-{number}",
            accessExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(15)
        }));

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
    }

    private sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(5, CancellationToken.None);
            return answer(request);
        }
    }

    private sealed class MemoryTokenStore : IBackendSessionTokenStore
    {
        public BackendSessionTokens? Tokens { get; set; }

        public Task<BackendSessionTokens?> ReadTokensAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task WriteTokensAsync(BackendSessionTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;
            return Task.CompletedTask;
        }

        public Task ClearTokensAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Tokens = null;
            return Task.CompletedTask;
        }
    }

    private sealed class CountingCache : ILocalCacheService
    {
        private int _clears;
        public int Clears => _clears;

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _clears);
            return Task.CompletedTask;
        }

        public Task ActivateAccountAsync(Guid accountId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveActiveWorkoutSnapshotAsync(Guid accountId, ActiveWorkoutSessionSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<ActiveWorkoutSessionSnapshot>?> LoadActiveWorkoutSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveCycleStateSnapshotAsync(Guid accountId, CycleStateSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<CycleStateSnapshot>?> LoadCycleStateSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveNutritionTargetsSnapshotAsync(Guid accountId, DailyNutritionTargetsSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<DailyNutritionTargetsSnapshot>?> LoadNutritionTargetsSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task SaveRollingPlanSnapshotAsync(Guid accountId, RollingPlanCacheSnapshot snapshot, DateTimeOffset capturedAtUtc, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CachedSnapshotEnvelope<RollingPlanCacheSnapshot>?> LoadRollingPlanSnapshotAsync(Guid accountId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
