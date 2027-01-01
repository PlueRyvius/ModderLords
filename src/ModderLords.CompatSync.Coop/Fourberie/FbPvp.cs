using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Common;
using GameInterface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using HarmonyLib;
using LiteNetLib;
using ModderLords.CompatSync;
using ModderLords.CompatSync.Coop.Taom;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>
/// fourb-pvp: unless the host allows it (<see cref="FourberieCoopSettings"/>), the server refuses what one player does to
/// another through Fourberie, and tells the acting player. Every check runs on the server, where the action is carried out:
/// schemes and contracts in Fourberie's own code, everything else where a player's reported changes are applied.
/// </summary>
internal static class FbPvp
{
    private const string Rule = "Players cannot act against each other in Fourberie on this server: ";
    private static readonly int[] SchemeSlots = { 7, 8 };
    private static readonly FbPvpNotices Notices = new FbPvpNotices();
    private static readonly HashSet<string> Warned = new HashSet<string>(StringComparer.Ordinal);

    internal static MethodInfo? AbortScheme;
    internal static MethodInfo? ContractAborted;

    internal static bool Allowed => FourberieCoopSettings.PlayersMayActAgainstEachOther;

    // ---- whose is it ---------------------------------------------------------------------------------------------

    /// <summary>Every player's hero on this server, connected or not.</summary>
    private static List<Hero> Players()
    {
        var list = new List<Hero>(FbBooks.TestPlayers);
        if (ContainerProvider.TryResolve<IPlayerManager>(out var manager) && ContainerProvider.TryResolve<IObjectManager>(out var objects))
            foreach (var p in manager.Players.ToList())
                if (objects.TryGetObject<Hero>(p.HeroId, out var hero) && hero != null) list.Add(hero);
        return list;
    }

    private static bool IsAnothers(Hero actor, Hero? hero, Clan? clan) =>
        (hero != null || clan != null) && FbPvpRules.IsAnotherPlayers(actor.StringId, actor.Clan?.StringId, hero?.StringId, clan?.StringId,
            Players().Select(h => (h.StringId, h.Clan?.StringId)));

    internal static bool IsAnothers(Hero actor, Hero? target) => target != null && IsAnothers(actor, target, target.Clan);

    private static bool IsAnothers(Hero actor, Settlement? target) => target != null && IsAnothers(actor, null, target.OwnerClan);

    private static bool IsAnothers(Hero actor, MobileParty? target) =>
        target != null && (IsAnothers(actor, target.LeaderHero, target.ActualClan) || OthersFollowers(actor).Contains(target));

    private static bool IsAnothers(Hero actor, PartyBase? target) =>
        target != null && (target.IsSettlement ? IsAnothers(actor, target.Settlement) : IsAnothers(actor, target.MobileParty));

    /// <summary>The bandit parties following the other players, from their books.</summary>
    private static List<MobileParty> OthersFollowers(Hero actor) =>
        Players().Where(h => h != actor).SelectMany(h => (FbBooks.Peek(h.StringId, "_banditsFollowers") as IEnumerable)?.OfType<MobileParty>()
            ?? Enumerable.Empty<MobileParty>()).ToList();

    // ---- a player's reported changes (FbEffects) -------------------------------------------------------------------

