using Mono.Cecil;
using ModderLords.Core.Compat.Authority;
using ModderLords.Core.Launch;

namespace ModderLords.Core.Tests;

/// <summary>
/// The private parts of Coop our hooks find by name, checked in the installed Coop and, when CoopApiRefDir names one, in
/// a Coop after 0.1.9 (docs/DEVELOPMENT.md, "Two Coop shapes"). A renamed one still compiles and only shows in game.
/// </summary>
public class CoopHookShapeTests
{
    private const string Hero = "TaleWorlds.CampaignSystem.Hero", Party = "TaleWorlds.CampaignSystem.Party.MobileParty";

    private static IEnumerable<string> CoopBins()
    {
        if (CoopSinks.FindGameInterface(GamePaths.SteamLibraries()) is { } installed) yield return Path.GetDirectoryName(installed)!;
        if (Environment.GetEnvironmentVariable("CoopApiRefDir") is { Length: > 0 } newer && File.Exists(Path.Combine(newer, "GameInterface.dll"))) yield return newer;
    }

    private static void InEach(string dll, Action<ModuleDefinition> check)
    {
        foreach (var bin in CoopBins().Where(b => File.Exists(Path.Combine(b, dll))))   // none on CI
        {
            using var module = ModuleDefinition.ReadModule(Path.Combine(bin, dll));
            check(module);
        }
    }

    [Fact]
    public void Character_takeover_finds_the_player_list_Coop_restores_from() => InEach("Coop.Core.dll", module =>
    {
        var handler = module.GetType("Coop.Core.Server.Services.Save.Handlers.SaveGameHandler");
        Assert.Contains(handler.Methods, m => m.Name == "Handle_GameLoaded");
        var fields = handler.Fields.Select(f => f.Name).ToList();
        if (fields.Contains("savedSession")) return;   // up to 0.1.9
        Assert.Contains("pendingPlayers", fields);
        Assert.Contains("coopSessionProvider", fields);
    });

    [Fact]
    public void The_server_can_act_as_a_player() => InEach("GameInterface.dll", module =>
        Assert.Contains(module.GetType("GameInterface.Services.Heroes.Patches.MainHeroSubstitutionScope").Methods, m =>
            m.IsConstructor && !m.IsStatic && m.Parameters.Count >= 2 && m.Parameters[0].ParameterType.FullName == Hero
            && m.Parameters[1].ParameterType.FullName == Party && m.Parameters.Skip(2).All(p => p.IsOptional)));

    [Fact]
    public void A_vote_the_AI_decided_is_not_replaced_by_the_status_quo() => InEach("GameInterface.dll", module =>
    {
        var manager = module.GetType("GameInterface.Services.Kingdoms.KingdomDecisionVoteManager");
        var choose = manager.Methods.SingleOrDefault(m => m.Name == "ChooseRoundOutcome");
        if (choose is null)
        {
            // Up to 0.1.9 Coop never keeps the status quo by itself. A later one that does it elsewhere needs a new hook.
            Assert.DoesNotContain(module.Types.SelectMany(t => t.Methods), m => m.Name == "TryGetStatusQuoOutcome");
            return;
        }
        Assert.Equal("state", Assert.Single(choose.Parameters).Name);   // the Harmony prefix binds it by this name
        Assert.EndsWith(".DecisionOutcome", choose.ReturnType.FullName);
        var election = choose.Parameters[0].ParameterType.Resolve().Properties.Single(p => p.Name == "Election").PropertyType.Resolve();
        Assert.Contains(election.Methods, m => m.Name == "ChooseOutcomeWithCurrentVotes" && m.Parameters.Count == 0);
    });
}
