using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Library;

namespace ModderLords.Testing;

/// <summary>
/// Steps for hosting a single-player save with its own character (session/takeover-*.json): setting that character up
/// in single player, reading everything it holds, and checking that a joining player really controls it.
/// <c>hero</c> is the save's hero, <c>main_hero</c> unless a suite says otherwise.
/// </summary>
internal static class TakeoverSteps
{
    internal static void Register()
    {
        InGameTests.Register("takeover.prepare", StepSide.Client, Prepare);
        InGameTests.Register("takeover.holdings", StepSide.Any, Holdings);
        InGameTests.Register("takeover.controls", StepSide.Client, Controls);
        InGameTests.Register("time.passDays", StepSide.Server, PassDays);
    }

    private static Hero TheHero(StepContext ctx)
    {
        var id = ctx.Arg("hero", "main_hero");
        return Hero.FindFirst(h => h.StringId == id) ?? throw new StepFailedException("no hero " + id + " here");
    }

    private static string Describe(Hero h)
    {
        var clan = h.Clan;
        var party = h.PartyBelongedTo;
        string Roster(TroopRoster r) => string.Join(",", r.GetTroopRoster()
            .Select(e => e.Character.StringId + ":" + e.Number).OrderBy(s => s, StringComparer.Ordinal));
        string Ids(IEnumerable<string> ids) => string.Join(",", ids.OrderBy(s => s, StringComparer.Ordinal));
        return $"hero {h.StringId} '{HeroNames.Plain(h)}' level:{h.Level} alive:{h.IsAlive} prisoner:{h.IsPrisoner} gold:{h.Gold}"
             + $" | clan {clan?.StringId} leader:{clan?.Leader?.StringId} tier:{clan?.Tier} kingdom:{clan?.Kingdom?.StringId ?? "-"}"
             + $" | fiefs:{Ids(clan?.Settlements.Select(s => s.StringId) ?? Enumerable.Empty<string>())}"
             + $" | companions:{Ids(clan?.Companions.Select(c => c.StringId) ?? Enumerable.Empty<string>())}"
             + $" | party leader:{party?.LeaderHero?.StringId ?? "-"} members:{(party == null ? "-" : Roster(party.MemberRoster))}"
             + $" prisoners:{(party == null ? "-" : Roster(party.PrisonRoster))}"
             + $" items:{(party == null ? "-" : Ids(party.ItemRoster.Where(i => i.Amount > 0).Select(i => i.EquipmentElement.Item?.StringId + ":" + i.Amount)))}"
             + $" | gear:{string.Join(",", Enumerable.Range(0, 12).Select(i => h.BattleEquipment[i].Item?.StringId ?? "-"))}";
    }

    /// <summary>Single player: gives the player's hero something to lose (gold, food, troops and a companion).</summary>
    private static IEnumerable<StepWait?> Prepare(StepContext ctx)
    {
        var hero = Hero.MainHero;
        var party = MobileParty.MainParty;
        GiveGoldAction.ApplyBetweenCharacters(null, hero, ctx.ArgInt("gold", 54321), true);
        var grain = MBObjectManagerItem("grain");
        party.ItemRoster.AddToCounts(grain, ctx.ArgInt("grain", 300));
        var troop = hero.Culture.BasicTroop;
        party.MemberRoster.AddToCounts(troop, ctx.ArgInt("troops", 15));
        var wanderer = Hero.AllAliveHeroes.Where(h => h.IsWanderer && h.CompanionOf == null && h.PartyBelongedTo == null)
            .OrderBy(h => h.StringId, StringComparer.Ordinal).FirstOrDefault() ?? throw new StepFailedException("no free wanderer");
        if (!wanderer.IsActive) wanderer.ChangeState(Hero.CharacterStates.Active);
        AddCompanionAction.Apply(Clan.PlayerClan, wanderer);
        AddHeroToPartyAction.Apply(wanderer, party);
        yield return ctx.Until(() => wanderer.PartyBelongedTo == party, "the companion to join");
        ctx.Report("value", troop.StringId);
    }