    /// <summary>Null when this replayed call may go ahead; otherwise why not (the player has been told).</summary>
    internal static string? RefuseCall(Hero actor, MethodBase method, object? instance, object?[] values)
    {
        if (Allowed) return null;
        var type = method.DeclaringType;
        string? target = null;
        if (type == typeof(GiveGoldAction))
        {
            // Giver hero and party, then recipient hero and party. Money out of another player's purse or town is a
            // robbery. Paying another player is fine (Fourberie settles grudges that way) unless it buys their workshop.
            values = FbPvpRules.PaidForward(values);
            if (IsAnothers(actor, values[0] as Hero)) target = Name(values[0] as Hero);
            else if (values[1] is PartyBase giver && IsAnothers(actor, giver)) target = giver.Name?.ToString();
            else if (values[2] is Hero seller && values[4] is int price && IsAnothers(actor, seller) && IsWorkshopPrice(actor, seller, price))
            {
                Tell(actor, $"{Name(seller)}'s workshop was not bought, and you were not charged.");
                return Why;
            }
        }
        else if (type == typeof(KillCharacterAction)) target = IsAnothers(actor, values[0] as Hero) ? Name(values[0] as Hero) : null;
        else if (type == typeof(TakePrisonerAction)) target = values.OfType<Hero>().Where(h => IsAnothers(actor, h)).Select(Name).FirstOrDefault();
        else if (type == typeof(DestroyPartyAction)) target = values.OfType<MobileParty>().Where(p => IsAnothers(actor, p)).Select(p => p.Name?.ToString()).FirstOrDefault();
        else if (type == typeof(ChangeKingdomAction)) target = values[0] is Clan clan && IsAnothers(actor, null, clan) ? clan.Name?.ToString() : null;
        else if (type == typeof(Alley) && instance is Alley alley && IsAnothers(actor, alley.Owner))
        {
            Tell(actor, $"{alley.Name} belongs to {Name(alley.Owner)} and stays theirs.");
            return Why;
        }
        return target == null ? null : RefuseAgainst(actor, target);
    }

    /// <summary>The same for a lowered town, settlement or clan number (riot, sabotage, robbery, prison break).</summary>
    internal static string? RefuseDelta(Hero actor, object target, float amount)
    {
        if (Allowed || amount >= 0) return null;
        var settlement = target as Settlement ?? (target as Town)?.Settlement;
        if (settlement != null) return IsAnothers(actor, settlement) ? RefuseAgainst(actor, settlement.Name?.ToString() ?? "") : null;
        return target is Clan clan && IsAnothers(actor, null, clan) ? RefuseAgainst(actor, clan.Name?.ToString() ?? "") : null;
    }

    /// <summary>
    /// Fourberie's workshop purchase reaches the server only as the payment (Coop keeps the new owner on that PC), so it
    /// is known by its price: what one of the seller's workshops in the buyer's town costs here.
    /// </summary>
    private static bool IsWorkshopPrice(Hero buyer, Hero seller, int paid)
    {
        var town = buyer.CurrentSettlement ?? buyer.PartyBelongedTo?.CurrentSettlement;
        return town != null && seller.OwnedWorkshops.Any(w => w.Settlement == town
            && FbPvpRules.IsAbout(paid, Campaign.Current.Models.WorkshopModel.GetCostForPlayer(w)));
    }

    private const string Why = "the target is another player's, and the host has not allowed that";

    private static string RefuseAgainst(Hero actor, string target)
    {
        // One act arrives as several changes (a killing and its town's lost security): the first one names it.
        Tell(actor, $"what you did to {target} was not carried out.", "acts");
        return Why;
    }

    // ---- what a player's book says (FbBooks) -----------------------------------------------------------------------

