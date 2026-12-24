using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameInterface.CoopSessionData;
using GameInterface.CoopSessionData.Save.Data;
using GameInterface.Services.Players.Data;
using HarmonyLib;
using ModderLords.CompatSync;
using Newtonsoft.Json.Linq;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Roster;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Server only, and only when the launcher asked for it: one player takes over a hosted single-player save's own
/// character (the request is ModderLords.Core.Saves.CharacterTakeover; its path arrives in <see cref="Variable"/>).
///
/// Coop's server removes the loaded world's main party before it restores the saved players, because in a server's
/// own world that party belongs to nobody. In an imported single-player save it is the player's. So just before the
/// removal, the party's troops, prisoners, items and roles move into a new lord party of the same hero, and the player
/// is added to the saved player list; Coop then removes an empty party and its own restorer finds the new one by its
/// owner. A hero saved as a prisoner is only added to the list: Coop restores a captive without a party itself.
///
/// It runs only while the world still has a main party led by its owner, which is the first load of the imported
/// save: after the server has saved once there is none left to move.
/// </summary>
public static class CharacterTakeoverHook
{
    public const string Variable = "MODDERLORDS_CHARACTER_TAKEOVER";

    private static readonly Harmony Harmony = new Harmony("ModderLords.Compat.CharacterTakeover");
    private static object? _saveHandler;
    private static bool _installed;