    private static TaleWorlds.Core.ItemObject MBObjectManagerItem(string id) =>
        TaleWorlds.ObjectSystem.MBObjectManager.Instance.GetObject<TaleWorlds.Core.ItemObject>(id)
        ?? throw new StepFailedException("no item " + id);

    /// <summary>Everything the hero holds, in one line, for comparing sides and runs.</summary>
    private static IEnumerable<StepWait?> Holdings(StepContext ctx)
    {
        var hero = TheHero(ctx);
        yield return ctx.Settled(() => Describe(hero), "the hero's holdings", timeout: TimeSpan.FromSeconds(30));
        var text = Describe(hero);
        ctx.Log(text);
        ctx.Dump("holdings-" + ctx.Side.Replace(':', '-'), text);
        ctx.Report("value", text);
    }

    /// <summary>This player's own character is the hero, leading its party: not another one that merely reads the same world.</summary>
    private static IEnumerable<StepWait?> Controls(StepContext ctx)
    {
        var id = ctx.Arg("hero", "main_hero");
        var text = $"mainHero:{Hero.MainHero?.StringId} mainParty:{MobileParty.MainParty?.StringId} playerClan:{Clan.PlayerClan?.StringId}";
        ctx.Log(text);
        ctx.Report("value", text);
        ctx.Assert(Hero.MainHero?.StringId == id, "this player controls another character: " + text);
        ctx.Assert(MobileParty.MainParty != null && MobileParty.MainParty.LeaderHero == Hero.MainHero, "this player does not lead their party: " + text);
        yield break;
    }

    private static void SetTime(StepContext ctx, bool play)
    {
        if (CommandLineFunctionality.HasFunctionForCommand("coop.debug.set_time_mode"))
            ctx.Log(CommandLineFunctionality.CallFunction("coop.debug.set_time_mode", new List<string> { play ? "Play_2x" : "Pause" }, out _));
        else
            Campaign.Current.TimeControlMode = play ? CampaignTimeControlMode.UnstoppableFastForward : CampaignTimeControlMode.Stop;
    }

    /// <summary>
    /// Server: lets <c>days</c> game days (and <c>hours</c>, default 0) pass, then pauses again. With <c>heroName</c>,
    /// no AI party goes after that hero's party meanwhile: looters that catch a party standing on the map open a
    /// meeting nobody answers.
    /// </summary>
    private static IEnumerable<StepWait?> PassDays(StepContext ctx)
    {
        var days = ctx.ArgInt("days", 1);
        var hours = ctx.ArgInt("hours", 0);
        var end = CampaignTime.Now + CampaignTime.Days(days) + CampaignTime.Hours(hours);
        if (ctx.HasArg("heroName")) BuiltInSteps.HeroArg(ctx).PartyBelongedTo?.IgnoreByOtherPartiesTill(end + CampaignTime.Hours(1));
        SetTime(ctx, true);
        var coop = CommandLineFunctionality.HasFunctionForCommand("coop.debug.set_time_mode");
        var stops = 0;
        bool Passed()
        {
            if (CampaignTime.Now >= end) return true;
            // Single player: a pop-up answered on the way leaves the map stopped. The player would press play again.
            if (!coop && Campaign.Current.TimeControlMode == CampaignTimeControlMode.Stop)
            {
                if (stops++ == 0) ctx.Log($"the map stopped at {CampaignTime.Now}; playing on");
                SetTime(ctx, true);
            }
            return false;
        }
        try { yield return ctx.Until(Passed, $"{days} game days and {hours} hours to pass", TimeSpan.FromSeconds(ctx.ArgInt("realSeconds", 300))); }
        finally { SetTime(ctx, false); }
        ctx.Report("value", CampaignTime.Now.ToString());
    }
}
