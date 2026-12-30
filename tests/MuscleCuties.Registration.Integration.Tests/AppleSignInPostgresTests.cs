using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Quiz;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Account.Registration;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Account.Deletion;
using MuscleCuties.UseCases.Features.Account.Deletion.Contracts;
using MuscleCuties.UseCases.Features.Account.Registration;
using MuscleCuties.UseCases.Features.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Workout.Planning;
using Xunit;

namespace MuscleCuties.Registration.Integration.Tests;

[Collection(DisposableDatabaseCollection.Name)]
public sealed class AppleSignInPostgresTests(DisposableDatabaseFixture fixture)
{
    private const string AppleAudience = "com.musclecuties.app";
    private const string AppleKeyId = "syntheticAppleKey";
    private const string SigningKey = "synthetic-apple-signin-key-for-tests-only";
    private const string Issuer = "SyntheticAppleServer";
    private const string Audience = "SyntheticAppleClient";

    [PostgresFact]
    public async Task FirstAppleSignInCreatesAnAccountAndReturnsASession()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_first");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, keys);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "new.apple.member@example.invalid", "synthetic-apple-subject-1");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.NotNull(result.Tokens);
            await using var verification = CreateDbContext(connection);
            var user = await verification.Users.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == result.Tokens!.UserId);
            Assert.Equal("synthetic-apple-subject-1", user.AppleUserId);
            Assert.Equal("Apple", user.CredentialType);
            Assert.Equal("new.apple.member@example.invalid", user.Email);
            Assert.False(user.IsOnboardingComplete);
            Assert.False(result.Tokens!.IsOnboardingComplete);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task AppleSignInLinksAnExistingVerifiedEmailAccountInsteadOfCreatingAnother()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_link");
        try
        {
            using var keys = new SyntheticAppleKey();
            var existingUserId = Guid.CreateVersion7();
            await using (var seed = CreateDbContext(connection))
            {
                seed.Users.Add(new UserRecord
                {
                    Id = existingUserId,
                    Email = "linked.member@example.invalid",
                    Username = "linked_member",
                    CredentialType = "Password",
                    PasswordHash = "synthetic-password-hash",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    IsOnboardingComplete = true
                });
                await seed.SaveChangesAsync();
            }

            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, keys);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "linked.member@example.invalid", "synthetic-apple-subject-2");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.Equal(existingUserId, result.Tokens!.UserId);
            await using var verification = CreateDbContext(connection);
            var user = await verification.Users.AsNoTracking().SingleAsync(candidate => candidate.Id == existingUserId);
            Assert.Equal("synthetic-apple-subject-2", user.AppleUserId);
            Assert.Equal("Password", user.CredentialType);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task AppleSignInSucceedsWithoutStoringAuthorizationCodeWhenTokenExchangeThrowsNetworkError()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_exchange_error");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var db = CreateDbContext(connection);
            var revoker = new FaultingAppleTokenRevoker(() => throw new HttpRequestException("Network is unreachable"));
            var authentication = CreateAuthentication(db, keys, revoker);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "network.fallback@example.invalid", "synthetic-apple-subject-3");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId, "synthetic-apple-auth-code"), default);

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.NotNull(result.Tokens);
            await using var verification = CreateDbContext(connection);
            var user = await verification.Users.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == result.Tokens!.UserId);
            Assert.True(string.IsNullOrWhiteSpace(user.PasswordHash));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task AppleSignInBoundsTokenExchangeTimeoutWithoutStoringAuthorizationCode()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_exchange_timeout");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var db = CreateDbContext(connection);
            var revoker = new FaultingAppleTokenRevoker(async ct =>
            {
                await Task.Delay(TimeSpan.FromSeconds(30), ct);
                return "unexpected-refresh-token";
            });
            var authentication = CreateAuthentication(db, keys, revoker);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "timeout.fallback@example.invalid", "synthetic-apple-subject-4");

            var startedAt = DateTimeOffset.UtcNow;
            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId, "synthetic-timeout-auth-code"), default);
            var elapsed = DateTimeOffset.UtcNow - startedAt;

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.NotNull(result.Tokens);
            Assert.True(elapsed < TimeSpan.FromSeconds(10), $"Expected bounded token exchange timeout, elapsed {elapsed}.");
            await using var verification = CreateDbContext(connection);
            var user = await verification.Users.AsNoTracking()
                .SingleAsync(candidate => candidate.Id == result.Tokens!.UserId);
            Assert.True(string.IsNullOrWhiteSpace(user.PasswordHash));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [Fact]
    public async Task TokenExchangeStoresOnlyRefreshTokenBoundToSignInIdentity()
    {
        using var keys = new SyntheticAppleKey();
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await using var db = CreateDbContext("Host=127.0.0.1;Database=mc_test_unused;Username=synthetic");
        var nonce = "synthetic-nonce";
        var expected = "synthetic-apple-owner";
        var mismatchedToken = keys.CreateToken(nonce, "other@example.invalid", "another-subject");
        var matchedToken = keys.CreateToken(nonce, "owner@example.invalid", expected);
        var responses = new Queue<HttpResponseMessage>(
        [
            GrantResponse(mismatchedToken, "synthetic-wrong-refresh", null),
            GrantResponse(matchedToken, "synthetic-owner-refresh", null),
            GrantResponse(matchedToken, null, "synthetic-access-not-a-refresh")
        ]);
        var handler = new FakeAppleHandler((_, _) => responses.Dequeue());
        using var http = new HttpClient(handler);
        var revoker = CreateRevoker(db, http, keys, signingKey.ExportPkcs8PrivateKeyPem());

        Assert.Null(await revoker.ExchangeAuthorizationCodeForRefreshTokenAsync("wrong-code", expected, nonce));
        Assert.Equal("synthetic-owner-refresh",
            await revoker.ExchangeAuthorizationCodeForRefreshTokenAsync("owner-code", expected, nonce));
        Assert.Null(await revoker.ExchangeAuthorizationCodeForRefreshTokenAsync("access-only-code", expected, nonce));
        Assert.Equal(3, handler.Calls.Count);
        Assert.All(handler.Calls, call => Assert.Equal("/auth/token", call.Path));
    }

    [PostgresFact]
    public async Task StoredRefreshTokenIsNeverRevokedForDifferentSubjectOrUnconfirmedProvider()
    {
        var connection = await fixture.CreateCopyAsync("apple_delete_stored");
        try
        {
            using var keys = new SyntheticAppleKey();
            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await using var db = CreateDbContext(connection);
            var user = await SeedAppleDeletionUserAsync(db, "apple-rt:synthetic-stored-refresh");
            var responses = new Queue<HttpResponseMessage>(
            [
                GrantResponse(keys.CreateToken(null, "other@example.invalid", "other-subject"), null, "synthetic-access"),
                new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
                    { Content = new StringContent("{\"error\":\"unavailable\"}") },
                new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest)
                    { Content = new StringContent("{\"error\":\"invalid_grant\"}") },
                GrantResponse(keys.CreateToken(null, "owner@example.invalid", user.AppleUserId!), null, "synthetic-access"),
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            ]);
            var handler = new FakeAppleHandler((_, _) => responses.Dequeue());
            using var http = new HttpClient(handler);
            var revoker = CreateRevoker(db, http, keys, signingKey.ExportPkcs8PrivateKeyPem());

            var wrong = await revoker.RevokeAccountTokenAsync(user.Id, new AccountDeletionRequest());
            Assert.False(wrong.Succeeded);
            Assert.True(wrong.CanUseManualRevocation);
            var transient = await revoker.RevokeAccountTokenAsync(user.Id, new AccountDeletionRequest(AllowManualAppleRevocation: true));
            Assert.False(transient.Succeeded);
            Assert.False(transient.CanUseManualRevocation);
            Assert.Equal(AccountDeletionFailureCode.AppleRevocationFailed, transient.FailureCode);
            var expired = await revoker.RevokeAccountTokenAsync(user.Id, new AccountDeletionRequest());
            Assert.False(expired.Succeeded);
            Assert.True(expired.CanUseManualRevocation);
            Assert.All(handler.Calls, call => Assert.Equal("/auth/token", call.Path));

            var valid = await revoker.RevokeAccountTokenAsync(user.Id, new AccountDeletionRequest());
            Assert.True(valid.Succeeded);
            Assert.Equal("/auth/revoke", handler.Calls.Last().Path);
            Assert.Contains("token=synthetic-stored-refresh", handler.Calls.Last().Body);
            Assert.Contains("token_type_hint=refresh_token", handler.Calls.Last().Body);
            Assert.Equal(5, handler.Calls.Count);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task FreshDeletionProofBindsCodeToOwnerAndConsumesNonceOnce()
    {
        var connection = await fixture.CreateCopyAsync("apple_delete_proof");
        try
        {
            using var keys = new SyntheticAppleKey();
            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await using var db = CreateDbContext(connection);
            var user = await SeedAppleDeletionUserAsync(db, "apple-code:obsolete-code");
            var auth = CreateAuthentication(db, keys);
            var (firstId, firstNonce) = await auth.CreateAppleNonceAsync(default);
            var (secondId, secondNonce) = await auth.CreateAppleNonceAsync(default);
            var firstProof = keys.CreateToken(firstNonce, "owner@example.invalid", user.AppleUserId!);
            var secondProof = keys.CreateToken(secondNonce, "owner@example.invalid", user.AppleUserId!);
            var responses = new Queue<HttpResponseMessage>(
            [
                GrantResponse(keys.CreateToken(firstNonce, "other@example.invalid", "other-subject"), "wrong-refresh", null),
                GrantResponse(secondProof, null, "synthetic-correct-access"),
                new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            ]);
            var handler = new FakeAppleHandler((_, _) => responses.Dequeue());
            using var http = new HttpClient(handler);
            var revoker = CreateRevoker(db, http, keys, signingKey.ExportPkcs8PrivateKeyPem());

            var bare = await revoker.RevokeAccountTokenAsync(user.Id, new AccountDeletionRequest("bare-code"));
            Assert.Equal(AccountDeletionFailureCode.AppleAuthorizationInvalid, bare.FailureCode);
            var missing = await revoker.RevokeAccountTokenAsync(user.Id, new AccountDeletionRequest());
            Assert.True(missing.CanUseManualRevocation);
            Assert.Empty(handler.Calls);

            var mismatchedCode = new AccountDeletionRequest("wrong-code", firstProof, firstNonce, firstId);
            var rejected = await revoker.RevokeAccountTokenAsync(user.Id, mismatchedCode);
            Assert.Equal(AccountDeletionFailureCode.AppleAuthorizationInvalid, rejected.FailureCode);
            Assert.Single(handler.Calls);
            Assert.Equal("/auth/token", handler.Calls[0].Path);
            var replay = await revoker.RevokeAccountTokenAsync(user.Id, mismatchedCode);
            Assert.Equal(AccountDeletionFailureCode.AppleAuthorizationInvalid, replay.FailureCode);
            Assert.Single(handler.Calls);

            var correct = new AccountDeletionRequest("owner-code", secondProof, secondNonce, secondId);
            Assert.True((await revoker.RevokeAccountTokenAsync(user.Id, correct)).Succeeded);
            Assert.Equal(3, handler.Calls.Count);
            Assert.Equal("/auth/revoke", handler.Calls[2].Path);
            Assert.Contains("token=synthetic-correct-access", handler.Calls[2].Body);
            Assert.Contains("token_type_hint=access_token", handler.Calls[2].Body);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task ManualRevocationDeletesOnlyConfirmedAccountAndRecordsTruthfulOutcome()
    {
        var connection = await fixture.CreateCopyAsync("apple_delete_manual");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var db = CreateDbContext(connection);
            var owner = await SeedAppleDeletionUserAsync(db, null);
            var otherId = Guid.CreateVersion7();
            db.Users.Add(new UserRecord
            {
                Id = otherId, Email = "other-member@example.invalid", Username = "other_member",
                CredentialType = "Password", PasswordHash = "synthetic-hash",
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
            var handler = new FakeAppleHandler((_, _) => throw new InvalidOperationException("No Apple call expected."));
            using var http = new HttpClient(handler);
            var revoker = CreateRevoker(db, http, keys, null);
            var audit = new PostgresAccountDeletionAuditStore(db);
            var deletion = new ServerAccountDeletionUseCase(new PostgresAccountPurgeStore(db, TimeProvider.System),
                TimeProvider.System, audit, revoker);

            var first = await deletion.DeleteAccountAsync(owner.Id, default, new AccountDeletionRequest());
            Assert.False(first.Succeeded);
            Assert.Equal(AccountDeletionFailureCode.AppleAuthorizationRequired, first.FailureCode);
            Assert.True(await db.Users.AnyAsync(row => row.Id == owner.Id));
            var final = await deletion.DeleteAccountAsync(owner.Id, default, new AccountDeletionRequest(
                AllowManualAppleRevocation: true, ExpectedAccountId: owner.Id));
            Assert.True(final.Succeeded);
            Assert.Equal(AppleAccountRevocationStatus.ManualActionRequired, final.AppleRevocationStatus);
            Assert.False(await db.Users.AnyAsync(row => row.Id == owner.Id));
            Assert.True(await db.Users.AnyAsync(row => row.Id == otherId));
            Assert.Empty(handler.Calls);
            var recorded = Assert.Single(await audit.GetDeletionAuditsAsync());
            Assert.Equal(owner.Id, recorded.UserId);
            Assert.Equal("UserRequested:AppleManualActionRequired", recorded.Reason);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task FirstAppleSignInProvisionsInitialProfileSoWorkoutPreferencesCanBeSaved()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_profile_provision");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, keys);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "apple.workout@example.invalid", "synthetic-apple-subject-5");

            var authResult = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.Succeeded, authResult.Status);
            var userId = authResult.Tokens!.UserId;

            await using var profileDb = CreateDbContext(connection);
            var profileStore = new PostgresProfileDataStore(profileDb, TimeProvider.System);
            var snapshot = await profileStore.LoadAsync(userId, default);

            Assert.NotNull(snapshot);
            Assert.Equal(1, snapshot!.Version);
            Assert.Null(snapshot.DateOfBirth);
            Assert.Equal(string.Empty, snapshot.EquipmentLevel);

            var saveResult = await profileStore.UpdateWorkoutPreferencesAsync(
                new UpdateServerWorkoutPreferencesRequest(
                    userId,
                    snapshot.Version,
                    [0],
                    [1, 3, 5],
                    new Dictionary<int, int> { [0] = 45 },
                    "FullGym",
                    new Dictionary<int, int>(),
                    new HashSet<int>(),
                    false),
                default);

            Assert.Equal(ServerProfileWriteStatus.Saved, saveResult.Status);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task AuthenticatedAppleAccountCompletesOnboardingAndPersistsProfileQuizAndCycleAnchor()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_full_onboarding");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var authDb = CreateDbContext(connection);
            var authentication = CreateAuthentication(authDb, keys);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "apple.onboard@example.invalid", "synthetic-apple-subject-onboard");

            var firstSignIn = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);
            Assert.Equal(SessionOperationStatus.Succeeded, firstSignIn.Status);
            Assert.NotNull(firstSignIn.Tokens);
            Assert.False(firstSignIn.Tokens!.IsOnboardingComplete);
            var userId = firstSignIn.Tokens.UserId;

            await using var onboardingDb = CreateDbContext(connection);
            var onboardingStore = new PostgresCompleteAccountRegistrationStore(onboardingDb, TimeProvider.System);
            var onboardingUseCase = new CompleteAccountOnboardingUseCase(onboardingStore, TimeProvider.System);
            var quiz = await onboardingStore.LoadQuizQuestionsAsync(default);
            var selections = BuildQuizSelections(quiz);

            var completion = await onboardingUseCase.ExecuteAsync(
                userId,
                new CompleteAccountOnboardingRequest(
                    new ProfileSetupDraft(
                        "Synthetic Onboarded Member",
                        DateTime.UtcNow.AddYears(-26),
                        166f,
                        60f,
                        string.Empty,
                        28,
                        [(int)WorkoutActivityType.HighVolumeStrength],
                        UseMetricSystem: true),
                    selections),
                default);

            Assert.Equal(CompleteAccountOnboardingStatus.Completed, completion.Status);

            await using var verifyDb = CreateDbContext(connection);
            var completedUser = await verifyDb.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            Assert.True(completedUser.IsOnboardingComplete);
            await SyntheticTenantSession.SetAsync(verifyDb, userId);
            var completedProfile = await verifyDb.UserProfiles.AsNoTracking().SingleAsync(p => p.UserId == userId);
            Assert.Equal("Synthetic Onboarded Member", completedProfile.Name);
            Assert.NotNull(completedProfile.DateOfBirth);
            Assert.Equal(166m, completedProfile.Height);
            Assert.Equal(60m, completedProfile.Weight);
            Assert.Equal("MaintainHealth", completedProfile.Goal);
            Assert.Equal("FullGym", completedProfile.EquipmentLevel);
            Assert.True(await verifyDb.UserQuizResponses.AsNoTracking().AnyAsync(r => r.UserId == userId));
            Assert.True(await verifyDb.CycleLogs.AsNoTracking().AnyAsync(c => c.UserId == userId));

            var (challengeId2, nonce2) = await authentication.CreateAppleNonceAsync(default);
            var token2 = keys.CreateToken(nonce2, "apple.onboard@example.invalid", "synthetic-apple-subject-onboard");
            var secondSignIn = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token2, nonce2, challengeId2), default);
            Assert.Equal(SessionOperationStatus.Succeeded, secondSignIn.Status);
            Assert.True(secondSignIn.Tokens!.IsOnboardingComplete);

            var refreshed = await authentication.RefreshAsync(
                new RefreshSessionRequest(secondSignIn.Tokens.RefreshToken), default);
            Assert.Equal(SessionOperationStatus.Succeeded, refreshed.Status);
            Assert.True(refreshed.Tokens!.IsOnboardingComplete);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task LegacyUnfilledAppleAccountIsRoutedBackToOnboardingOnSignIn()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_legacy_unfilled");
        try
        {
            using var keys = new SyntheticAppleKey();
            var legacyUserId = Guid.CreateVersion7();
            await using (var seed = CreateDbContext(connection))
            {
                seed.Users.Add(new UserRecord
                {
                    Id = legacyUserId,
                    Email = "legacy.unfilled@example.invalid",
                    Username = "legacy_unfilled",
                    AppleUserId = "synthetic-legacy-unfilled-subject",
                    CredentialType = "Apple",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    IsOnboardingComplete = true
                });
                await seed.SaveChangesAsync();
            }

            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, keys);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, "legacy.unfilled@example.invalid", "synthetic-legacy-unfilled-subject");

            var result = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.NotNull(result.Tokens);
            Assert.False(result.Tokens!.IsOnboardingComplete);
            await using var verify = CreateDbContext(connection);
            var user = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == legacyUserId);
            Assert.False(user.IsOnboardingComplete);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task ProfileLoadBackfillsMissingProfileForExistingUserAndReturnsNullForUnknownUser()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("apple_profile_backfill");
        try
        {
            var existingUserId = Guid.CreateVersion7();
            await using (var seed = CreateDbContext(connection))
            {
                seed.Users.Add(new UserRecord
                {
                    Id = existingUserId,
                    Email = "legacy.apple@example.invalid",
                    Username = "legacy_apple",
                    AppleUserId = "synthetic-legacy-apple-subject",
                    CredentialType = "Apple",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    IsOnboardingComplete = true
                });
                await seed.SaveChangesAsync();
            }

            await using var profileDb = CreateDbContext(connection);
            var profileStore = new PostgresProfileDataStore(profileDb, TimeProvider.System);

            var unknownSnapshot = await profileStore.LoadAsync(Guid.CreateVersion7(), default);
            Assert.Null(unknownSnapshot);

            var backfilled = await profileStore.LoadAsync(existingUserId, default);
            Assert.NotNull(backfilled);
            Assert.Equal(1, backfilled!.Version);
            Assert.Null(backfilled.DateOfBirth);

            var saveResult = await profileStore.UpdateWorkoutPreferencesAsync(
                new UpdateServerWorkoutPreferencesRequest(
                    existingUserId,
                    backfilled.Version,
                    [0],
                    [1, 3, 5],
                    new Dictionary<int, int> { [0] = 45 },
                    "HomeDumbbellsBands",
                    new Dictionary<int, int>(),
                    new HashSet<int>(),
                    false),
                default);

            Assert.Equal(ServerProfileWriteStatus.Saved, saveResult.Status);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresTheory]
    [InlineData("missing")]
    [InlineData("future")]
    [InlineData("underage")]
    public async Task AppleOnboardingRefusesAMissingFutureOrUnderageDateOfBirthAndWritesNoProfile(string dateCase)
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync($"apple_dob_{dateCase}");
        try
        {
            using var keys = new SyntheticAppleKey();
            await using var authDb = CreateDbContext(connection);
            var authentication = CreateAuthentication(authDb, keys);
            var (challengeId, nonce) = await authentication.CreateAppleNonceAsync(default);
            var token = keys.CreateToken(nonce, $"apple.dob.{dateCase}@example.invalid", $"synthetic-apple-dob-{dateCase}");

            var firstSignIn = await authentication.LoginWithAppleAsync(
                new AppleLoginRequest(token, nonce, challengeId), default);
            Assert.Equal(SessionOperationStatus.Succeeded, firstSignIn.Status);
            Assert.NotNull(firstSignIn.Tokens);
            var userId = firstSignIn.Tokens!.UserId;

            var birthDate = dateCase switch
            {
                "future" => DateTime.UtcNow.AddDays(1),
                "underage" => DateTime.UtcNow.AddYears(-17),
                _ => default(DateTime)
            };

            await using var onboardingDb = CreateDbContext(connection);
            var onboardingStore = new PostgresCompleteAccountRegistrationStore(onboardingDb, TimeProvider.System);
            var onboardingUseCase = new CompleteAccountOnboardingUseCase(onboardingStore, TimeProvider.System);
            var quiz = await onboardingStore.LoadQuizQuestionsAsync(default);

            var completion = await onboardingUseCase.ExecuteAsync(
                userId,
                new CompleteAccountOnboardingRequest(
                    new ProfileSetupDraft(
                        "Synthetic Refused Member",
                        birthDate,
                        166f,
                        60f,
                        string.Empty,
                        28,
                        [(int)WorkoutActivityType.HighVolumeStrength],
                        UseMetricSystem: true),
                    BuildQuizSelections(quiz)),
                default);

            Assert.Equal(CompleteAccountOnboardingStatus.InvalidProfile, completion.Status);
            Assert.False(completion.Succeeded);
            Assert.NotNull(completion.ErrorMessage);
            if (dateCase == "underage")
                Assert.Contains("18", completion.ErrorMessage, StringComparison.Ordinal);
            else
                Assert.Equal("Please provide your date of birth.", completion.ErrorMessage);

            await using var verifyDb = CreateDbContext(connection);
            var user = await verifyDb.Users.AsNoTracking().SingleAsync(candidate => candidate.Id == userId);
            Assert.False(user.IsOnboardingComplete);
            await SyntheticTenantSession.SetAsync(verifyDb, userId);
            var profile = await verifyDb.UserProfiles.AsNoTracking()
                .SingleOrDefaultAsync(candidate => candidate.UserId == userId);
            Assert.Null(profile?.DateOfBirth);
            Assert.NotEqual("Synthetic Refused Member", profile?.Name);
            Assert.False(await verifyDb.UserQuizResponses.AsNoTracking()
                .AnyAsync(response => response.UserId == userId));
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task ProfileUpdateCannotClearOrReplaceAnEligibleDateOfBirth()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("profile_dob_guard");
        try
        {
            var userId = Guid.CreateVersion7();
            var storedDateOfBirth = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-30));
            await using (var seed = CreateDbContext(connection))
            {
                seed.Users.Add(new UserRecord
                {
                    Id = userId,
                    Email = "dob.guard@example.invalid",
                    Username = "dob_guard",
                    CredentialType = "Password",
                    PasswordHash = "synthetic-password-hash",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    IsOnboardingComplete = true
                });
                await seed.SaveChangesAsync();
                await SyntheticTenantSession.SetAsync(seed, userId);
                seed.UserProfiles.Add(new UserProfileRecord
                {
                    Id = Guid.CreateVersion7(),
                    UserId = userId,
                    Name = "Date Of Birth Member",
                    DateOfBirth = storedDateOfBirth,
                    Height = 166m,
                    Weight = 60m,
                    CycleLength = 28,
                    UpdatedAt = DateTime.UtcNow
                });
                await seed.SaveChangesAsync();
            }

            await using var db = CreateDbContext(connection);
            var store = new PostgresProfileDataStore(db, TimeProvider.System);
            var useCase = new ServerProfileUseCase(
                store,
                new GetReviewedExerciseExclusionCatalogV020UseCase(new EmptyExclusionCatalogStore()));
            var snapshot = await store.LoadAsync(userId, default);
            Assert.NotNull(snapshot);

            DateOnly?[] refusedDates =
            [
                null,
                DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)),
                DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-17))
            ];
            foreach (var refusedDate in refusedDates)
            {
                var refused = await useCase.UpdateProfileAsync(
                    new UpdateServerProfileRequest(
                        userId, snapshot!.Version, null, refusedDate, true, null, null, null, null, null, null, null, null),
                    default);
                Assert.Equal(ServerProfileWriteStatus.InvalidRequest, refused.Status);
            }

            var unchanged = await store.LoadAsync(userId, default);
            Assert.Equal(storedDateOfBirth, unchanged!.DateOfBirth);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    [PostgresFact]
    public async Task LegacyCompletedPasswordAccountWithoutADateOfBirthIsSentBackToOnboarding()
    {
        if (!fixture.Available)
            return;

        var connection = await fixture.CreateCopyAsync("legacy_complete_password");
        try
        {
            const string password = "Synthetic-Password-1!";
            var hasher = new Pbkdf2RegistrationPasswordHasher();
            var userId = Guid.CreateVersion7();
            await using (var seed = CreateDbContext(connection))
            {
                seed.Users.Add(new UserRecord
                {
                    Id = userId,
                    Email = "legacy.dob@example.invalid",
                    Username = "legacy_dob",
                    CredentialType = "Password",
                    PasswordHash = hasher.HashPassword(password),
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                    IsOnboardingComplete = true
                });
                await seed.SaveChangesAsync();
            }

            using var keys = new SyntheticAppleKey();
            await using var db = CreateDbContext(connection);
            var authentication = CreateAuthentication(db, keys);
            var result = await authentication.LoginWithPasswordAsync(
                new PasswordLoginRequest("legacy.dob@example.invalid", password), "127.0.0.1", default);

            Assert.Equal(SessionOperationStatus.Succeeded, result.Status);
            Assert.NotNull(result.Tokens);
            Assert.False(result.Tokens!.IsOnboardingComplete);

            await using var verifyDb = CreateDbContext(connection);
            var user = await verifyDb.Users.AsNoTracking().SingleAsync(candidate => candidate.Id == userId);
            Assert.False(user.IsOnboardingComplete);
        }
        finally
        {
            await fixture.DropAsync(connection);
        }
    }

    /// <summary>The quiz answers a complete onboarding needs, chosen from the stored catalog.</summary>
    private static QuizSelectionDto[] BuildQuizSelections(IReadOnlyList<AccountRegistrationQuizQuestion> quiz)
    {
        DayOfWeek[] availableWeekdays = [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday];
        return quiz
            .Where(question => question.QuestionType != QuizQuestionType.GoalPace)
            .SelectMany(question => question.QuestionType == QuizQuestionType.AvailableWeekdays
                ? question.Answers.Where(answer => availableWeekdays.Any(day => answer.MappedValue == (int)day))
                    .Select(answer => new QuizSelectionDto(question.Id, answer.Id))
                : [new QuizSelectionDto(question.Id, question.QuestionType switch
                {
                    QuizQuestionType.Goal => question.Answers.Single(answer =>
                        answer.MappedValue == (int)UserGoal.MaintainHealth).Id,
                    QuizQuestionType.ExperienceLevel => question.Answers.Single(answer =>
                        answer.MappedValue == (int)TrainingExperienceLevel.Beginner).Id,
                    QuizQuestionType.CurrentCyclePhase => question.Answers.Single(answer =>
                        answer.MappedValue == (int)CyclePhase.Follicular).Id,
                    QuizQuestionType.SessionDuration => question.Answers.First().Id,
                    QuizQuestionType.Equipment => question.Answers.Single(answer =>
                        answer.MappedValue == 1).Id,
                    _ => question.Answers.First().Id
                })]).ToArray();
    }

    /// <summary>The exclusion catalog the profile write path consults; these tests exclude nothing.</summary>
    private sealed class EmptyExclusionCatalogStore : IReviewedExerciseExclusionCatalogV020Store
    {
        public Task<IReadOnlyList<ReviewedExerciseExclusionOptionV020>> LoadAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ReviewedExerciseExclusionOptionV020>>([]);
    }

    private static PostgresDbContext CreateDbContext(string connection)
    {
        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connection).Options;
        return new PostgresDbContext(options);
    }

    private static PostgresAccountAuthenticationUseCase CreateAuthentication(
        PostgresDbContext db,
        SyntheticAppleKey keys,
        IAppleAccountTokenRevoker? appleTokenRevoker = null) =>
        new(db,
            new Pbkdf2RegistrationPasswordHasher(),
            TimeProvider.System,
            SigningKey,
            Issuer,
            Audience,
            AppleAudience,
            new StaticApplePublicKeySource(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [AppleKeyId] = keys.PublicKeyPem
            }),
            appleTokenRevoker);

    private static AppleAccountTokenRevoker CreateRevoker(PostgresDbContext db, HttpClient http,
        SyntheticAppleKey keys, string? privateKey) => new(db, http, TimeProvider.System, AppleAudience,
        "synthetic-team", "synthetic-key", privateKey, new AppleIdentityTokenValidator(AppleAudience,
            new StaticApplePublicKeySource(new Dictionary<string, string> { [AppleKeyId] = keys.PublicKeyPem }),
            TimeProvider.System));

    private static async Task<UserRecord> SeedAppleDeletionUserAsync(PostgresDbContext db, string? stored)
    {
        var row = new UserRecord
        {
            Id = Guid.CreateVersion7(), Email = "owner@example.invalid", Username = "apple_owner",
            AppleUserId = "synthetic-apple-owner", CredentialType = "Apple", PasswordHash = stored,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        db.Users.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private static HttpResponseMessage GrantResponse(string idToken, string? refreshToken, string? accessToken) =>
        new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                id_token = idToken, refresh_token = refreshToken, access_token = accessToken
            }))
        };

    private sealed class FakeAppleHandler(Func<HttpRequestMessage, string, HttpResponseMessage> response) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Calls { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Calls.Add((request.RequestUri!.AbsolutePath, body));
            return response(request, body);
        }
    }

    private sealed class StaticApplePublicKeySource(IReadOnlyDictionary<string, string> keys)
        : IApplePublicKeySource
    {
        public Task<string?> FindPublicKeyPemAsync(
            string keyId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(keys.TryGetValue(keyId, out var pem) ? pem : null);
    }

    private sealed class FaultingAppleTokenRevoker(Func<CancellationToken, Task<string?>> exchangeAsync)
        : IAppleAccountTokenRevoker
    {
        public FaultingAppleTokenRevoker(Func<string?> syncAction)
            : this(_ => Task.FromResult(syncAction()))
        {
        }

        public Task<string?> ExchangeAuthorizationCodeForRefreshTokenAsync(
            string? authorizationCode,
            string expectedAppleUserId,
            string nonce,
            CancellationToken cancellationToken = default) =>
            exchangeAsync(cancellationToken);

        public Task<AppleTokenRevocationResult> RevokeAccountTokenAsync(
            Guid userId,
            AccountDeletionRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AppleTokenRevocationResult(true, true));
    }

    private sealed class SyntheticAppleKey : IDisposable
    {
        private readonly RSA _rsa = RSA.Create(2048);

        public string PublicKeyPem => _rsa.ExportSubjectPublicKeyInfoPem();

        public string CreateToken(string? rawNonce, string email, string subject)
        {
            var now = DateTimeOffset.UtcNow;
            var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", kid = AppleKeyId }));
            var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object?>
            {
                ["iss"] = "https://appleid.apple.com",
                ["aud"] = AppleAudience,
                ["sub"] = subject,
                ["nonce"] = rawNonce is null ? null : AppleIdentityTokenValidator.Hash(rawNonce),
                ["iat"] = now.ToUnixTimeSeconds(),
                ["exp"] = now.AddMinutes(5).ToUnixTimeSeconds(),
                ["email"] = email
            }));
            var signature = _rsa.SignData(
                Encoding.ASCII.GetBytes($"{header}.{payload}"),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);
            return $"{header}.{payload}.{Encode(signature)}";
        }

        public void Dispose() => _rsa.Dispose();

        private static string Encode(byte[] value) =>
            Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
