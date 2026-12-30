using MuscleCuties.Core.Domain.Profile;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.Feedback;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

public sealed class ProfileSettingsScreensTests
{
    [Fact]
    public async Task Units_are_chosen_one_by_one_and_survive_save_and_reload()
    {
        var store = new UnitsStore(Stored("kg", "cm", "km"));
        var vm = await LoadUnitsAsync(store);

        vm.SelectWeightUnitCommand.Execute("imperial");

        Assert.True(vm.HasUnsavedChanges);
        await vm.SaveCommand.ExecuteAsync(null);
        var reloaded = await LoadUnitsAsync(store);
        Assert.False(reloaded.IsWeightMetric);
        Assert.True(reloaded.IsDistanceMetric);
        Assert.True(reloaded.IsHeightMetric);
        Assert.Equal($"{44.1.ToString("0.0", CultureInfo.CurrentCulture)} lb · 5 km", reloaded.LiveExampleText);
    }

    [Fact]
    public async Task Registered_pound_spelling_reads_as_pounds_and_saves_in_the_accepted_form()
    {
        var store = new UnitsStore(Stored("lbs", "in", "mi"));
        var vm = await LoadUnitsAsync(store);

        Assert.False(vm.IsWeightMetric);
        Assert.False(vm.HasUnsavedChanges);
        vm.SelectDistanceUnitCommand.Execute("metric");
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("lb", store.Units.BodyWeightUnit);
        Assert.Equal("km", store.Units.DistanceUnit);
        Assert.Equal("in", store.Units.HeightUnit);
    }

