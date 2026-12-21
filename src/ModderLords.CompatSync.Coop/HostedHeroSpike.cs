// Spike only (2026-12-05): keep a hosted single-player save's party for the player who claims its hero. Not for merging.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Coop's server removes the loaded world's main party before it restores the saved players. When a saved player is
/// registered to the server's own main hero, the main party is theirs: its troops, prisoners and items move into a new
/// lord party of that hero first, so Coop removes an empty party and its restorer finds the new one by owner.
/// </summary>
public static class HostedHeroSpike
{
    private static readonly Harmony Harmony = new Harmony("ModderLords.Spike.HostedHero");
    private static readonly HashSet<string> Claimed = new HashSet<string>(StringComparer.Ordinal);
    private static bool _installed;

    public static string Install()
    {
        if (_installed) return "hosted hero spike: already installed";
        var loaded = AccessTools.Method("Coop.Core.Server.Services.Save.Handlers.SaveGameHandler:Handle_GameLoaded");
        var remove = AccessTools.Method("GameInterface.Services.MobileParties.Interfaces.MainPartyInterface:RemoveMainPartyInternal");
        if (loaded is null || remove is null) return $"hosted hero spike: Coop methods not found (loaded:{loaded != null} remove:{remove != null})";
        Harmony.Patch(loaded, postfix: new HarmonyMethod(typeof(HostedHeroSpike), nameof(AfterGameLoaded)));
        Harmony.Patch(remove, prefix: new HarmonyMethod(typeof(HostedHeroSpike), nameof(BeforeRemoveMainParty)));
        _installed = true;
        return "hosted hero spike: installed";
    }

    public static void AfterGameLoaded(object __instance)
    {
        try
        {
            Claimed.Clear();
            var session = Traverse.Create(__instance).Field("savedSession").GetValue();
            if (session == null || !(Traverse.Create(session).Property("Players").GetValue() is IEnumerable players)) return;
            foreach (var player in players)
                if (player != null && Traverse.Create(player).Field("HeroId").GetValue() is string id) Claimed.Add(id);
            Log.Info("hosted hero spike: saved players claim " + (Claimed.Count == 0 ? "no hero" : string.Join(", ", Claimed)));
        }
        catch (Exception ex) { Log.Warn("hosted hero spike: could not read the saved players: " + ex); }
    }

    public static void BeforeRemoveMainParty()
    {
        try
        {
            var main = MobileParty.MainParty;
            var hero = Hero.MainHero;
            if (main?.ActualClan == null || hero == null) return;
            if (!Claimed.Contains("Hero_" + hero.StringId)) { Log.Info($"hosted hero spike: no player claims {hero.StringId}; Coop removes {main.StringId} as usual"); return; }
            if (hero.PartyBelongedTo != main) { Log.Warn($"hosted hero spike: {hero.StringId} is not in {main.StringId}; nothing moved"); return; }
            Move(main, hero);
        }
        catch (Exception ex) { Log.Warn("hosted hero spike: keeping the party failed: " + ex); }
    }

    private static void Move(MobileParty main, Hero hero)
    {
        var position = main.Position;
        var settlement = main.CurrentSettlement;
        var members = main.MemberRoster.GetTroopRoster().ToList();
        var prisoners = main.PrisonRoster.GetTroopRoster().ToList();
        var items = new ItemRoster();
        items.Add(main.ItemRoster);
        Log.Info($"hosted hero spike: {main.StringId} holds {main.MemberRoster.TotalManCount} members, {main.PrisonRoster.TotalManCount} prisoners, "
               + $"{items.Sum(i => i.Amount)} items; settlement {settlement?.StringId ?? "-"}");

        Empty(main.MemberRoster, members);
        Empty(main.PrisonRoster, prisoners);
        main.ItemRoster.Clear();

        var party = LordPartyComponent.CreateLordParty("modderlords_" + hero.StringId, hero, position, 0f, null, hero);
        // The game stocks a new lord party with starting grain and may fill it from the clan's party template.
        Empty(party.MemberRoster, party.MemberRoster.GetTroopRoster().Where(e => e.Character != hero.CharacterObject).ToList());
        party.ItemRoster.Clear();
        party.ItemRoster.Add(items);
        foreach (var e in members.Where(e => e.Character != hero.CharacterObject))
            party.MemberRoster.AddToCounts(e.Character, e.Number, false, e.WoundedNumber, e.Xp);
        foreach (var e in prisoners)
            party.PrisonRoster.AddToCounts(e.Character, e.Number, false, e.WoundedNumber, e.Xp);
        if (settlement != null) TaleWorlds.CampaignSystem.Actions.EnterSettlementAction.ApplyForParty(party, settlement);

        Log.Info($"hosted hero spike: moved into {party.StringId}: {party.MemberRoster.TotalManCount} members, {party.PrisonRoster.TotalManCount} prisoners, "
               + $"{party.ItemRoster.Sum(i => i.Amount)} items; leader {party.LeaderHero?.StringId ?? "-"}, hero in {hero.PartyBelongedTo?.StringId ?? "-"}");
    }

    private static void Empty(TroopRoster roster, List<TroopRosterElement> elements)
    {
        foreach (var e in elements) roster.AddToCounts(e.Character, -e.Number, false, -e.WoundedNumber, 0);
    }
}