    /// <summary>Installs the two patches when a takeover was requested. Returns a line for the log, or null when none was.</summary>
    public static string? Install()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable))) return null;
        if (_installed) return "character takeover: already installed";
        var loaded = AccessTools.Method("Coop.Core.Server.Services.Save.Handlers.SaveGameHandler:Handle_GameLoaded");
        var remove = AccessTools.Method("GameInterface.Services.MobileParties.Interfaces.MainPartyInterface:RemoveMainPartyInternal");
        if (loaded is null || remove is null)
        {
            Log.Warn("character takeover: this version of Coop does not have the expected methods; the player will be asked to make a new character");
            return "character takeover: not installed";
        }
        Harmony.Patch(loaded, postfix: new HarmonyMethod(typeof(CharacterTakeoverHook), nameof(AfterGameLoaded)));
        Harmony.Patch(remove, prefix: new HarmonyMethod(typeof(CharacterTakeoverHook), nameof(BeforeRemoveMainParty)));
        _installed = true;
        return "character takeover: requested; the save's character goes to the chosen player when the world loads";
    }

    public static void AfterGameLoaded(object __instance) => _saveHandler = __instance;

    public static void BeforeRemoveMainParty()
    {
        try
        {
            var main = MobileParty.MainParty;
            var hero = Hero.MainHero;
            // No main party with a clan: Coop removes nothing, and an earlier load already did the takeover.
            if (main?.ActualClan == null || hero?.Clan == null) return;

            var request = ReadRequest();
            if (request is null) return;
            var session = LoadedSession();
            var playersField = AccessTools.Field(typeof(CoopSession), "<Players>k__BackingField");
            if (session is null || playersField is null)
            {
                Log.Warn("character takeover: Coop's saved player list was not found; the player will be asked to make a new character");
                return;
            }

            var players = session.Players ?? Array.Empty<Player>();
            var heroId = "Hero_" + hero.StringId;
            var owner = players.FirstOrDefault(p => p?.HeroId == heroId);
            if (owner is null && players.Any(p => p?.ControllerId == request.Value.id))
            {
                Log.Warn("character takeover: the chosen player already has another character in this world; nothing changed");
                return;
            }

            if (!hero.IsPrisoner)
            {
                if (hero.PartyBelongedTo != main)
                {
                    Log.Warn($"character takeover: {hero.StringId} is not in the save's main party; nothing changed");
                    return;
                }
                Move(main, hero);
            }
            else Log.Info("character takeover: the hero was saved as a prisoner; Coop restores the captive, and the empty party's belongings are not kept");

            if (owner is null)
            {
                // Coop corrects the party, clan and character ids when it restores the player; only the hero has to match.
                var added = new Player(request.Value.id, heroId, "MobileParty_" + main.StringId, "Clan_" + hero.Clan.StringId,
                    "CharacterObject_" + hero.CharacterObject.StringId, "Clan_" + hero.Clan.StringId) { PlatformName = request.Value.name };
                var all = players.Concat(new[] { added }).ToArray();
                playersField.SetValue(session, all);
                PendingPlayers?.SetValue(_saveHandler, all);
            }
            Log.Info($"character takeover: {hero.StringId} is the chosen player's character");
        }
        catch (Exception ex)
        {
            Log.Warn("character takeover failed; stop the server without saving and import the save again: " + ex);
        }
    }

    // Coop up to 0.1.9 restores the players from the session its save handler keeps ("savedSession"). Later versions keep
    // the session only in their provider, and restore from the handler's own reference to its player list ("pendingPlayers").
    private static FieldInfo? PendingPlayers => _saveHandler is null ? null : AccessTools.DeclaredField(_saveHandler.GetType(), "pendingPlayers");

    private static CoopSession? LoadedSession()
    {
        if (_saveHandler is null) return null;
        var type = _saveHandler.GetType();
        if (AccessTools.DeclaredField(type, "savedSession") is { } saved) return saved.GetValue(_saveHandler) as CoopSession;
        // Without the list Coop restores from, adding the player to the session would change nothing.
        if (PendingPlayers is null) return null;
        return (AccessTools.DeclaredField(type, "coopSessionProvider")?.GetValue(_saveHandler) as ICoopSessionProvider)?.CoopSession as CoopSession;
    }

    private static (string id, string? name)? ReadRequest()
    {
        var path = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Log.Warn("character takeover: the request file is missing; nothing changed");
            return null;
        }
        var json = JObject.Parse(File.ReadAllText(path!));
        var id = (string?)json["controllerId"];
        if (string.IsNullOrEmpty(id))
        {
            Log.Warn("character takeover: the request names no player; nothing changed");
            return null;
        }
        return (id!, (string?)json["platformName"]);
    }

    private static void Move(MobileParty main, Hero hero)
    {
        var position = main.Position;
        var settlement = main.CurrentSettlement;
        var members = main.MemberRoster.GetTroopRoster().ToList();
        var prisoners = main.PrisonRoster.GetTroopRoster().ToList();
        var items = new ItemRoster();
        items.Add(main.ItemRoster);
        var scout = main.EffectiveScout;   // the leader when nobody is assigned
        var surgeon = main.EffectiveSurgeon;   // the leader when nobody is assigned
        var engineer = main.EffectiveEngineer;   // the leader when nobody is assigned
        var quartermaster = main.EffectiveQuartermaster;   // the leader when nobody is assigned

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
        if (scout != null && scout != hero && scout.PartyBelongedTo == party) party.SetPartyScout(scout);
        if (surgeon != null && surgeon != hero && surgeon.PartyBelongedTo == party) party.SetPartySurgeon(surgeon);
        if (engineer != null && engineer != hero && engineer.PartyBelongedTo == party) party.SetPartyEngineer(engineer);
        if (quartermaster != null && quartermaster != hero && quartermaster.PartyBelongedTo == party) party.SetPartyQuartermaster(quartermaster);
        if (settlement != null) EnterSettlementAction.ApplyForParty(party, settlement);

        Log.Info($"character takeover: moved {party.MemberRoster.TotalManCount} members, {party.PrisonRoster.TotalManCount} prisoners and "
               + $"{party.ItemRoster.Sum(i => i.Amount)} items from {main.StringId} into {party.StringId}");
    }

    private static void Empty(TroopRoster roster, List<TroopRosterElement> elements)
    {
        foreach (var e in elements) roster.AddToCounts(e.Character, -e.Number, false, -e.WoundedNumber, 0);
    }
}
