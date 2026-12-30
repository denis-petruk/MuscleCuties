using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MuscleCuties.Contracts.Account;
using MuscleCuties.Contracts.Onboarding;
using MuscleCuties.Core.Domain.Onboarding;
using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Quiz;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.Core.Models.Enums.Workout;
using MuscleCuties.Infrastructure.PostgreSql.Account.Registration;
using MuscleCuties.Infrastructure.PostgreSql.Models.App;
using MuscleCuties.Infrastructure.PostgreSql.Persistence;
using MuscleCuties.Infrastructure.PostgreSql.Profile.ServerProfile;
using MuscleCuties.UseCases.Features.Account.Registration.Contracts;
using MuscleCuties.UseCases.Features.Onboarding.ProfileSetup;
using MuscleCuties.UseCases.Features.Onboarding.Quiz;
using Npgsql;
using MuscleCuties.Infrastructure.PostgreSql.Account.EmailChallenge;
using MuscleCuties.UseCases.Features.Account.EmailChallenge;
using RegistrationWorkoutType = MuscleCuties.Contracts.Account.WorkoutType;

namespace MuscleCuties.Registration.Integration.Tests;

public sealed class RegistrationPersistenceTests
{
    private const string ConnectionVariable = "MC_REGISTRATION_WRITE_TEST_POSTGRES";
    private const string LocalHost = "127.0.0.1";
    private const string SyntheticDatabasePrefix = "mc_";
    private const string RegistrationPurpose = "Registration";
    private const string SyntheticHash = "synthetic-test-hash";
    private const string SyntheticMac = "synthetic-test-mac";
    private const string SyntheticKeyId = "synthetic-test-key";
    private const int RegistrationChallengePurpose = 1;
    private const int FullGymAnswerValue = 1;
    private const int BodyweightAnswerValue = 3;
    private const int TestAgeYears = 30;
    private const int ReceiptLifetimeHours = 1;
    private const int UsernameNonceCharacters = 12;
    private const int TestCycleDays = 28;
    private const float TestHeightCm = 170f;
    private const float TestWeightKg = 70f;
    private static readonly DayOfWeek[] TestAvailableWeekdays =
        [DayOfWeek.Monday, DayOfWeek.Wednesday, DayOfWeek.Friday];

