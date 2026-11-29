using MuscleCuties.DbMaintenance.Lambda;
using Xunit;

namespace MuscleCuties.Tests;

/// <summary>
///     The audit row separates the trusted target ARN from the caller's self-description. That
///     description is untrusted input, so it is bounded and stripped of control characters.
/// </summary>
public sealed class MaintenanceCallerTests
{
    [Theory]
    [InlineData(null, "unknown-caller")]
    [InlineData("", "unknown-caller")]
    [InlineData("   ", "unknown-caller")]
    [InlineData("github: o/r: deploy: run 7: actor ana", "github: o/r: deploy: run 7: actor ana")]
    [InlineData("github:a\nb\tc", "github:a b c")]
    [InlineData("  padded  ", "padded")]
    public void TheCallerDescriptionIsSanitized(string? requestedBy, string expected)
    {
        Assert.Equal(expected, Function.NormalizeCaller(requestedBy));
    }

    [Fact]
    public void TheCallerDescriptionIsBounded()
    {
        var normalized = Function.NormalizeCaller(new string('x', 500));

        Assert.Equal(200, normalized.Length);
    }
}
