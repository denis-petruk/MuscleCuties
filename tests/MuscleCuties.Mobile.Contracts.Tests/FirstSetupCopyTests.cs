using MuscleCuties.UI.ViewModels.Workout;
using MuscleCuties.UseCases.Features.Workout.Planning;
using MuscleCuties.UseCases.Features.Workout.Planning.Contracts;
using Xunit;

namespace MuscleCuties.Mobile.Contracts.Tests;

/// <summary>A refused first plan is a setup step: never a rest day, a review or a failed workout change.</summary>
public sealed class FirstSetupCopyTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private static readonly string Zone = TimeZoneInfo.Local.Id;
    private static readonly RollingSetupOptionDto Dumbbells = new("HomeDumbbellsBands", true, false, false, 45, false);

    [Theory]
    [InlineData(RollingSetupNeed.NotOpenYet, "Workout_FirstSetup_NotOpenTitle", "Workout_FirstSetup_NotOpenBody", "Workout_FirstSetup_NotOpenAction")]
    [InlineData(RollingSetupNeed.Equipment, "Workout_FirstSetup_Title", "Workout_FirstSetup_EquipmentBody", "Workout_FirstSetup_Action")]
    [InlineData(RollingSetupNeed.Time, "Workout_FirstSetup_Title", "Workout_FirstSetup_TimeBody", "Workout_FirstSetup_Action")]
    [InlineData(RollingSetupNeed.Choices, "Workout_FirstSetup_Title", "Workout_FirstSetup_ChoicesBody", "Workout_FirstSetup_Action")]
    [InlineData(null, "Workout_FirstSetup_Title", "Workout_FirstSetup_Body", "Workout_FirstSetup_Action")]
    public void Each_need_has_its_own_words(string? need, string title, string body, string action)
    {
        var setup = need is null ? null : new RollingPlanSetupDto(need, [DayOfWeek.Monday], 45, []);
        Assert.Equal(title, FirstSetupCopy.TitleKey(setup));
        Assert.Equal(body, FirstSetupCopy.BodyKey(setup));
        Assert.Equal(action, FirstSetupCopy.ActionKey(setup));
    }

    [Fact]
    public void A_refused_first_plan_is_first_setup_on_every_surface()
    {
        var response = Refused(new(RollingSetupNeed.Equipment, [DayOfWeek.Monday, DayOfWeek.Friday], 45, [Dumbbells]));
        Assert.True(FirstSetupCopy.IsNeeded(response));
        var state = ReadyWorkoutState.FromResolution(response, FlatBloomStateContractTests.Context(), true, Today, Zone);
        Assert.Equal(ReadyWorkoutKind.FirstSetup, state.Kind);
        Assert.False(state.CanStart || state.CanResume);
        Assert.Equal(2, FirstSetupCopy.Days(state.Setup).Count);
        Assert.Equal("Workout_FirstSetup_OptionDumbbells", Assert.Single(FirstSetupCopy.Options(state.Setup)).Text);
    }

    [Fact]
    public void A_changed_length_is_said_in_the_option()
    {
        var setup = new RollingPlanSetupDto(RollingSetupNeed.Time, [], 30,
        [
            new("FullGym", false, false, false, 45, true),
            new("FullGym", false, false, false, 60, false),
            new("HomeDumbbellsBands", false, true, true, 30, false)
        ]);
        var texts = FirstSetupCopy.Options(setup).Select(option => option.Text).ToArray();
        Assert.StartsWith("Workout_FirstSetup_LongerFormat", texts[0], StringComparison.Ordinal);
        Assert.StartsWith("Workout_FirstSetup_OptionLongerFormat", texts[1], StringComparison.Ordinal);
        Assert.Equal("Workout_FirstSetup_OptionBand", texts[2]);
    }

    [Fact]
    public void An_existing_plan_a_safety_review_or_an_outage_is_not_first_setup()
    {
        var refused = Refused(null);
        Assert.False(FirstSetupCopy.IsNeeded(refused with { PlanId = Guid.NewGuid() }));
        Assert.False(FirstSetupCopy.IsNeeded(refused with { RequiresSafetyReview = true }));
        Assert.False(FirstSetupCopy.IsNeeded(refused with { Retryable = true }));
        Assert.False(FirstSetupCopy.IsNeeded(refused with { DiagnosticCode = RollingPlanDiagnosticCode.StoreUnavailable }));
    }

    [Fact]
    public async Task The_first_load_of_a_new_account_sends_the_time_zone_and_asks_again()
    {
        var sent = 0;
        var stale = Refused(null) with { DiagnosticCode = RollingPlanDiagnosticCode.StaleTimeZone, Retryable = true };
        var gateway = new FlatBloomStateContractTests.SwitchGateway(_ => Task.FromResult(sent == 0
            ? stale : FlatBloomStateContractTests.Resolution(Guid.NewGuid(), Guid.NewGuid())));
        var account = Guid.NewGuid();
        using var tracker = new ReadyWorkoutStateTracker(gateway, _ => Task.FromResult<Guid?>(account),
            () => FlatBloomStateContractTests.Context(),
            acceptTimeZone: _ => { sent++; return Task.CompletedTask; });

        Assert.Equal(ReadyWorkoutKind.Verified, (await tracker.LoadAsync()).Kind);
        Assert.Equal(1, sent);
        Assert.Equal(2, gateway.Calls);
    }

    internal static RollingPlanResolutionResponse Refused(RollingPlanSetupDto? setup) =>
        FlatBloomStateContractTests.Resolution(Guid.NewGuid(), null, RollingPlanResolutionOutcome.Unsolved, "ChangeSetup",
            reasons: ["NoReviewedPrescriptionFits"]) with
        {
            PlanId = null, RevisionId = null, PlanVersion = null,
            DiagnosticCode = RollingPlanDiagnosticCode.Unsolved, Setup = setup
        };
}
