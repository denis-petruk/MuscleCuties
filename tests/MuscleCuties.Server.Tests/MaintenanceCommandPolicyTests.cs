using MuscleCuties.DbMaintenance.Lambda;
using Xunit;

namespace MuscleCuties.Server.Tests;

/// <summary>
/// Pins what an explicit in-VPC invocation may run. The function replaces the operator's direct database
/// access, so it must not become a way to provision or overwrite a schema.
/// </summary>
public sealed class MaintenanceCommandPolicyTests
{
    [Theory]
    [InlineData("dbcheck", true)]
    [InlineData("migrate", true)]
    [InlineData("seed", true)]
    [InlineData("foodcheck", true)]
    [InlineData("import-foods", true)]
    [InlineData("MIGRATE", true)]
    [InlineData(" migrate ", true)]
    [InlineData("dbinit", false)]
    [InlineData("baseline-script", false)]
    [InlineData("cleanup-photos", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void OnlyTheExplicitMaintenanceCommandsAreAllowed(string? command, bool allowed)
    {
        Assert.Equal(allowed, MaintenanceCommandPolicy.IsAllowed(command));
    }
}
