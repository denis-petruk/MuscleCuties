using System.Text;
using Microsoft.Extensions.Logging;
using MuscleCuties.Core.Domain.Auth;
using MuscleCuties.Core.Domain.Onboarding;
using MuscleCuties.Infrastructure.PostgreSql.Account.Deletion;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Account.Authentication;
using MuscleCuties.UseCases.Features.Account.Deletion;
using MuscleCuties.UseCases.Features.Account.Registration;

namespace MuscleCuties.Infrastructure.PostgreSql.Account.Authentication;

/// <summary>The server-side auth flow on PostgreSQL: password and Apple sign-in, refresh rotation, revocation and the existence checks registration depends on.</summary>
public sealed class PostgresAccountAuthenticationUseCase : IAccountAuthenticationUseCase
{
    private const int AccessLifetimeMinutes = 15;
    private const int RefreshLifetimeDays = 30;
    private const int AppleNonceLifetimeMinutes = 5;
    private const int ExpiredSessionRetentionDays = 1;
    private const int MaximumLoginIdentifierCharacters = 320;
    private const int MaximumGeneratedUsernameCharacters = 32;
    private const int GeneratedUsernameSuffixCharacters = 8;
    private static readonly TimeSpan AppleTokenExchangeTimeout = TimeSpan.FromSeconds(3);
    private readonly PostgresDbContext dbContext;
    private readonly IRegistrationPasswordHasher passwordHasher;
    private readonly PostgresPasswordLoginLimiter passwordLoginLimiter;
    private readonly TimeProvider timeProvider;
    private readonly byte[] accessSigningKey;
    private readonly string issuer;
    private readonly string audience;
    private readonly AppleIdentityTokenValidator appleIdentityValidator;
    private readonly IAppleAccountTokenRevoker? appleTokenRevoker;
    private readonly ILogger<PostgresAccountAuthenticationUseCase>? logger;

    /// <summary>Takes the stores, hasher and limiter the sign-in flow uses.</summary>
    public PostgresAccountAuthenticationUseCase(
        PostgresDbContext dbContext,
        IRegistrationPasswordHasher passwordHasher,
        TimeProvider timeProvider,
        string accessSigningKey,
        string issuer,
        string audience,
        string appleAudience,
        IApplePublicKeySource applePublicKeySource,
        IAppleAccountTokenRevoker? appleTokenRevoker = null,
        ILogger<PostgresAccountAuthenticationUseCase>? logger = null)
    {
        this.dbContext = dbContext;
        this.passwordHasher = passwordHasher;
        this.timeProvider = timeProvider;
        this.accessSigningKey = Encoding.UTF8.GetBytes(accessSigningKey);
        passwordLoginLimiter = new PostgresPasswordLoginLimiter(dbContext, timeProvider, this.accessSigningKey);
        this.issuer = issuer;
        this.audience = audience;
        appleIdentityValidator = new AppleIdentityTokenValidator(
            appleAudience, applePublicKeySource, timeProvider);
        this.appleTokenRevoker = appleTokenRevoker;
        this.logger = logger;
    }

