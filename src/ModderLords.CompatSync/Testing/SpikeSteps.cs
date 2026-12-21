// Spike only (2026-12-05): can a player take over a hosted single-player save's own hero? Not for merging.
using System;
using System.Collections.Generic;
using System.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;

namespace ModderLords.Testing;

internal static class SpikeSteps
{
    internal static void Register()
    {
        InGameTests.Register("spike.holdings", StepSide.Any, Holdings);
        InGameTests.Register("spike.companion", StepSide.Client, Companion);
        InGameTests.Register("spike.runDays", StepSide.Server, RunDays);
        InGameTests.Register("spike.capture", StepSide.Server, Capture);
        InGameTests.Register("spike.release", StepSide.Server, Release);
        InGameTests.Register("spike.claim", StepSide.Client, Claim);
        InGameTests.Register("spike.controls", StepSide.Client, Controls);
    }

    private static Hero TheHero() => Hero.FindFirst(h => h.StringId == "main_hero") ?? throw new StepFailedException("no hero main_hero here");

    private static string Describe(Hero h)
    {
        var clan = h.Clan;
        var party = h.PartyBelongedTo;
        string Roster(TaleWorlds.CampaignSystem.Roster.TroopRoster r) => string.Join(",", r.GetTroopRoster()
            .Select(e => e.Character.StringId + ":" + e.Number).OrderBy(s => s, StringComparer.Ordinal));
        return $"hero {h.StringId} '{HeroNames.Plain(h)}' alive:{h.IsAlive} prisoner:{h.IsPrisoner} gold:{h.Gold}"
             + $" | clan {clan?.StringId} '{clan?.Name}' leader:{clan?.Leader?.StringId} tier:{clan?.Tier} kingdom:{clan?.Kingdom?.StringId ?? "-"}"
             + $" | fiefs:{string.Join(",", (clan?.Settlements.Select(s => s.StringId) ?? Enumerable.Empty<string>()).OrderBy(s => s, StringComparer.Ordinal))}"
             + $" | companions:{string.Join(",", (clan?.Companions.Select(c => c.StringId) ?? Enumerable.Empty<string>()).OrderBy(s => s, StringComparer.Ordinal))}"
             + $" | party {party?.StringId ?? "-"} leader:{party?.LeaderHero?.StringId ?? "-"} members:{(party == null ? "-" : Roster(party.MemberRoster))}"
             + $" items:{party?.ItemRoster.Sum(i => i.Amount) ?? 0}"
             + $" prisoners:{(party == null ? "-" : Roster(party.PrisonRoster))}"
             + $" | itemList:{(party == null ? "-" : string.Join(",", party.ItemRoster.Where(i => i.Amount > 0).Select(i => i.EquipmentElement.Item?.StringId + ":" + i.Amount).OrderBy(x => x, StringComparer.Ordinal)))}"
             + $" | level:{h.Level} gear:{string.Join(",", Enumerable.Range(0, 12).Select(i => h.BattleEquipment[i].Item?.StringId ?? "-"))}";
    }

    private static IEnumerable<StepWait?> Holdings(StepContext ctx)
    {
        var hero = TheHero();
        yield return ctx.Settled(() => Describe(hero), "the hero's holdings", timeout: TimeSpan.FromSeconds(30));
        var text = Describe(hero);
        var p = hero.PartyBelongedTo;
        var local = $"mainHero:{Hero.MainHero?.StringId} mainParty:{MobileParty.MainParty?.StringId} playerClan:{Clan.PlayerClan?.StringId} "
                  + $"partyActive:{p?.IsActive} visible:{p?.IsVisible} settlement:{p?.CurrentSettlement?.StringId ?? "-"} position:{p?.Position.X:F1},{p?.Position.Y:F1} "
                  + $"captor:{hero.PartyBelongedToAsPrisoner?.Id ?? "-"} time:{CampaignTime.Now}";
        ctx.Log(text);
        ctx.Log(local);
        ctx.Dump("holdings-" + ctx.Side.Replace(':', '-'), text + "\n" + local);
        ctx.Report("local", local);
        ctx.Report("value", text);
    }

