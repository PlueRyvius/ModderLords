using ModderLords.CompatSync.Coop;
using Xunit;
using Hook = ModderLords.CompatSync.Coop.ModKingdomDecisionsPolicy.Hook;

namespace ModderLords.Core.Tests;

/// <summary>
/// The choice behind ModKingdomDecisions. Coop 0.1.8 replaced the 0.1.7 server handler we patched and added its own
/// KingdomDecisionTypeRegistry, and every server start logged "Coop's decision sync has changed shape".
/// </summary>
public class ModKingdomDecisionsPolicyTests
{
    [Fact]
    public void Coop_0_1_8_has_the_registry_so_nothing_is_patched()
    {
        Assert.Equal(Hook.Registry, ModKingdomDecisionsPolicy.Choose(registryFound: true, legacyFound: false));
    }

    [Fact]
    public void Coop_0_1_7_has_only_the_old_handler_and_is_patched_as_before()
    {
        Assert.Equal(Hook.Legacy, ModKingdomDecisionsPolicy.Choose(registryFound: false, legacyFound: true));
    }

    [Fact]
    public void The_registry_wins_when_both_are_there()
    {
        // With the registry, Coop's AI decides an unregistered type on each side; sending it to players ourselves would
        // have their games decide it again on their own.
        Assert.Equal(Hook.Registry, ModKingdomDecisionsPolicy.Choose(registryFound: true, legacyFound: true));
    }

    [Fact]
    public void Neither_is_a_changed_shape()
    {
        Assert.Equal(Hook.Missing, ModKingdomDecisionsPolicy.Choose(registryFound: false, legacyFound: false));
    }
}