    [Fact]
    public async Task A_stored_stone_choice_is_kept_until_weight_is_chosen_again()
    {
        var store = new UnitsStore(Stored("stone", "cm", "km"));
        var vm = await LoadUnitsAsync(store);

        vm.SelectHeightUnitCommand.Execute("imperial");
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal("stone", store.Units.BodyWeightUnit);
        Assert.Equal("in", store.Units.HeightUnit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Feedback_carries_the_app_version_only_when_chosen(bool include)
    {
        var composer = new Composer();
        var vm = Feedback(composer);
        vm.FeedbackText = "Swap one exercise";
        vm.IncludeAppVersion = include;

        Assert.Equal(include, vm.AppVersionPreviewText.Contains("9.8.7", StringComparison.Ordinal));
        await vm.CopyFeedbackCommand.ExecuteAsync(null);
        Assert.Equal(include, Clipboard.Default.Text.Contains("9.8.7", StringComparison.Ordinal));
        await vm.SendFeedbackCommand.ExecuteAsync(null);

        Assert.Equal(include, composer.Body.Contains("App version: 9.8.7", StringComparison.Ordinal));
        Assert.Equal(include, composer.Body.Contains("9.8.7", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("idea", "Idea")]
    [InlineData("issue", "Issue")]
    [InlineData("other", "Other")]
    public async Task Feedback_topic_choice_reaches_the_email_draft(string choice, string sent)
    {
        var composer = new Composer();
        var vm = Feedback(composer);
        vm.SelectTopicCommand.Execute(choice);
        vm.FeedbackText = "Note";

        await vm.SendFeedbackCommand.ExecuteAsync(null);

        Assert.Equal($"MuscleCuties beta feedback - {sent}", composer.Subject);
    }

    private static ProfileFeedbackViewModel Feedback(Composer composer) =>
        new(new ProfileFeedbackUseCase(composer), () => Task.CompletedTask, "9.8.7");

    private sealed class Composer : IProfileFeedbackComposer
    {
        public string Subject { get; private set; } = string.Empty;
        public string Body { get; private set; } = string.Empty;

        public Task OpenDraftAsync(string subject, string body, ProfileFeedbackAttachmentDto? attachment,
            CancellationToken cancellationToken)
        {
            Subject = subject;
            Body = body;
            return Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData("kg", "cm")]
    [InlineData("lb", "in")]
    public async Task Saving_personal_details_unchanged_keeps_every_stored_value(string weight, string height)
    {
        var account = new Account();
        var vm = await LoadPersonalAsync(account, Stored(weight, height, "km"));

        Assert.False(vm.HasUnsavedChanges);
        await vm.SaveCommand.ExecuteAsync(null);

        var stored = account.Profile;
        Assert.Equal(new SavePersonalInfoRequest("maya@example.invalid", stored.Name, stored.DateOfBirth,
            stored.Height, stored.Weight, stored.Goal, stored.WeightGoalPace, stored.TrainingExperienceLevel,
            stored.CycleLength, stored.PregnancyStatus, stored.ContraceptionStatus), account.Saved);
    }

    [Fact]
    public async Task Change_password_opens_its_section_and_still_changes_the_password()
    {
        var account = new Account();
        var vm = await LoadPersonalAsync(account, Stored("kg", "cm", "km"));
        Assert.False(vm.IsPasswordSectionOpen);

        vm.OpenPasswordSectionCommand.Execute(null);
        vm.CurrentPassword = "Old-Passw0rd!";
        vm.NewPassword = vm.ConfirmNewPassword = "New-Passw0rd!";
        await vm.ChangePasswordCommand.ExecuteAsync(null);

        Assert.True(vm.IsPasswordSectionOpen);
        Assert.Equal("New-Passw0rd!", account.PasswordChange?.NewPassword);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Privacy_settings_link_asks_before_dropping_edits(bool discard, int opened)
    {
        var count = 0;
        var vm = await LoadPersonalAsync(new Account(), Stored("kg", "cm", "km"), () => { count++; return Task.CompletedTask; });
        vm.Name = "Changed";
        ProfileDiscardPrompt.Discard = discard;

        try
        {
            await vm.OpenPrivacyCommand.ExecuteAsync(null);
        }
        finally
        {
            ProfileDiscardPrompt.Discard = true;
        }

        Assert.Equal(opened, count);
    }

    private static async Task<ProfilePersonalInfoViewModel> LoadPersonalAsync(Account account, DisplayUnits units,
        Func<Task>? openPrivacy = null)
    {
        var vm = new ProfilePersonalInfoViewModel(account, new NoRefresh(),
            new ProfileUnitsUseCase(new UnitsStore(units)), () => Task.CompletedTask, navigatePrivacyAsync: openPrivacy);
        await vm.LoadDataCommand.ExecuteAsync(null);
        return vm;
    }

    private sealed class Account : IProfilePersonalInfoUseCase
    {
        public PersonalInfoProfileDto Profile { get; } =
            new("Maya", new DateTime(1995, 3, 4), 165f, 61.3f, (int)MuscleCuties.Core.Models.Enums.Users.UserGoal.FatLoss, 2, 2, 31, 1, 3);
        public SavePersonalInfoRequest? Saved { get; private set; }
        public ChangeAccountPasswordRequest? PasswordChange { get; private set; }

        public Task<LoadPersonalInfoResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LoadPersonalInfoResult("maya@example.invalid", Profile));

        public Task<SavePersonalInfoResult> SaveAsync(SavePersonalInfoRequest request,
            CancellationToken cancellationToken = default)
        {
            Saved = request;
            return Task.FromResult(new SavePersonalInfoResult(PersonalInfoSaveError.None));
        }

        public Task<ChangeAccountPasswordResult> ChangePasswordAsync(ChangeAccountPasswordRequest request,
            CancellationToken cancellationToken = default)
        {
            PasswordChange = request;
            return Task.FromResult(new ChangeAccountPasswordResult(true, "Saved"));
        }
    }

    private sealed class NoRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private static DisplayUnits Stored(string weight, string height, string distance) =>
        new(weight == "kg", weight, "g", height, distance, "kcal");

    private static async Task<ProfileUnitsDisplayViewModel> LoadUnitsAsync(UnitsStore store)
    {
        var vm = new ProfileUnitsDisplayViewModel(new ProfileUnitsUseCase(store), () => Task.CompletedTask);
        await vm.LoadDataCommand.ExecuteAsync(null);
        return vm;
    }

    private sealed class UnitsStore(DisplayUnits units) : IProfileUnitsStore
    {
        public DisplayUnits Units { get; private set; } = units;

        public Task<DisplayUnits?> LoadCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<DisplayUnits?>(Units);

        public Task<bool> SaveCurrentWithSnapshotAsync(DisplayUnits settings, string snapshotReason,
            CancellationToken cancellationToken = default)
        {
            // The server refuses unit codes it does not know.
            if (!settings.IsSupported)
                return Task.FromResult(false);
            Units = settings;
            return Task.FromResult(true);
        }
    }
}