    private static IEnumerable<StepWait?> Claim(StepContext ctx)
    {
        var text = $"hero:{Hero.MainHero?.StringId} character:{Hero.MainHero?.CharacterObject?.StringId} party:{MobileParty.MainParty?.StringId} "
                 + $"clan:{Clan.PlayerClan?.StringId} settlement:{MobileParty.MainParty?.CurrentSettlement?.StringId ?? "-"} prisoner:{Hero.MainHero?.IsPrisoner}";
        ctx.Log(text);
        ctx.Dump("claim", text);
        ctx.Report("value", text);
        yield break;
    }

    private static IEnumerable<StepWait?> Controls(StepContext ctx)
    {
        var text = $"mainHero:{Hero.MainHero?.StringId} mainParty:{MobileParty.MainParty?.StringId} playerClan:{Clan.PlayerClan?.StringId}";
        ctx.Log(text);
        ctx.Report("value", text);
        ctx.Assert(Hero.MainHero?.StringId == "main_hero", "this player controls another character: " + text);
        ctx.Assert(MobileParty.MainParty != null && MobileParty.MainParty.LeaderHero == Hero.MainHero, "this player does not lead their party: " + text);
        yield break;
    }

    private static void SetTime(StepContext ctx, bool play)
    {
        if (TaleWorlds.Library.CommandLineFunctionality.HasFunctionForCommand("coop.debug.set_time_mode"))
            ctx.Log(TaleWorlds.Library.CommandLineFunctionality.CallFunction("coop.debug.set_time_mode", new List<string> { play ? "Play_2x" : "Pause" }, out _));
        else
            Campaign.Current.TimeControlMode = play ? CampaignTimeControlMode.UnstoppableFastForward : CampaignTimeControlMode.Stop;
    }

    private static IEnumerable<StepWait?> Companion(StepContext ctx)
    {
        var wanderer = Hero.AllAliveHeroes.Where(h => h.IsWanderer && h.CompanionOf == null && h.PartyBelongedTo == null)
            .OrderBy(h => h.StringId, StringComparer.Ordinal).FirstOrDefault() ?? throw new StepFailedException("no free wanderer");
        if (!wanderer.IsActive) wanderer.ChangeState(Hero.CharacterStates.Active);
        AddCompanionAction.Apply(Clan.PlayerClan, wanderer);
        AddHeroToPartyAction.Apply(wanderer, MobileParty.MainParty);
        yield return ctx.Until(() => wanderer.PartyBelongedTo == MobileParty.MainParty, "the companion to join");
        ctx.Report("value", wanderer.StringId);
    }

    private static IEnumerable<StepWait?> RunDays(StepContext ctx)
    {
        var days = ctx.ArgInt("days", 1);
        var start = CampaignTime.Now.ToDays;
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(ctx.ArgInt("realSeconds", 240));
        SetTime(ctx, true);
        while (CampaignTime.Now.ToDays - start < days && DateTime.UtcNow < until) yield return null;
        var passed = CampaignTime.Now.ToDays - start;
        SetTime(ctx, false);
        ctx.Report("value", passed.ToString("F2"));
        ctx.Assert(passed >= days, $"only {passed:F2} of {days} day(s) passed (mode {Campaign.Current.TimeControlMode})");
    }

    private static IEnumerable<StepWait?> Capture(StepContext ctx)
    {
        var hero = TheHero();
        var captor = MobileParty.AllBanditParties.Where(b => b.IsActive && b.MapEvent == null && b.CurrentSettlement == null && b.MemberRoster.TotalManCount > 0)
            .OrderBy(b => b.Position.Distance(hero.PartyBelongedTo.Position)).FirstOrDefault() ?? throw new StepFailedException("no bandit party");
        TakePrisonerAction.Apply(captor.Party, hero);
        yield return ctx.Until(() => hero.IsPrisoner, "the hero to be a prisoner", TimeSpan.FromSeconds(30));
        ctx.Report("value", captor.StringId);
    }

    private static IEnumerable<StepWait?> Release(StepContext ctx)
    {
        var hero = TheHero();
        if (hero.IsPrisoner) EndCaptivityAction.ApplyByEscape(hero);
        yield return ctx.Until(() => !hero.IsPrisoner, "the hero to be free", TimeSpan.FromSeconds(30));
        ctx.Report("value", hero.PartyBelongedTo?.StringId ?? "-");
    }
}