    /// <summary>Issues a single-use Apple Sign-In nonce challenge and returns its id and raw nonce.</summary>
    public async Task<(string ChallengeId, string Nonce)> CreateAppleNonceAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await dbContext.AppleSignInNonces.Where(item => item.ExpiresAtUtc <= now.UtcDateTime)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var nonce = Encode(RandomNumberGenerator.GetBytes(32));
        var nonceHash = Hash(nonce);
        var record = new AppleSignInNonceRecord
        {
            Id = Guid.CreateVersion7(),
            NonceHash = nonceHash,
            ExpiresAtUtc = now.AddMinutes(AppleNonceLifetimeMinutes).UtcDateTime
        };
        dbContext.AppleSignInNonces.Add(record);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (record.Id.ToString("D"), nonce);
    }

    /// <summary>Signs in with password and email, applying the login limiter.</summary>
    public async Task<SessionOperationResult> LoginWithPasswordAsync(
        PasswordLoginRequest request,
        string? trustedSourceAddress,
        CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.EmailOrUsername) ||
            request.EmailOrUsername.Length > MaximumLoginIdentifierCharacters || string.IsNullOrEmpty(request.Password))
            return new SessionOperationResult(SessionOperationStatus.InvalidCredentials);

        var normalizedIdentifier = request.EmailOrUsername.Trim().ToLowerInvariant();
        if (!await passwordLoginLimiter.ReserveAsync(normalizedIdentifier, trustedSourceAddress, cancellationToken)
                .ConfigureAwait(false))
            return new SessionOperationResult(SessionOperationStatus.InvalidCredentials);

        var user = await dbContext.Users.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.NormalizedEmail == normalizedIdentifier ||
                (candidate.Username != null && candidate.Username.Trim().ToLower() == normalizedIdentifier), cancellationToken)
            .ConfigureAwait(false);
        if (user is not null && !await passwordLoginLimiter.ReserveCanonicalAccountAsync(user.Id, cancellationToken)
                .ConfigureAwait(false))
            return new SessionOperationResult(SessionOperationStatus.InvalidCredentials);
        var passwordVerified = passwordHasher.VerifyPassword(request.Password, user?.PasswordHash ?? string.Empty);
        if (user is null || !passwordVerified)
            return new SessionOperationResult(SessionOperationStatus.InvalidCredentials);

        var isOnboardingComplete = await ResolveOnboardingCompletionAsync(
            user.Id, user.IsOnboardingComplete, timeProvider.GetUtcNow().UtcDateTime, cancellationToken).ConfigureAwait(false);
        var familyId = Guid.CreateVersion7();
        var result = await CreateSessionAsync(user.Id, familyId, isOnboardingComplete, cancellationToken).ConfigureAwait(false);
        await passwordLoginLimiter.ClearAccountAfterSuccessAsync(user, normalizedIdentifier, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Signs in with an Apple token, creating the account on first use.</summary>
    public async Task<SessionOperationResult> LoginWithAppleAsync(
        AppleLoginRequest request,
        CancellationToken cancellationToken)
    {
        if (request is null)
            return new SessionOperationResult(SessionOperationStatus.InvalidAppleIdentity);

        var validation = await appleIdentityValidator
            .ValidateAsync(request.IdentityToken, request.Nonce, cancellationToken)
            .ConfigureAwait(false);
        if (!validation.IsValid || validation.Identity is null)
        {
            logger?.LogInformation("Apple sign-in rejected before session lookup: {Outcome}", validation.Outcome);
            return new SessionOperationResult(
                SessionOperationStatus.InvalidAppleIdentity,
                FailureCode: AppleIdentityTokenValidator.FailureCode(validation.Outcome));
        }

        var identity = validation.Identity;

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var nonceId = Guid.TryParse(request.NonceChallengeId, out var parsedId) ? parsedId : Guid.Empty;
        var nonce = await dbContext.AppleSignInNonces.SingleOrDefaultAsync(
            item => item.Id == nonceId && item.NonceHash == Hash(request.Nonce), cancellationToken).ConfigureAwait(false);
        if (nonce is null || nonce.ExpiresAtUtc <= now || nonce.RedeemedAtUtc is not null)
        {
            logger?.LogInformation("Apple sign-in rejected at the nonce challenge");
            return new SessionOperationResult(
                SessionOperationStatus.InvalidAppleIdentity,
                FailureCode: "appleNonceExpired");
        }

        string? appleRefreshToken = null;
        if (!string.IsNullOrWhiteSpace(request.AuthorizationCode) && appleTokenRevoker is not null)
        {
            using var exchangeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            exchangeCts.CancelAfter(AppleTokenExchangeTimeout);
            try
            {
                appleRefreshToken = await appleTokenRevoker
                    .ExchangeAuthorizationCodeForRefreshTokenAsync(request.AuthorizationCode, identity.AppleUserId, request.Nonce, exchangeCts.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger?.LogWarning(
                    "Apple token exchange skipped during sign-in ({ExceptionType}); no new refresh token stored.",
                    ex.GetType().Name);
            }
        }

        return await dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(() => LoginWithAppleTransactionalAsync(
                nonceId, identity, appleRefreshToken,
                request.FirstName, request.LastName, now, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <summary>Runs the Apple sign-in inside one transaction.</summary>
    private async Task<SessionOperationResult> LoginWithAppleTransactionalAsync(
        Guid nonceId,
        AppleVerifiedIdentity identity,
        string? appleRefreshToken,
        string? firstName,
        string? lastName,
        DateTime now,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var redeemed = await dbContext.AppleSignInNonces
            .Where(item => item.Id == nonceId && item.RedeemedAtUtc == null && item.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RedeemedAtUtc, now), cancellationToken)
            .ConfigureAwait(false);
        if (redeemed != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SessionOperationResult(
                SessionOperationStatus.InvalidAppleIdentity,
                FailureCode: "appleNonceExpired");
        }

        var user = await dbContext.Users.SingleOrDefaultAsync(
            candidate => candidate.AppleUserId == identity.AppleUserId, cancellationToken).ConfigureAwait(false);
        if (user is null && !string.IsNullOrWhiteSpace(identity.Email))
        {
            // Existing password accounts keep their credentials and gain the Apple identity when
            // Apple verifies the same email address. This is the only automatic account link.
            var normalizedEmail = identity.Email.Trim().ToLowerInvariant();
            user = await dbContext.Users.SingleOrDefaultAsync(
                candidate => candidate.NormalizedEmail == normalizedEmail && candidate.AppleUserId == null,
                cancellationToken).ConfigureAwait(false);
            if (user is not null)
            {
                user.AppleUserId = identity.AppleUserId;
                user.UpdatedAt = now;
            }
        }

        if (user is null)
        {
            var requestedEmail = identity.Email?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(requestedEmail))
            {
                logger?.LogWarning("Apple sign-in released no email for a new account");
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new SessionOperationResult(
                    SessionOperationStatus.InvalidAppleIdentity,
                    FailureCode: "appleMissingEmail");
            }

            if (await dbContext.Users.AsNoTracking().AnyAsync(
                    candidate => candidate.NormalizedEmail == requestedEmail, cancellationToken)
                    .ConfigureAwait(false))
            {
                logger?.LogWarning("Apple sign-in email is already linked to another Apple identity");
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new SessionOperationResult(
                    SessionOperationStatus.InvalidAppleIdentity,
                    FailureCode: "appleEmailAlreadyLinked");
            }

            user = await CreateAppleAccountAsync(identity, firstName, lastName, now, cancellationToken)
                .ConfigureAwait(false);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, user.Id, cancellationToken)
            .ConfigureAwait(false);
        var existingProfile = await dbContext.UserProfiles.AsNoTracking()
            .SingleOrDefaultAsync(profile => profile.UserId == user.Id, cancellationToken)
            .ConfigureAwait(false);
        if (existingProfile is null)
        {
            var initialProfile = DefaultUserProfileFactory.CreateInitial(user.Id, user.Username, now);
            dbContext.UserProfiles.Add(initialProfile);
            existingProfile = initialProfile;
        }

        // A stored completion only counts while the profile carries an eligible date of birth: Apple accounts
        // created before onboarding enforcement, and rows whose date was never set, route back through it.
        if (user.IsOnboardingComplete && !HasEligibleBirthDate(existingProfile.DateOfBirth, now))
        {
            user.IsOnboardingComplete = false;
            user.UpdatedAt = now;
        }

        var canStoreAppleToken = string.Equals(user.CredentialType, "Apple", StringComparison.OrdinalIgnoreCase) ||
                                 string.IsNullOrWhiteSpace(user.PasswordHash) ||
                                 user.PasswordHash.StartsWith(AppleAccountTokenRevoker.StoredRefreshTokenPrefix, StringComparison.Ordinal) ||
                                 user.PasswordHash.StartsWith(AppleAccountTokenRevoker.StoredAuthCodePrefix, StringComparison.Ordinal);
        if (canStoreAppleToken)
        {
            if (!string.IsNullOrWhiteSpace(appleRefreshToken))
            {
                user.PasswordHash = $"{AppleAccountTokenRevoker.StoredRefreshTokenPrefix}{appleRefreshToken.Trim()}";
                user.UpdatedAt = now;
            }
            else if (user.PasswordHash?.StartsWith(AppleAccountTokenRevoker.StoredAuthCodePrefix, StringComparison.Ordinal) == true)
            {
                // Codes are single-use and expire within five minutes; remove obsolete legacy fallback.
                user.PasswordHash = string.Empty;
                user.UpdatedAt = now;
            }
        }

        var familyId = Guid.CreateVersion7();
        var result = await CreateSessionAsync(user.Id, familyId, user.IsOnboardingComplete, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>True when the date of birth is present and inside the eligible age range.</summary>
    private static bool HasEligibleBirthDate(DateOnly? dateOfBirth, DateTime now) =>
        dateOfBirth is { } date &&
        BirthDateEligibilityRule.Assess(date.ToDateTime(TimeOnly.MinValue), now) == BirthDateEligibility.Eligible;

    /// <summary>
    ///     The onboarding flag the app must see: a stored completion counts only while the profile carries an
    ///     eligible date of birth, so a legacy row cannot stay complete without one.
    /// </summary>
    private async Task<bool> ResolveOnboardingCompletionAsync(
        Guid userId,
        bool storedCompletion,
        DateTime now,
        CancellationToken cancellationToken)
    {
        if (!storedCompletion)
            return false;

        if (dbContext.Database.CurrentTransaction is not null)
            return await ApplyOnboardingCompletionAsync(userId, now, cancellationToken).ConfigureAwait(false);

        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var resolved = await ApplyOnboardingCompletionAsync(userId, now, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return resolved;
        }).ConfigureAwait(false);
    }

    /// <summary>Withdraws a completion whose profile has no eligible date of birth and reports the effective flag.</summary>
    private async Task<bool> ApplyOnboardingCompletionAsync(Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        await PostgresTenantContext.SetForCurrentTransactionAsync(dbContext, userId, cancellationToken)
            .ConfigureAwait(false);
        var dateOfBirth = await dbContext.UserProfiles.AsNoTracking()
            .Where(profile => profile.UserId == userId)
            .Select(profile => (DateOnly?)profile.DateOfBirth)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (HasEligibleBirthDate(dateOfBirth, now))
            return true;

        var user = await dbContext.Users.SingleOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
            return false;

        user.IsOnboardingComplete = false;
        user.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return false;
    }

    /// <summary>
    ///     Creates an account from a verified Apple identity, taking the email only when Apple released it and
    ///     marking onboarding incomplete so the quiz, and with it the birth date, still has to run. The username is
    ///     <c>first_last</c> from the name Apple released; Apple sends that name only on the first authorization, so
    ///     the email-derived fallback exists for later first-time sign-ins.
    /// </summary>
    private async Task<UserRecord> CreateAppleAccountAsync(
        AppleVerifiedIdentity identity,
        string? firstName,
        string? lastName,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var subjectHash = Hash(identity.AppleUserId)[..GeneratedUsernameSuffixCharacters];
        var email = identity.Email?.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email))
            email = $"apple-{subjectHash}@appleid.invalid";

        var preferredUsername = AuthInputValidator.ComposeFirstLastNameUsername(firstName, lastName);
        var username = await ReserveUsernameAsync(
            preferredUsername.Length > 0 ? preferredUsername : FallbackUsernameBase(email),
            cancellationToken).ConfigureAwait(false);

        var user = new UserRecord
        {
            Id = Guid.CreateVersion7(),
            Email = email,
            Username = username,
            AppleUserId = identity.AppleUserId,
            CredentialType = "Apple",
            CreatedAt = now,
            UpdatedAt = now,
            IsOnboardingComplete = false,
            PrivacyNoticeVersion = "apple-signin-v1",
            PrivacyNoticeAcceptedAtUtc = now
        };
        dbContext.Users.Add(user);
        logger?.LogInformation("Created an Apple account for a first-time sign-in");
        return user;
    }

    /// <summary>The email local part reduced to username characters, used when Apple released no name.</summary>
    private static string FallbackUsernameBase(string email)
    {
        var username = new string(email.Split('@')[0]
            .Where(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-')
            .ToArray());
        if (string.IsNullOrWhiteSpace(username))
            username = "apple";
        var maximum = MaximumGeneratedUsernameCharacters - GeneratedUsernameSuffixCharacters - 1;
        return username.Length > maximum ? username[..maximum] : username;
    }

    /// <summary>
    ///     Keeps the preferred username intact and numbers a collision, so two people with one name both get an
    ///     account instead of the second sign-in failing on the unique username index.
    /// </summary>
    private async Task<string> ReserveUsernameAsync(string baseUsername, CancellationToken cancellationToken)
    {
        var candidate = baseUsername;
        for (var attempt = 2; attempt <= 20; attempt++)
        {
            var normalized = candidate.ToLowerInvariant();
            var taken = await dbContext.Users.AsNoTracking()
                .AnyAsync(user => user.Username != null && user.Username.ToLower() == normalized, cancellationToken)
                .ConfigureAwait(false);
            if (!taken)
                return candidate;

            var suffix = $"_{attempt}";
            var available = MaximumGeneratedUsernameCharacters - suffix.Length;
            var stem = baseUsername.Length > available ? baseUsername[..available].TrimEnd('_', '-', '.') : baseUsername;
            candidate = $"{stem}{suffix}";
        }

        var fallbackSuffix = $"_{Guid.CreateVersion7():N}"[..(GeneratedUsernameSuffixCharacters + 1)];
        var fallbackStem = baseUsername.Length > MaximumGeneratedUsernameCharacters - fallbackSuffix.Length
            ? baseUsername[..(MaximumGeneratedUsernameCharacters - fallbackSuffix.Length)].TrimEnd('_', '-', '.')
            : baseUsername;
        return $"{fallbackStem}{fallbackSuffix}";
    }

    /// <summary>Exchanges a refresh token for a new pair inside one transaction, marking the old token replaced so a replay is refused.</summary>
    public async Task<SessionOperationResult> RefreshAsync(RefreshSessionRequest request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.RefreshToken))
            return new SessionOperationResult(SessionOperationStatus.InvalidRefreshToken);
        var tokenHash = Hash(request.RefreshToken);
        return await dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(() => RefreshTransactionalAsync(tokenHash, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <summary>Refreshes the session tokens inside one transaction.</summary>
    private async Task<SessionOperationResult> RefreshTransactionalAsync(
        string tokenHash,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var session = await dbContext.RefreshSessions
            .FromSqlInterpolated($"SELECT * FROM app.refresh_sessions WHERE token_hash = {tokenHash} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var nowOffset = timeProvider.GetUtcNow();
        var now = nowOffset.UtcDateTime;
        if (session is null || session.ExpiresAtUtc <= now || session.RevokedAtUtc is not null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SessionOperationResult(SessionOperationStatus.InvalidRefreshToken);
        }

        if (session.ReplacedAtUtc is not null)
        {
            await dbContext.RefreshSessions.Where(item => item.FamilyId == session.FamilyId && item.RevokedAtUtc == null)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAtUtc, now), cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new SessionOperationResult(SessionOperationStatus.InvalidRefreshToken);
        }

        session.ReplacedAtUtc = now;
        var nextToken = Encode(RandomNumberGenerator.GetBytes(32));
        dbContext.RefreshSessions.Add(new RefreshSessionRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = session.UserId,
            FamilyId = session.FamilyId,
            TokenHash = Hash(nextToken),
            CreatedAtUtc = now,
            ExpiresAtUtc = nowOffset.AddDays(RefreshLifetimeDays).UtcDateTime
        });
        var storedOnboardingComplete = await dbContext.Users.AsNoTracking()
            .Where(candidate => candidate.Id == session.UserId)
            .Select(candidate => (bool?)candidate.IsOnboardingComplete)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) ?? false;
        var isOnboardingComplete = await ResolveOnboardingCompletionAsync(
            session.UserId, storedOnboardingComplete, now, cancellationToken).ConfigureAwait(false);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SessionOperationResult(SessionOperationStatus.Succeeded,
            CreateTokens(session.UserId, session.FamilyId, nextToken, nowOffset, isOnboardingComplete));
    }

    /// <summary>Revokes a session family and records the access token as revoked, so both halves of the pair stop working.</summary>
    public async Task<bool> RevokeAsync(RevokeSessionRequest request, CancellationToken cancellationToken)
    {
        if (request is null || request.UserId == Guid.Empty || string.IsNullOrWhiteSpace(request.RefreshToken))
            return false;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var tokenHash = Hash(request.RefreshToken);
        return await dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(() => RevokeTransactionalAsync(request, tokenHash, now, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <summary>Revokes a refresh token inside one transaction.</summary>
    private async Task<bool> RevokeTransactionalAsync(
        RevokeSessionRequest request,
        string tokenHash,
        DateTime now,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var session = await dbContext.RefreshSessions.SingleOrDefaultAsync(
            item => item.TokenHash == tokenHash && item.UserId == request.UserId && item.RevokedAtUtc == null,
            cancellationToken).ConfigureAwait(false);
        if (session is not null)
            await dbContext.RefreshSessions.Where(item => item.FamilyId == session.FamilyId && item.RevokedAtUtc == null)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAtUtc, now), cancellationToken)
                .ConfigureAwait(false);
        var revokedAccessToken = !string.IsNullOrWhiteSpace(request.AccessTokenId) &&
            await dbContext.RevokedAccessTokens.AnyAsync(item => item.TokenId == request.AccessTokenId, cancellationToken)
                .ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(request.AccessTokenId) &&
            request.AccessTokenId.Length <= 128 && !revokedAccessToken &&
            request.AccessTokenExpiresAtUtc is { } expiration && expiration > timeProvider.GetUtcNow())
        {
            dbContext.RevokedAccessTokens.Add(new RevokedAccessTokenRecord
            {
                Id = Guid.CreateVersion7(),
                UserId = request.UserId,
                TokenId = request.AccessTokenId,
                ExpiresAtUtc = expiration.UtcDateTime,
                RevokedAtUtc = now
            });
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            revokedAccessToken = true;
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return session is not null || revokedAccessToken;
    }

    /// <summary>Whether an access token has been revoked; the token id is compared, never the token itself.</summary>
    public async Task<bool> IsAccessTokenRevokedAsync(string tokenId, string sessionId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(sessionId, out var familyId))
            return true;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        // One round trip for both checks (this runs on every authenticated request): the token is revoked when it is
        // on the revoked list, or when its session family has no live, unrevoked refresh row. Same conditions as before.
        return await dbContext.Database.SqlQuery<bool>(
                $"""
                SELECT (EXISTS (SELECT 1 FROM app.revoked_access_tokens AS r
                                WHERE r.token_id = {tokenId} AND r.expires_at_utc > {now}))
                    OR NOT (EXISTS (SELECT 1 FROM app.refresh_sessions AS s
                                    WHERE s.family_id = {familyId} AND s.expires_at_utc > {now} AND s.revoked_at_utc IS NULL))
                    AS "Value"
                """)
            .SingleAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Changes the password, refusing when the current one does not match.</summary>
    public async Task<PasswordChangeStatus> ChangePasswordAsync(
        Guid userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty ||
            string.IsNullOrWhiteSpace(currentPassword) ||
            string.IsNullOrWhiteSpace(newPassword) ||
            !AuthInputValidator.IsStrongPassword(newPassword) ||
            string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
            return PasswordChangeStatus.InvalidRequest;

        return await dbContext.Database.CreateExecutionStrategy()
            .ExecuteAsync(() => ChangePasswordTransactionalAsync(userId, currentPassword, newPassword, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <summary>Changes the password inside one transaction.</summary>
    private async Task<PasswordChangeStatus> ChangePasswordTransactionalAsync(
        Guid userId,
        string currentPassword,
        string newPassword,
        CancellationToken cancellationToken)
    {
        dbContext.ChangeTracker.Clear();
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var user = await dbContext.Users
            .FromSqlInterpolated($"SELECT * FROM app.users WHERE id = {userId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return PasswordChangeStatus.AccountNotFound;
        }

        if (string.IsNullOrWhiteSpace(user.PasswordHash) ||
            !passwordHasher.VerifyPassword(currentPassword, user.PasswordHash))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return PasswordChangeStatus.InvalidCurrentPassword;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        user.PasswordHash = passwordHasher.HashPassword(newPassword);
        user.CredentialType = "Password";
        user.UpdatedAt = now;
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return PasswordChangeStatus.Succeeded;
    }

    /// <summary>Whether the normalised address already has an account.</summary>
    public Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email)) return Task.FromResult(false);
        var normalized = email.Trim().ToLowerInvariant();
        return dbContext.Users.AsNoTracking().AnyAsync(u => u.NormalizedEmail == normalized, cancellationToken);
    }

    /// <summary>Whether a username is taken; the check is case-insensitive because usernames are compared that way.</summary>
    public Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(username)) return Task.FromResult(false);
        var normalized = username.Trim().ToLowerInvariant();
        return dbContext.Users.AsNoTracking().AnyAsync(u => u.Username != null && u.Username.ToLower() == normalized, cancellationToken);
    }

    /// <summary>Creates the session record and returns its tokens.</summary>
    private async Task<SessionOperationResult> CreateSessionAsync(
        Guid userId,
        Guid familyId,
        bool isOnboardingComplete,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await dbContext.RefreshSessions
            .Where(session => session.ExpiresAtUtc < now.UtcDateTime.AddDays(-ExpiredSessionRetentionDays))
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await dbContext.RevokedAccessTokens
            .Where(token => token.ExpiresAtUtc <= now.UtcDateTime)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var refreshToken = Encode(RandomNumberGenerator.GetBytes(32));
        dbContext.RefreshSessions.Add(new RefreshSessionRecord
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = Hash(refreshToken),
            CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = now.AddDays(RefreshLifetimeDays).UtcDateTime
        });
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new SessionOperationResult(
            SessionOperationStatus.Succeeded,
            CreateTokens(userId, familyId, refreshToken, now, isOnboardingComplete));
    }

    /// <summary>Issues the access and refresh tokens for a session.</summary>
    private SessionTokens CreateTokens(
        Guid userId,
        Guid familyId,
        string refreshToken,
        DateTimeOffset now,
        bool isOnboardingComplete)
    {
        var expires = now.AddMinutes(AccessLifetimeMinutes);
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "HS256", typ = "JWT" }));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = issuer,
            aud = audience,
            sub = userId.ToString("D"),
            iat = now.ToUnixTimeSeconds(),
            exp = expires.ToUnixTimeSeconds(),
            jti = Guid.CreateVersion7().ToString("D"),
            sid = familyId.ToString("D")
        }));
        var unsignedToken = $"{header}.{payload}";
        using var hmac = new HMACSHA256(accessSigningKey);
        var accessToken = $"{unsignedToken}.{Encode(hmac.ComputeHash(Encoding.ASCII.GetBytes(unsignedToken)))}";
        return new SessionTokens(userId, accessToken, refreshToken, expires, isOnboardingComplete);
    }

    /// <summary>SHA-256 hash of a token, hex encoded, stored instead of the token.</summary>
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    /// <summary>Base64url encoding without padding.</summary>
    private static string Encode(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