    /// <summary>
    /// After a player's game changed their book: calls off a running scheme against another player and a contract on one,
    /// and takes followers that already follow another player back out. The corrected rows go back to the player.
    /// </summary>
    internal static void CheckBook(Hero actor, MobileParty? party)
    {
        if (Allowed) return;
        try
        {
            var key = actor.StringId;
            var heroes = FbBooks.Peek(key, "_stringHeroIdDico") as IDictionary<string, string>;
            var crimes = FbBooks.Peek(key, "_crimeValue") as IDictionary<int, int>;
            Hero? Named(string row) => heroes != null && heroes.TryGetValue(row, out var id) && id != null ? FbBooks.HeroFor(id) : null;

            foreach (var slot in SchemeSlots)
                if (crimes != null && FbPvpRules.IsHarmfulSchemeUnderWay(crimes, slot) && Named("victim" + slot) is { } victim && IsAnothers(actor, victim))
                    using (FbBooks.Enter(actor, party)) CallOff(actor, victim, slot);

            if (ContractAborted != null && Named("contractTarget") is { } target && IsAnothers(actor, target))
                using (FbBooks.Enter(actor, party))
                {
                    ContractAborted.Invoke(null, new object[] { false, 0 });
                    Tell(actor, $"the contract on {Name(target)}'s clan was cancelled.");
                }

            if (FbBooks.Peek(key, "_banditsFollowers") is ICollection<MobileParty> { Count: > 0 } mine && OthersFollowers(actor) is { Count: > 0 } others && mine.Intersect(others).Any())
                using (FbBooks.Enter(actor, party))
                {
                    if (FbBooks.Peek(key, "_banditsFollowers") is ICollection<MobileParty> live) FbPvpRules.RemoveTaken(live, others);
                    Tell(actor, "bandits who already follow another player did not join you.");
                }
        }
        catch (Exception ex) { WarnOnce("book check", ex); }
    }

    /// <summary>Inside the acting player's book.</summary>
    private static void CallOff(Hero actor, Hero victim, int slot)
    {
        AbortScheme!.Invoke(null, new object[] { slot });
        Tell(actor, $"your scheme against {Name(victim)} was called off.");
    }

    // ---- Fourberie's own server-run code -----------------------------------------------------------------------------

    /// <summary>FSchMain(slot): the moment a scheme happens. Catches one started while the host still allowed it.</summary>
    internal static bool SchemePrefix(int __0)
    {
        if (Allowed || ServerRelay.PlayerScope.CurrentHero is not { } actor) return true;
        try
        {
            if (FbBooks.Peek(actor.StringId, "_stringHeroIdDico") is not IDictionary<string, string> heroes
                || !heroes.TryGetValue("victim" + __0, out var id) || id == null || FbBooks.HeroFor(id) is not { } victim
                || !IsAnothers(actor, victim)) return true;
            if (FbBooks.Peek(actor.StringId, "_crimeValue") is IDictionary<int, int> crimes && !FbPvpRules.IsHarmfulScheme(crimes, __0)) return true;
            CallOff(actor, victim, __0);
            return false;
        }
        catch (Exception ex) { WarnOnce("scheme check", ex); return true; }
    }

    /// <summary>GetVictimHero: no contract is offered on another player's clan; Fourberie tries again another hour.</summary>
    internal static void ContractPostfix(ref Hero? __result)
    {
        if (Allowed || __result == null || ServerRelay.PlayerScope.CurrentHero is not { } actor) return;
        try { if (IsAnothers(actor, __result)) __result = null; }
        catch (Exception ex) { WarnOnce("contract check", ex); }
    }

    // ---- prison break ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Coop's server handler for a player's game asking to free a prisoner. Fourberie's prison break frees every hero in
    /// the dungeon that way, as an escape. The game's own prison break uses another Coop message, so it is not affected.
    /// </summary>
    internal static bool FreePrisonerPrefix(object __0)
    {
        if (Allowed) return true;
        try
        {
            var payload = Traverse.Create(__0);
            var what = Traverse.Create(Member(payload, "What"));
            if (Member(what, "Detail") is not EndCaptivityDetail.ReleasedAfterEscape) return true;
            if (Member(payload, "Who") is not NetPeer peer || Member(what, "PrisonerId") is not string id) return true;
            if (!ContainerProvider.TryResolve<IPlayerManager>(out var players) || !players.TryGetPlayer(peer, out var player) || player == null) return true;
            if (!ContainerProvider.TryResolve<IObjectManager>(out var objects) || !objects.TryGetObject<Hero>(id, out var prisoner) || prisoner == null) return true;
            if (PlayerHeroes.HeroFor(player.HeroId) is not { } actor) return true;
            var captor = prisoner.PartyBelongedToAsPrisoner;
            var prison = captor?.Settlement ?? captor?.MobileParty?.CurrentSettlement;
            if (!IsAnothers(actor, prison)) return true;
            GameThread.RunSafe(() => RefuseAgainst(actor, prison!.Name?.ToString() ?? ""), false, "ModderLords Fourberie prison break");
            return false;
        }
        catch (Exception ex) { WarnOnce("prison break check", ex); return true; }
    }

