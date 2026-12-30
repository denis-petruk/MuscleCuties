using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>Guards the container wiring of screen snapshots. A stale copy of MauiProgram once dropped these
/// registrations silently, so each screen that keeps a snapshot must still receive it from the container.</summary>
public sealed class MauiProgramSnapshotWiringTests
{
    private const string CacheArgument = "snapshotCache: sp.GetRequiredService<ILocalCacheService>()";

    [Theory]
    [InlineData("new CachedScreen<MuscleCuties.UI.Models.UI.Cycle.CycleTabSnapshot>(")]
    [InlineData("new CachedScreen<MuscleCuties.UseCases.Features.Workout.Overview.Contracts.WorkoutOverviewResponse>(")]
    public void TabSnapshotIsRegisteredInTheContainer(string registration)
    {
        Assert.Contains(registration, ReadMauiProgram(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DashboardViewModel")]
    [InlineData("NutritionViewModel")]
    [InlineData("FoodLogViewModel")]
    [InlineData("ProfileUnitsDisplayViewModel")]
    [InlineData("ProfileViewModel")]
    public void ViewModelReceivesItsCacheFromTheContainer(string viewModel)
    {
        var source = ReadMauiProgram();
        var start = source.IndexOf($"<{viewModel}>(sp =>", StringComparison.Ordinal);
        Assert.True(start >= 0, $"{viewModel} has no registration in MauiProgram.cs.");
        var end = source.IndexOf("services.Add", start + 1, StringComparison.Ordinal);
        var block = end > start ? source.Substring(start, end - start) : source[start..];
        Assert.Contains(CacheArgument, block, StringComparison.Ordinal);
    }

    [Fact]
    public void TheWarmUpIsWiredForEveryTabAndProfileSubPageButNotThePhotoVault()
    {
        var source = ReadMauiProgram();
        Assert.Contains("new SessionPrefetch(", source, StringComparison.Ordinal);
        foreach (var key in new[]
                 {
                     "workout-history", "profile-nutrition-settings", "profile-personal-info",
                     "profile-workout-preferences", "profile-units"
                 })
            Assert.Contains($"\"{key}\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\"photo-vault\"", source, StringComparison.Ordinal);

        var app = ReadSource("App.xaml.cs");
        Assert.Contains(".CancelPreload()", app, StringComparison.Ordinal);
        Assert.Contains("PrefetchQuizAsync()", app, StringComparison.Ordinal);
        Assert.Contains("ScreenPrefetcher(maximumConcurrency: 2)",
            ReadSource("Composition", "TransportCompositionExtensions.cs"), StringComparison.Ordinal);
    }

    /// <summary>Clearing the account after the hold once blanked the dashboard that had just been loaded.</summary>
    [Fact]
    public void TodayIsClearedBeforeItsContentIsLoadedAndNeverAfter()
    {
        var app = ReadSource("App.xaml.cs");
        var open = app.IndexOf(" OpenDashboardAsync()\n", StringComparison.Ordinal);
        Assert.True(open >= 0);
        var reset = app.IndexOf("ResetAdaptivePhaseForAccountChange();", open, StringComparison.Ordinal);
        var hold = app.IndexOf(".HoldForFirstContentAsync(", open, StringComparison.Ordinal);
        var root = app.IndexOf("ActivateRootAsync(nameof(DashboardPage))", open, StringComparison.Ordinal);
        Assert.True(open < reset && reset < hold && hold < root);

        Assert.Contains("if (route != nameof(DashboardPage))\n            ResetAdaptivePhaseForAccountChange();", app,
            StringComparison.Ordinal);
        Assert.Equal(1, app.Split("ActivateRootAsync(nameof(DashboardPage))").Length - 1);
        Assert.DoesNotContain("ActivateRootAsync(nameof(DashboardPage))", ReadMauiProgram(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheFirstEntryMarkIsSetAtSignUpAndWithdrawnAtSignOut()
    {
        var program = ReadMauiProgram();
        Assert.Contains("firstEntryOffer: sp.GetRequiredService<FirstEntryOffer>()", program, StringComparison.Ordinal);
        Assert.Contains("GetRequiredService<FirstEntryOffer>().Arm()", program, StringComparison.Ordinal);
        Assert.Contains("GetRequiredService<FirstEntryOffer>().Disarm()", ReadSource("App.xaml.cs"), StringComparison.Ordinal);
        Assert.Contains("<RefreshView Grid.Row=\"2\"\n                     IsVisible=\"{Binding ShowTodayBody}\"",
            ReadSource("Pages", "Dashboard", "DashboardPage.xaml"), StringComparison.Ordinal);
        Assert.Contains("DismissFirstEntryCommand.Execute(null)",
            ReadSource("Pages", "Dashboard", "DashboardPage.xaml.cs"), StringComparison.Ordinal);
    }

    /// <summary>The native launch screen, the startup page and Today share one canvas and one logo position.</summary>
    [Fact]
    public void TodayTrainAndNutritionOpenAtTheirTop()
    {
        var today = ReadSource("Pages", "Dashboard", "DashboardPage.xaml.cs");
        Assert.Contains("FirstShowScroll.HoldTop(TodayScroll)", today);
        Assert.Contains("if (_viewModel.ShowFirstEntry)\n            _hasOpenedAtTop = false;", today.ReplaceLineEndings("\n"));
        Assert.Contains("FirstShowScroll.HoldTop(WorkoutAgendaList)", ReadSource("Pages", "Workout", "WorkoutPage.xaml.cs"));
        Assert.Contains("FirstShowScroll.HoldTop(NutritionScroll)", ReadSource("Pages", "Nutrition", "NutritionPage.xaml.cs"));
    }

    [Fact]
    public void TheLaunchScreenHandsOverWithoutAVisibleChange()
    {
        var colors = ReadSource("Assets.xcassets", "LaunchCanvas.colorset", "Contents.json");
        var hex = System.Text.RegularExpressions.Regex.Matches(colors, "\"(blue|green|red)\": \"0x([0-9A-F]{2})\"");
        string Color(int start) => "#" + hex[start + 2].Groups[2].Value + hex[start + 1].Groups[2].Value + hex[start].Groups[2].Value;
        var tokens = ReadSource("Resources", "Styles", "AppThemeResources.cs");
        Assert.Contains($"CreateTokens(AdaptiveAppearance.Day, \"{Color(0)}\"", tokens, StringComparison.Ordinal);
        Assert.Contains($"CreateTokens(AdaptiveAppearance.Dusk, \"{Color(3)}\"", tokens, StringComparison.Ordinal);

        var page = ReadSource("Pages", "Startup", "AppStartupPage.xaml");
        Assert.Contains("x:Name=\"StartupCanvas\" SafeAreaEdges=\"None\"", page, StringComparison.Ordinal);
        Assert.Contains("GetAdaptiveTokens", ReadSource("Pages", "Startup", "AppStartupPage.xaml.cs"), StringComparison.Ordinal);
    }

    /// <summary>No page brings back a full-page cover: its own layout is the loading state.</summary>
    [Theory]
    [InlineData("Controls/Shared/PageLoadingOverlay.xaml")]
    [InlineData("Pages/Dashboard/DashboardPage.xaml")]
    [InlineData("Pages/Cycle/CyclePage.xaml")]
    [InlineData("Pages/Workout/WorkoutPage.xaml")]
    [InlineData("Pages/Workout/WorkoutHistoryPage.xaml")]
    [InlineData("Pages/Nutrition/NutritionPage.xaml")]
    [InlineData("Pages/Nutrition/FoodLogPage.xaml")]
    [InlineData("Pages/Profile/ProfilePage.xaml")]
    [InlineData("Pages/Onboarding/QuizPage.xaml")]
    public void NoPageShowsASpinnerForItsFirstLoad(string relative)
    {
        var xaml = ReadSource(relative.Split('/'));
        foreach (var state in new[] { "IsPageLoading", "IsInitialLoadPending", "IsLoadingVisible" })
            Assert.DoesNotContain($"IsRunning=\"{{Binding {state}}}\"", xaml, StringComparison.Ordinal);
        foreach (var gate in new[] { "HasDashboardContent", "HasCycleContent", "HasTrainContent", "HasNutritionContent" })
            Assert.DoesNotContain($"IsVisible=\"{{Binding {gate}}}\"", xaml, StringComparison.Ordinal);
    }

    [Fact]
    public void DashboardPendingStateUsesItsOwnNeutralLoadingSurface()
    {
        var xaml = ReadSource("Pages", "Dashboard", "DashboardPage.xaml");
        Assert.Contains("Grid.RowSpan=\"3\" IsVisible=\"{Binding IsInitialLoadPending}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Dashboard_Shared_LoadingYourData", xaml, StringComparison.Ordinal);
        Assert.Contains("IsRequested=\"{Binding IsInitialLoadPending}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsVisible=\"{Binding ShowTodayBody}\"", xaml, StringComparison.Ordinal);
    }

    private static string ReadMauiProgram() => ReadSource("MauiProgram.cs");

    private static string ReadSource(params string[] relative) => ReadSource(relative, TestFile());

    private static string TestFile([CallerFilePath] string thisFile = "") => thisFile;

    private static string ReadSource(string[] relative, string thisFile)
    {
        // This file lives in tests/<project>/, so the repository root is two folders up.
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));
        var path = Path.Combine([root, "src", "MuscleCuties.UI", .. relative]);
        Assert.True(File.Exists(path), $"{relative[^1]} not found at {path}.");
        return File.ReadAllText(path);
    }
}
