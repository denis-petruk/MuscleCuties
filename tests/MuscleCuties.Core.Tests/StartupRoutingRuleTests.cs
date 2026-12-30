using MuscleCuties.Core.Services.Auth;
using Xunit;

namespace MuscleCuties.Core.Tests;

public sealed class StartupRoutingRuleTests
{
    [Fact]
    public void SignedInSessionRoutesStraightToDashboardSoWelcomeIsNeverOffered()
    {
        Assert.Equal(StartupRoute.Dashboard,
            StartupRoutingRule.Resolve(stateReadFailed: false, hasSession: true, onboardingIncomplete: false));
        Assert.Equal(StartupRoute.Dashboard,
            StartupRoutingRule.Resolve(stateReadFailed: false, hasSession: true, onboardingIncomplete: true));
    }

    [Fact]
    public void SignedOutReadableStateResolvesLoginAsTheWelcomeGate()
    {
        Assert.Equal(StartupRoute.Login,
            StartupRoutingRule.Resolve(stateReadFailed: false, hasSession: false, onboardingIncomplete: false));
    }

    [Fact]
    public void IncompleteOnboardingWithoutSessionResolvesProfileSetup()
    {
        Assert.Equal(StartupRoute.ProfileSetup,
            StartupRoutingRule.Resolve(stateReadFailed: false, hasSession: false, onboardingIncomplete: true));
    }

    [Fact]
    public void UnreadableStoredStateIsAStartupErrorNotASignedOutWelcome()
    {
        Assert.Equal(StartupRoute.StartupError,
            StartupRoutingRule.Resolve(stateReadFailed: true, hasSession: true, onboardingIncomplete: false));
        Assert.Equal(StartupRoute.StartupError,
            StartupRoutingRule.Resolve(stateReadFailed: true, hasSession: false, onboardingIncomplete: true));
    }
}
