using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for who may lead a player's clan parties under Bellum's household rules (the module's PartyLeaders), through the
/// clan screen's own code on the player's PC.
/// </summary>
public static class PartySteps
{
    public static void Register()
    {
        InGameTests.Register("bellum.newParty", StepSide.Client, NewParty);
        InGameTests.Register("bellum.leaveParty", StepSide.Server, LeaveParty);
        InGameTests.Register("bellum.guardParty", StepSide.Server, GuardParty);
        InGameTests.Register("bellum.leadsParty", StepSide.Any, LeadsParty);
        InGameTests.Register("bellum.indenture", StepSide.Any, Indenture);
    }

    private static Hero HeroOf(StepContext ctx) =>
        Hero.FindFirst(h => h.StringId == ctx.Arg("heroId")) ?? throw new StepFailedException($"no hero '{ctx.Arg("heroId")}'");

    private static object? Call(object? on, Type? type, string name, Hero hero) =>
        type?.GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Hero))
            ?.Invoke(on, new object[] { hero });

    private static object? Lordships() => FindType("BellumCivile.Behaviors.LordshipBehavior") is { } type
        ? typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null) : null;

    /// <summary>
    /// Player: picks hero <c>heroId</c> as a new party's leader, as the clan screen does once its card is confirmed.
    /// <c>expect</c> is "refused" (a message naming them, and no request) or "made". Reports greyed (whether the leader list
    /// shows them as not to be picked) and message.
    /// </summary>
    private static IEnumerable<StepWait?> NewParty(StepContext ctx)
    {
        var hero = HeroOf(ctx);
        var lordships = Lordships();
        ctx.Log($"{hero.StringId}: clan {hero.Clan?.StringId} (player's {Clan.PlayerClan?.StringId}), party {hero.PartyBelongedTo?.StringId}, state {hero.HeroState}; "
            + $"Bellum: ready {lordships?.GetType().GetProperty("Ready", Any)?.GetValue(lordships)}, retainer {Call(null, FindType("BellumCivile.HouseholdMembership"), "IsRetainer", hero)}, "
            + $"required {Call(null, FindType("BellumCivile.LordshipEligibility"), "Required", hero)}, support {Call(lordships, lordships?.GetType(), "HasServiceSupport", hero)}, "
            + $"its screen patches in {FindType("BellumCivile.Patches.LordshipAppointmentPatches")?.GetField("_installed", Any)?.GetValue(null)}");
        var managed = "";
        ClanCardSelectionInfo? popup = null;
        var vm = new ClanPartiesVM(() => { }, h => managed = h?.StringId ?? "", () => { }, info => popup = info);
        vm.OnShowNewPartyPopup();
        ctx.Assert(popup != null, "the clan screen offered no leaders");
        var candidates = popup!.Value.Items.ToList();
        var card = candidates.Where(c => c.Identifier == hero).ToList();
        ctx.Assert(card.Count == 1, $"{hero.StringId} is not in the leader list ({candidates.Count} there)");
        ctx.Log($"in the list: {(card[0].IsDisabled ? "greyed out" : "can be picked")}; {card[0].DisabledReason}");
        ctx.Report("greyed", card[0].IsDisabled ? "yes" : "no");
        var said = new List<string>();
        Action<InformationMessage> heard = m => said.Add(m.Information ?? "");
        InformationManager.DisplayMessageInternal += heard;
        // The gold the player adds is asked about first when the companion has too little, as here; the answer is yes.
        Action<InquiryData, bool, bool> asked = (data, _, _) => data.AffirmativeAction?.Invoke();
        InformationManager.OnShowInquiry += asked;
        try { popup.Value.OnClosedAction(new List<object> { hero }, () => { }); }
        finally { InformationManager.OnShowInquiry -= asked; InformationManager.DisplayMessageInternal -= heard; vm.OnFinalize(); }
        var message = string.Join(" / ", said);
        ctx.Log($"said: '{message}'; party screen asked for: '{managed}'");
        ctx.Report("message", message);
        var refused = managed == "" && said.Any(s => s.IndexOf("indenture", StringComparison.OrdinalIgnoreCase) >= 0);
        ctx.Assert(refused == (ctx.Arg("expect") == "refused"), $"expected {ctx.Arg("expect")}; said '{message}', party screen '{managed}'");
        // Not asked of a refused one: Bellum greys them out in the list, but its patch does not reach the popup in Coop.
        if (ctx.Arg("expect") == "made") ctx.Assert(!card[0].IsDisabled, $"the leader list greys them out: {card[0].DisabledReason}");
        yield break;
    }

    /// <summary>Server: hero <c>heroId</c> leaves the party they ride in, so the clan screen asks the server for their own at once.</summary>
    private static IEnumerable<StepWait?> LeaveParty(StepContext ctx)
    {
        var hero = HeroOf(ctx);
        var party = hero.PartyBelongedTo;
        party?.MemberRoster.AddToCounts(hero.CharacterObject, -1);
        TaleWorlds.CampaignSystem.Actions.EnterSettlementAction.ApplyForCharacterOnly(hero,
            TaleWorlds.CampaignSystem.Settlements.Town.AllTowns.OrderBy(t => t.StringId).First(t => !t.IsUnderSiege && !t.MapFaction.IsAtWarWith(hero.Clan.MapFaction)).Settlement);
        yield return ctx.Until(() => hero.PartyBelongedTo == null, $"{hero.StringId} to leave {party?.StringId}", TimeSpan.FromSeconds(20));
        ctx.Log($"{hero.StringId} waits in {hero.CurrentSettlement?.StringId}, {hero.HeroState}");
    }

    /// <summary>Server: hero <c>heroId</c>'s party gets a hundred of their culture's best, so no bandit takes them while days pass.</summary>
    private static IEnumerable<StepWait?> GuardParty(StepContext ctx)
    {
        var hero = HeroOf(ctx);
        var party = hero.PartyBelongedTo;
        ctx.Assert(party?.LeaderHero == hero, $"{hero.StringId} leads no party");
        party!.MemberRoster.AddToCounts(hero.Culture.EliteBasicTroop, 100);
        ctx.Log($"{party.StringId}: {party.MemberRoster.TotalManCount} strong");
        yield break;
    }

    /// <summary>Either side: whether hero <c>heroId</c> leads a party of their own, waited for to be <c>expect</c> ("yes" or "no").</summary>
    private static IEnumerable<StepWait?> LeadsParty(StepContext ctx)
    {
        var hero = HeroOf(ctx);
        string Read() => hero.PartyBelongedTo is { } p && p.LeaderHero == hero && p.IsActive && !p.IsDisbanding ? "yes" : "no";
        yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"{hero.StringId} leading a party: {ctx.Arg("expect")}", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 45)));
        ctx.Log($"{hero.StringId}: party {hero.PartyBelongedTo?.StringId}, leader {hero.PartyBelongedTo?.LeaderHero?.StringId}, state {hero.HeroState}");
        ctx.Assert(hero.HeroState != Hero.CharacterStates.Fugitive, $"{hero.StringId} is a fugitive");
        ctx.Report("value", Read());
    }

    /// <summary>Either side: whether hero <c>heroId</c> serves under one of Bellum's indentures, waited for to be <c>expect</c> ("yes" or "no").</summary>
    private static IEnumerable<StepWait?> Indenture(StepContext ctx)
    {
        var hero = HeroOf(ctx);
        var lordships = Lordships() ?? throw new StepFailedException("Bellum's lordships are not running");
        string Read() => Call(lordships, lordships.GetType(), "GetIndenture", hero) != null ? "yes" : "no";
        yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"{hero.StringId}'s indenture: {ctx.Arg("expect")}", TimeSpan.FromSeconds(45));
        ctx.Report("value", Read());
    }
}
