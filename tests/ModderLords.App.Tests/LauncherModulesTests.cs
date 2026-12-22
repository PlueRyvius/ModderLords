using ModderLords.Coop.Launch;
using ModderLords.Core.Reports;
using Xunit;

namespace ModderLords.App.Tests;

/// <summary>JoinRefusalWatch's list of modules ModderLords installs is the launcher's own list, written out in Core.</summary>
public class LauncherModulesTests
{
    [Fact]
    public void Join_refusal_hint_knows_every_module_the_launcher_installs()
    {
        var launcher = new[] { LaunchSession.SyncModuleId }.Concat(LaunchSession.CompanionModules.Values).Order(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(launcher, JoinRefusalWatch.LauncherModules.Order(StringComparer.OrdinalIgnoreCase));
    }
}