    [PostgresFact]
    public async Task SameEmailCanVerifyAgainRightAfterAnUnfinishedRegistration()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        Xunit.Assert.Equal(LocalHost, connection.Host);
        Xunit.Assert.StartsWith(SyntheticDatabasePrefix, connection.Database, StringComparison.Ordinal);
        await using var database = new PostgresDbContext(
            new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options);
        var mail = new CapturedCodes();
        var challenges = new PostgresEmailChallengeUseCase(database, mail, mail, TimeProvider.System,
            new Dictionary<string, string> { ["test"] = new string('k', 32) }, "test");
        var email = $"again-{Guid.NewGuid():N}@example.invalid";
        var consent = new RegistrationPrivacyConsent(PrivacyNotice.CurrentVersion, true, DateTimeOffset.UtcNow);
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var started = await challenges.StartAsync(
                    new StartEmailChallengeRequest(email, RegistrationChallengePurpose, consent), CancellationToken.None);
                Xunit.Assert.Equal(EmailChallengeStatus.Succeeded, started.Status);
                var verified = await challenges.VerifyAsync(new VerifyEmailChallengeRequest(started.ChallengeId!, email,
                    mail.Code, RegistrationChallengePurpose), CancellationToken.None);
                Xunit.Assert.Equal(EmailChallengeStatus.Succeeded, verified.Status);
                Xunit.Assert.InRange(verified.ReceiptExpiresInSeconds, 86_399, 86_400);
            }
        }
        finally
        {
            await database.EmailChallengeSessions.Where(item => item.NormalizedEmail == email).ExecuteDeleteAsync();
        }
    }

    private sealed class CapturedCodes : IEmailChallengeDelivery, IEmailReceiptTokenIssuer
    {
        public string Code { get; private set; } = string.Empty;

        public Task<bool> SendAsync(string normalizedEmail, string code, int purpose, CancellationToken cancellationToken)
        {
            Code = code;
            return Task.FromResult(true);
        }

        public string Issue(string normalizedEmail, int purpose, string challengeId, string receiptId,
            DateTimeOffset expiresAtUtc) => receiptId;
    }

    [PostgresTheory]
    [Xunit.InlineData(FullGymAnswerValue)]
    [Xunit.InlineData(BodyweightAnswerValue)]
    public async Task NewAccountCompletesWithoutGeneratingAnUnconfirmedPlan(int equipmentAnswer)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        Xunit.Assert.False(string.IsNullOrWhiteSpace(connectionString),
            $"Set {ConnectionVariable} to a disposable local PostgreSQL test database.");
        var connection = new NpgsqlConnectionStringBuilder(connectionString);
        Xunit.Assert.Equal(LocalHost, connection.Host);
        Xunit.Assert.StartsWith(SyntheticDatabasePrefix, connection.Database, StringComparison.Ordinal);

        var options = new DbContextOptionsBuilder<PostgresDbContext>().UseNpgsql(connectionString).Options;
        await using var database = new PostgresDbContext(options);
        var store = new PostgresCompleteAccountRegistrationStore(database, TimeProvider.System);
        var now = DateTimeOffset.UtcNow;
        var nonce = Guid.NewGuid().ToString("N");
        var email = $"registration-{nonce}@example.invalid";
        var username = $"registration_{nonce[..UsernameNonceCharacters]}";
        var receiptId = Guid.NewGuid().ToString("N");
        var challengeId = Guid.NewGuid();
        var consent = new RegistrationPrivacyConsent(PrivacyNotice.CurrentVersion, true, now);
        var consentlessChallengeId = Guid.NewGuid();
        var consentlessReceiptId = Guid.NewGuid().ToString("N");
        Guid? userId = null;

        database.EmailChallengeSessions.Add(new EmailChallengeSessionRecord
        {
            Id = challengeId,
            NormalizedEmail = email,
            Purpose = RegistrationChallengePurpose,
            HmacKeyId = SyntheticKeyId,
            CodeMac = SyntheticMac,
            CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = now.AddHours(ReceiptLifetimeHours).UtcDateTime,
            ResendAvailableAtUtc = now.UtcDateTime,
            ReceiptId = receiptId,
            PrivacyNoticeVersion = consent.NoticeVersion,
            PrivacyNoticeAcceptedAtUtc = consent.AcceptedAtUtc.UtcDateTime
        });
        // A challenge that carries no recorded acceptance, to prove the store reads the record rather than a caller.
        database.EmailChallengeSessions.Add(new EmailChallengeSessionRecord
        {
            Id = consentlessChallengeId,
            NormalizedEmail = email,
            Purpose = RegistrationChallengePurpose,
            HmacKeyId = SyntheticKeyId,
            CodeMac = SyntheticMac,
            CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = now.AddHours(ReceiptLifetimeHours).UtcDateTime,
            ResendAvailableAtUtc = now.UtcDateTime,
            ReceiptId = consentlessReceiptId
        });
        await database.SaveChangesAsync();

        try
        {
            Xunit.Assert.Null(await store.GetPendingPrivacyConsentAsync(
                receiptId, challengeId.ToString(), "different@example.invalid", CancellationToken.None));
            Xunit.Assert.Null(await store.GetPendingPrivacyConsentAsync(
                "different-receipt", challengeId.ToString(), email, CancellationToken.None));
            var quiz = await store.LoadQuizQuestionsAsync(CancellationToken.None);
            Xunit.Assert.Contains(quiz, question => question.QuestionType == QuizQuestionType.SessionDuration);
            var selections = quiz.SelectMany(question => question.QuestionType == QuizQuestionType.AvailableWeekdays
                ? question.Answers.Where(answer => TestAvailableWeekdays.Any(day => answer.MappedValue == (int)day))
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
                        answer.MappedValue == equipmentAnswer).Id,
                    _ => question.Answers.First().Id
                })]).ToArray();
            var request = new CompleteAccountRegistrationRequest(
                email,
                username,
                "synthetic-only-password",
                "synthetic-only-receipt-token",
                challengeId.ToString(),
                new ProfileSetupDraft("Synthetic Registration", now.UtcDateTime.AddYears(-TestAgeYears),
                    TestHeightCm, TestWeightKg, string.Empty, TestCycleDays,
                    [(int)WorkoutActivityType.HighVolumeStrength], true),
                selections);

            var consentless = await store.CreateAccountAsync(
                request with { EmailChallengeId = consentlessChallengeId.ToString() },
                email, username, SyntheticHash, consentlessReceiptId, now.AddHours(ReceiptLifetimeHours),
                CancellationToken.None);
            Xunit.Assert.Equal(CompleteAccountRegistrationStatus.PrivacyConsentRequired, consentless.Status);
            Xunit.Assert.Equal(PrivacyNotice.ConsentRequiredMessage, consentless.ErrorMessage);
            Xunit.Assert.False(await database.Users.AsNoTracking().AnyAsync(item => item.Email == email));

            var weekdayQuestion = quiz.Single(question => question.QuestionType == QuizQuestionType.AvailableWeekdays);
            var missingWeekdays = await store.CreateAccountAsync(
                request with { QuizResponses = selections.Where(row => row.QuestionId != weekdayQuestion.Id).ToArray() },
                email, username, SyntheticHash, receiptId, now.AddHours(ReceiptLifetimeHours), CancellationToken.None);
            Xunit.Assert.Equal(CompleteAccountRegistrationStatus.InvalidQuiz, missingWeekdays.Status);
            Xunit.Assert.False(await database.Users.AsNoTracking().AnyAsync(item => item.Email == email));

            // Fail after the first account write, before the transaction can complete.
            var failingOptions = new DbContextOptionsBuilder<PostgresDbContext>()
                .UseNpgsql(connectionString).AddInterceptors(new FailSecondSave()).Options;
            await using (var failingDatabase = new PostgresDbContext(failingOptions))
            {
                var failingStore = new PostgresCompleteAccountRegistrationStore(failingDatabase, TimeProvider.System);
                await Xunit.Assert.ThrowsAsync<InvalidOperationException>(() => failingStore.CreateAccountAsync(
                    request, email, username, SyntheticHash, receiptId, now.AddHours(ReceiptLifetimeHours),
                    CancellationToken.None));
            }

            var result = await store.CreateAccountAsync(request, email, username, SyntheticHash,
                receiptId, now.AddHours(ReceiptLifetimeHours), CancellationToken.None);
            userId = result.UserId;
            Xunit.Assert.Equal(CompleteAccountRegistrationStatus.Created, result.Status);
            Xunit.Assert.NotNull(userId);
            await SyntheticTenantSession.SetAsync(database, userId.Value);

            Xunit.Assert.True(await database.UserProfiles.AsNoTracking().Where(row => row.UserId == userId)
                .Select(row => row.WorkoutWeekdaysAnswered).SingleAsync());
            var savedUser = await database.Users.AsNoTracking().SingleAsync(item => item.Id == userId);
            Xunit.Assert.Equal(consent.NoticeVersion, savedUser.PrivacyNoticeVersion);
            Xunit.Assert.NotNull(savedUser.PrivacyNoticeAcceptedAtUtc);
            Xunit.Assert.True(Math.Abs((savedUser.PrivacyNoticeAcceptedAtUtc.Value - consent.AcceptedAtUtc.UtcDateTime).TotalMilliseconds) < 1);

            Xunit.Assert.False(await database.WorkoutPlans.AsNoTracking()
                .AnyAsync(item => item.UserId == userId));
            Xunit.Assert.False(await database.WorkoutDays.AsNoTracking()
                .AnyAsync(item => item.UserId == userId));
            await VerifyExistingProfileOnboardingAsync(database, store, request, weekdayQuestion.Id);
        }
        finally
        {
            if (userId is not null)
                await database.Users.Where(item => item.Id == userId).ExecuteDeleteAsync();
            await database.EmailChallenges.Where(item => item.Id == receiptId).ExecuteDeleteAsync();
            await database.EmailChallengeSessions.Where(item => item.Id == challengeId).ExecuteDeleteAsync();
            await database.EmailChallengeSessions.Where(item => item.Id == consentlessChallengeId)
                .ExecuteDeleteAsync();
        }
    }

    private static async Task VerifyExistingProfileOnboardingAsync(PostgresDbContext database,
        PostgresCompleteAccountRegistrationStore store, CompleteAccountRegistrationRequest registration, int weekdayQuestionId)
    {
        var id = Guid.NewGuid();
        await SyntheticTenantSession.SetAsync(database, id);
        database.Users.Add(new UserRecord
        {
            Id = id, Email = $"onboarding-{id:N}@example.invalid", CredentialType = "Password",
            PasswordHash = SyntheticHash, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        await database.SaveChangesAsync();
        try
        {
            var profileStore = new PostgresProfileDataStore(database, TimeProvider.System);
            Xunit.Assert.NotNull(await profileStore.LoadAsync(id, default));
            var request = new CompleteAccountOnboardingRequest(registration.Profile, registration.QuizResponses);
            var invalid = await store.CompleteOnboardingAsync(id, request with
            {
                QuizResponses = request.QuizResponses.Where(row => row.QuestionId != weekdayQuestionId).ToArray()
            }, default);
            Xunit.Assert.Equal(CompleteAccountOnboardingStatus.InvalidQuiz, invalid.Status);
            var initial = await database.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == id);
            Xunit.Assert.False(initial.WorkoutWeekdaysAnswered);
            Xunit.Assert.Equal("[]", initial.AvailableWorkoutWeekdaysJson);
            var completed = await store.CompleteOnboardingAsync(id, request, default);
            Xunit.Assert.Equal(CompleteAccountOnboardingStatus.Completed, completed.Status);
            var saved = await database.UserProfiles.AsNoTracking().SingleAsync(row => row.UserId == id);
            Xunit.Assert.True(saved.WorkoutWeekdaysAnswered);
            Xunit.Assert.Contains("Monday", saved.AvailableWorkoutWeekdaysJson);
            Xunit.Assert.True(saved.ConcurrencyVersion > initial.ConcurrencyVersion);
        }
        finally
        {
            await database.Users.Where(row => row.Id == id).ExecuteDeleteAsync();
        }
    }

    private sealed class FailSecondSave : SaveChangesInterceptor
    {
        private int _saves;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (++_saves == 2)
                throw new InvalidOperationException("Synthetic persistence failure");
            return ValueTask.FromResult(result);
        }
    }
}