    private static object? Member(Traverse on, string name) =>
        on.Property(name) is { } p && p.PropertyExists() ? p.GetValue() : on.Field(name).GetValue();

    // ---- telling the player --------------------------------------------------------------------------------------------

    private static string Name(Hero? hero) => hero?.Name?.ToString() ?? "another player";

    /// <summary>One line to the acting player, through the notice forwarder (it sends what is shown while they stand in as the player).</summary>
    private static void Tell(Hero actor, string what, string? sameAs = null)
    {
        var text = Rule + what;
        if (!Notices.ShouldSay(actor.StringId, sameAs ?? text, DateTime.UtcNow)) return;
        Log.Info($"{FourberieLayer.Tag}pvp: told {actor.StringId}: {what}");
        var running = TaomActions.Running;
        TaomActions.Running = false;
        try
        {
            using (ReferenceEquals(ServerRelay.PlayerScope.CurrentHero, actor) ? null : new ServerRelay.PlayerScope(actor, actor.PartyBelongedTo))
                InformationManager.DisplayMessage(new InformationMessage(text, Colors.Red));
        }
        finally { TaomActions.Running = running; }
    }

    private static void WarnOnce(string what, Exception ex)
    {
        if (Warned.Add(what)) Log.Warn($"{FourberieLayer.Tag}pvp: {what} failed: {ex.GetBaseException().Message}");
    }
}

internal sealed class FbPvpComponent : IFbComponent
{
    private const string Owner = "ModderLords.Fourberie.Pvp";
    private const string CaptivityHandler = "GameInterface.Services.PlayerCaptivityService.Handlers.PlayerCaptivityServerHandler";

    public string Id => "pvp";

    public string? SkipReason(FbContext context) => null;

    public string Install(FbContext context)
    {
        StaticSettingsSource.Own.Add((typeof(FourberieCoopSettings), FourberieLayer.ModuleId));
        if (!context.IsServer) return "the server decides";

        var h = new Harmony(Owner);
        var missing = new List<string>();
        void Patch(MethodBase? m, string what, string? prefix, string? postfix = null)
        {
            try
            {
                if (m == null) throw new MissingMethodException("not found");
                h.Patch(m, prefix == null ? null : new HarmonyMethod(typeof(FbPvp), prefix), postfix == null ? null : new HarmonyMethod(typeof(FbPvp), postfix));
            }
            catch (Exception ex) { missing.Add(what + " (" + ex.GetBaseException().Message + ")"); }
        }

        FbPvp.AbortScheme = context.Method(FbFields.Behavior, "AbortScheme", 1);
        FbPvp.ContractAborted = context.Method("Fourberie.FourbContractBehavior", "ContractAborted", 2);
        Patch(FbPvp.AbortScheme == null ? null : context.Method(FbFields.Behavior, "FSchMain", 1), "schemes", nameof(FbPvp.SchemePrefix));
        Patch(context.Method("Fourberie.FourbContractBehavior", "GetVictimHero", 1), "contracts", null, nameof(FbPvp.ContractPostfix));
        Patch(AccessTools.Method(typeof(IPlayerManager).Assembly.GetType(CaptivityHandler), "Handle_NetworkEndCaptivityAttempted"), "prison breaks", nameof(FbPvp.FreePrisonerPrefix));
        if (missing.Count > 0) Log.Warn(FourberieLayer.Tag + "pvp: not guarded: " + string.Join(", ", missing));
        return "players acting against each other is refused here unless the host allows it (Mod settings tab)";
    }
}
