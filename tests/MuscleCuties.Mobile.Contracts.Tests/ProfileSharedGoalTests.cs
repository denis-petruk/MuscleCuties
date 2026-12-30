using MuscleCuties.Core.Models.Enums.Cycle;
using MuscleCuties.Core.Models.Enums.Users;
using MuscleCuties.UI.Services.Profile;
using MuscleCuties.UI.ViewModels.Profile;
using MuscleCuties.UseCases.Features.Caching;
using MuscleCuties.UseCases.Features.Profile.NutritionSettings;
using MuscleCuties.UseCases.Features.Profile.PersonalInfo.Contracts;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay;
using MuscleCuties.UseCases.Features.Profile.UnitsDisplay.Contracts;
using Xunit;

namespace Microsoft.Maui.Storage
{
    /// <summary>The device preferences the linked view models read; nothing is stored here.</summary>
    internal sealed class Preferences
    {
        public static Preferences Default { get; } = new();
        public T Get<T>(string key, T fallback) => fallback;
        public void Set<T>(string key, T value) { }
    }
}

namespace MuscleCuties.Mobile.Contracts.Tests
{
/// <summary>Personal info and nutrition settings show the same goal and weight from separate saved copies. An old copy
/// must never be saved over what the other page changed.</summary>
public sealed class ProfileSharedGoalTests
{
    private static readonly Guid Account = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly ScreenSnapshotKey PersonalKey = new("profile-personal-info", null, null, 1);
    private static readonly ScreenSnapshotKey NutritionKey = new("profile-nutrition-settings", null, null, 1);

    private static readonly PersonalInfoProfileDto OldPersonal = new("Mia", new DateTime(1990, 1, 2), 170f, 60f,
        (int)UserGoal.Strength, (int)WeightGoalPace.Steady, 1, 28);
    private static readonly PersonalInfoProfileDto FreshPersonal = OldPersonal with
    {
        Goal = (int)UserGoal.FatLoss, WeightGoalPace = (int)WeightGoalPace.Aggressive, Weight = 65f, PregnancyStatus = 1
    };

    private static readonly NutritionSettingsProfileDto OldNutrition = new(new DateTime(1990, 1, 2), 170f, 60f,
        TrainingExperienceLevel.Beginner, 3, UserGoal.Strength, WeightGoalPace.Steady, "Vegetarian",
        NutritionGoalsDto.Empty, CyclePhase.Unknown);
    private static readonly NutritionSettingsProfileDto FreshNutrition = OldNutrition with
    {
        Goal = UserGoal.FatLoss, WeightGoalPace = WeightGoalPace.Aggressive, Weight = 65f
    };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PersonalInfo_KeepsTheOtherPagesGoal_WhicheverComesFirst(bool answerBeforeSave)
    {
        using var rig = await RigAsync();
        var useCase = new Personal();
        var page = PersonalPage(rig, useCase);
        var load = page.LoadDataCommand.ExecuteAsync(null);
        await UntilAsync(() => page.Name == "Mia");
        page.Name = "Maya";
        page.BirthDate = new DateTime(1991, 2, 3);

        Task save;
        if (answerBeforeSave)
        {
            useCase.Answer.SetResult(FreshPersonal);
            await load;
            save = page.SaveCommand.ExecuteAsync(null);
        }
        else
        {
            save = page.SaveCommand.ExecuteAsync(null);
            await Task.Delay(30);
            Assert.Null(useCase.Saved);
            useCase.Answer.SetResult(FreshPersonal);
        }
        await save;

        Assert.Equal("Maya", useCase.Saved!.Name);
        Assert.Equal(new DateTime(1991, 2, 3), useCase.Saved.BirthDate);
        Assert.Equal((int)UserGoal.FatLoss, useCase.Saved.Goal);
        Assert.Equal((int)WeightGoalPace.Aggressive, useCase.Saved.WeightGoalPace);
        Assert.Equal(65f, useCase.Saved.Weight);
        Assert.Equal(1, useCase.Saved.PregnancyStatus);
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<ProfileNutritionSettingsSnapshot>(Account, NutritionKey));
        var kept = await rig.Cache.LoadScreenSnapshotAsync<ProfilePersonalInfoSnapshot>(Account, PersonalKey);
        Assert.Equal(("Maya", (int)UserGoal.FatLoss), (kept!.Payload.Profile!.Name, kept.Payload.Profile.Goal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NutritionSettings_KeepsTheOtherPagesGoal_WhicheverComesFirst(bool answerBeforeSave)
    {
        using var rig = await RigAsync();
        var store = new Nutrition();
        var page = NutritionPage(rig, store);
        var load = page.LoadDataCommand.ExecuteAsync(null);
        await UntilAsync(() => page.IsVegetarian);
        page.WaterGoal = "3";
        page.ToggleGlutenFreeCommand.Execute(null);

        Task save;
        if (answerBeforeSave)
        {
            store.Answer.SetResult(FreshNutrition);
            await load;
            save = page.SaveCommand.ExecuteAsync(null);
        }
        else
        {
            save = page.SaveCommand.ExecuteAsync(null);
            await Task.Delay(30);
            Assert.Null(store.Saved);
            store.Answer.SetResult(FreshNutrition);
        }
        await save;

        Assert.Equal(new NutritionSettingsSelectionDto(UserGoal.FatLoss, WeightGoalPace.Aggressive,
            "Vegetarian,GlutenFree"), store.Saved);
        Assert.Equal(3f, store.SavedGoals!.WaterLiters);
        // Only the water is hers; the calories of the old goal are not sent as if she had typed them.
        Assert.Null(store.SavedGoals.Calories);
        Assert.Equal("1565", page.CaloriesGoal);
        Assert.Null(await rig.Cache.LoadScreenSnapshotAsync<ProfilePersonalInfoSnapshot>(Account, PersonalKey));
    }

    [Fact]
    public async Task NutritionSettings_HerOwnGoalWins_AndItsTargetsUseTheFreshWeight()
    {
        using var rig = await RigAsync();
        var store = new Nutrition();
        var page = NutritionPage(rig, store);
        var load = page.LoadDataCommand.ExecuteAsync(null);
        await UntilAsync(() => page.IsVegetarian);
        page.Goal = UserGoal.MuscleTone;
        Assert.Equal("2060", page.CaloriesGoal);

        store.Answer.SetResult(FreshNutrition);
        await load;

        Assert.Equal(UserGoal.MuscleTone, page.Goal);
        Assert.Equal("2065", page.CaloriesGoal);
        Assert.True(page.HasUnsavedChanges);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothPages_ReadTheServerBeforeSaving_WhenTheFirstReadFailed(bool secondReadWorks)
    {
        using var rig = await RigAsync();
        var personal = new Personal { FailuresLeft = secondReadWorks ? 1 : 2 };
        personal.Answer.SetResult(FreshPersonal);
        var personalPage = PersonalPage(rig, personal);
        await personalPage.LoadDataCommand.ExecuteAsync(null);
        personalPage.Name = "Maya";
        await personalPage.SaveCommand.ExecuteAsync(null);

        Assert.Equal(secondReadWorks ? (int)UserGoal.FatLoss : null, personal.Saved?.Goal);
        Assert.Equal(!secondReadWorks, personalPage.IsStatusError);
        Assert.Equal("Maya", personalPage.Name);

        await rig.SaveAsync(Account, NutritionKey, new ProfileNutritionSettingsSnapshot(OldNutrition));
        var nutrition = new Nutrition { FailuresLeft = secondReadWorks ? 1 : 2 };
        nutrition.Answer.SetResult(FreshNutrition);
        var nutritionPage = NutritionPage(rig, nutrition);
        await nutritionPage.LoadDataCommand.ExecuteAsync(null);
        nutritionPage.WaterGoal = "3";
        await nutritionPage.SaveCommand.ExecuteAsync(null);

        Assert.Equal(secondReadWorks ? UserGoal.FatLoss : null, nutrition.Saved?.Goal);
        Assert.Equal(!secondReadWorks, nutritionPage.IsStatusError);
        Assert.Equal("3", nutritionPage.WaterGoal);
    }

    [Fact]
    public async Task NutritionSettings_NextOpenOffline_ShowsWhatWasSaved()
    {
        using var rig = await RigAsync();
        var store = new Nutrition();
        store.Answer.SetResult(OldNutrition);
        var page = NutritionPage(rig, store);
        await page.LoadDataCommand.ExecuteAsync(null);
        page.Goal = UserGoal.FatLoss;
        page.WaterGoal = "3";
        await page.SaveCommand.ExecuteAsync(null);

        var next = NutritionPage(rig, new Nutrition { FailuresLeft = 9 });
        await next.LoadDataCommand.ExecuteAsync(null);

        Assert.Equal(UserGoal.FatLoss, next.Goal);
        Assert.Equal("3", next.WaterGoal);
        Assert.Equal("1560", next.CaloriesGoal);
    }

    [Theory]
    [InlineData("App.xaml.cs", "MUSCLECUTIES_INITIAL_ROUTE")]
    [InlineData("Pages/Workout/WorkoutSessionPage.xaml.cs", "MUSCLECUTIES_PREVIEW_SESSION_SUMMARY")]
    public void PreviewVariables_AreReadInDebugBuildsOnly(string file, string variable)
    {
        var source = File.ReadAllText(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src",
            "MuscleCuties.UI", file));
        var before = source[..source.IndexOf(variable, StringComparison.Ordinal)];

        Assert.True(before.LastIndexOf("#if DEBUG", StringComparison.Ordinal) >
                    before.LastIndexOf("#endif", StringComparison.Ordinal));
    }

    private static string ThisFile([System.Runtime.CompilerServices.CallerFilePath] string path = "") => path;

    /// <summary>A phone that holds an old copy of both pages.</summary>
    private static async Task<CacheRig> RigAsync()
    {
        var rig = new CacheRig();
        await rig.Cache.ActivateAccountAsync(Account);
        await rig.SaveAsync(Account, PersonalKey, new ProfilePersonalInfoSnapshot("me@example.test", OldPersonal, true, true));
        await rig.SaveAsync(Account, NutritionKey, new ProfileNutritionSettingsSnapshot(OldNutrition));
        return rig;
    }

    private static ProfilePersonalInfoViewModel PersonalPage(CacheRig rig, Personal useCase) =>
        new(useCase, new NoRefresh(), new NoUnits(), () => Task.CompletedTask, snapshotCache: rig.Cache,
            timeProvider: rig.Clock, accountIdProvider: _ => Task.FromResult<Guid?>(Account));

    private static ProfileNutritionSettingsViewModel NutritionPage(CacheRig rig, Nutrition store) =>
        new(new ProfileNutritionSettingsUseCase(store), new NoRefresh(), () => Task.CompletedTask,
            () => Task.CompletedTask, snapshotCache: rig.Cache, timeProvider: rig.Clock,
            accountIdProvider: _ => Task.FromResult<Guid?>(Account));

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300 && !condition(); attempt++)
            await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class Personal : IProfilePersonalInfoUseCase
    {
        public TaskCompletionSource<PersonalInfoProfileDto> Answer { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int FailuresLeft { get; set; }
        public SavePersonalInfoRequest? Saved { get; private set; }

        public async Task<LoadPersonalInfoResult> LoadAsync(CancellationToken cancellationToken = default) =>
            FailuresLeft-- > 0
                ? throw new HttpRequestException("offline")
                : new LoadPersonalInfoResult("me@example.test", await Answer.Task);

        public Task<SavePersonalInfoResult> SaveAsync(SavePersonalInfoRequest request,
            CancellationToken cancellationToken = default)
        {
            Saved = request;
            return Task.FromResult(new SavePersonalInfoResult(PersonalInfoSaveError.None));
        }

        public Task<ChangeAccountPasswordResult> ChangePasswordAsync(ChangeAccountPasswordRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>Calories are 1500 for fat loss and 2000 otherwise, plus the weight.</summary>
    private sealed class Nutrition : IProfileNutritionSettingsStore
    {
        public TaskCompletionSource<NutritionSettingsProfileDto> Answer { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int FailuresLeft { get; set; }
        public NutritionSettingsSelectionDto? Saved { get; private set; }
        public NutritionGoalsDto? SavedGoals { get; private set; }

        public async Task<NutritionSettingsProfileDto?> LoadAsync(CancellationToken cancellationToken) =>
            FailuresLeft-- > 0 ? throw new HttpRequestException("offline") : await Answer.Task;

        public NutritionGoalsDto CalculateGoals(NutritionSettingsProfileDto profile,
            NutritionSettingsSelectionDto selection) => NutritionGoalsDto.Empty with
        {
            Calories = (selection.Goal == UserGoal.FatLoss ? 1500f : 2000f) + profile.Weight,
            Protein = 100f, Carbs = 200f, Fats = 60f, WaterLiters = 2f
        };

        public Task<bool> SaveAsync(NutritionSettingsSelectionDto selection, NutritionGoalsDto? goalOverrides,
            CancellationToken cancellationToken)
        {
            Saved = selection;
            SavedGoals = goalOverrides;
            return Task.FromResult(true);
        }
    }

    private sealed class NoRefresh : IProfileRefreshNotifier
    {
        public void InvalidateAll() { }
        public void InvalidateWorkoutAndDashboard() { }
        public void InvalidateDashboard() { }
    }

    private sealed class NoUnits : IProfileUnitsUseCase
    {
        public Task<LoadProfileUnitsResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new LoadProfileUnitsResult(null, ProfileUnitsError.None));

        public Task<SaveProfileUnitsResult> SaveAsync(SaveProfileUnitsRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
}
