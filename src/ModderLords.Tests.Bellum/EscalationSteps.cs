using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Settlements;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for what Bellum 1.5.9 began to ask "the player" (the module's Escalations, Restitution and PlayerRulers): a
/// conspiracy or feud that comes to a head, fiefs demanded back after a civil war, and an exchange of prisoners. Each
/// sets the matter up, runs Bellum's own round for it, and fails if Bellum settled it without the player.
/// </summary>
public static class EscalationSteps
{
    private const string B = "BellumCivile.Behaviors.";

    public static void Register()
    {
        InGameTests.Register("bellum.conspiracy", StepSide.Server, Conspiracy);
        InGameTests.Register("bellum.conspiracyGone", StepSide.Server, ConspiracyGone);
        InGameTests.Register("bellum.playerFeud", StepSide.Server, PlayerFeud);
        InGameTests.Register("bellum.feudGone", StepSide.Server, FeudGone);
        InGameTests.Register("bellum.restitution", StepSide.Server, Restitution);
        InGameTests.Register("bellum.fiefRealm", StepSide.Any, FiefRealm);
        InGameTests.Register("bellum.exchangeVote", StepSide.Server, ExchangeVote);
        InGameTests.Register("bellum.exchangeEnvoy", StepSide.Server, ExchangeEnvoy);
        InGameTests.Register("bellum.freed", StepSide.Any, Freed);
    }

    private static object Behavior(string name)
    {
        var type = FindType(B + name) ?? throw new StepFailedException($"Bellum has no {name}");
        return typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null)
               ?? throw new StepFailedException($"Bellum's {name} is not running");
    }

    private static object? Call(object on, string method, params object?[] args)
    {
        var type = on as Type ?? on.GetType();
        var m = type.GetMethods(Any).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length)
                ?? throw new StepFailedException($"Bellum has no {type.Name}.{method} taking {args.Length} arguments (these tests need Bellum 1.5.9 or later)");
        return m.Invoke(m.IsStatic ? null : on, args);
    }

    private static object? Get(object o, string member) => o.GetType().GetField(member, Any)?.GetValue(o) ?? o.GetType().GetProperty(member, Any)?.GetValue(o);

    private static void Set(object o, string member, object? value)
    {
        if (o.GetType().GetField(member, Any) is { } field) field.SetValue(o, value);
        else (o.GetType().GetProperty(member, Any) ?? throw new StepFailedException($"{o.GetType().Name} has no {member}")).SetValue(o, value);
    }

    private static Kingdom Realm(StepContext ctx, string arg = "kingdom") => KingdomById(ctx.Arg(arg)) ?? throw new StepFailedException($"no kingdom '{ctx.Arg(arg)}'");

    private static int Waiting() => (FindType("BellumCivileCoopCompat.Prompts")?.GetProperty("Waiting", Any)?.GetValue(null) as ICollection)?.Count
                                    ?? throw new StepFailedException("the compat module has no prompts");

    private static List<object> Factions(Kingdom realm) => ((IEnumerable)Get(Behavior("FactionManagerBehavior"), "_activeFactions")!).Cast<object>()
        .Where(f => Get(f, "ParentKingdom") == realm).ToList();

    // ---- a conspiracy ----------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c> leads the conspiracy bellum.factionIn made in realm <c>kingdom</c> (its leader:
    /// <c>leader</c>), its discontent is at its height, and Bellum's day passes for it. The player must be asked and nothing settled.
    /// </summary>
    private static IEnumerable<StepWait?> Conspiracy(StepContext ctx)
    {
        var realm = Realm(ctx);
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var faction = Factions(realm).FirstOrDefault(f => (Get(f, "Leader") as Clan)?.StringId == ctx.Arg("leader") && Get(f, "IsIdeology") is not true) ?? throw new StepFailedException("no such faction");
        var members = (IList)Get(faction, "Members")!;
        if (!members.Contains(mine)) faction.GetType().GetMethod("AddMember", Any, null, new[] { typeof(Clan) }, null)!.Invoke(faction, new object[] { mine });
        Set(faction, "Leader", mine);
        Set(faction, "Discontent", 100f);
        ctx.Assert(Get(faction, "AwaitingPlayerEscalation") is true, "Bellum does not wait for the player to answer: "
            + string.Join(", ", new[] { "Discontent", "Leader", "Type", "IsIdeology", "IsGrandCoalition", "IsJudgmentResistance", "IsCommittedCrownChallenge", "HasTrackedRebelKingdom" }
                .Select(n => n + " " + (Get(faction, n) is Clan c ? c.StringId : Get(faction, n))))
            + $", a house: {FindType("BellumCivileCoopCompat.PlayerHouses")?.GetMethod("IsHouse", Any)?.Invoke(null, new object[] { mine })}, leader {mine.Leader?.StringId}");
        var before = Waiting();
        Call(faction, "DailyTick");
        ctx.Assert(Factions(realm).Contains(faction) && Get(faction, "IsUltimatumPending") is false && Get(faction, "HasTrackedRebelKingdom") is false,
            "Bellum issued the player's ultimatum for them");
        ctx.Assert(Waiting() == before + 1, "the player was not asked");
        ctx.Report("value", mine.StringId);
        yield break;
    }

    /// <summary>Server: waits until no conspiracy in realm <c>kingdom</c> is led by house <c>clan</c>, and none of its houses rose for it.</summary>
    private static IEnumerable<StepWait?> ConspiracyGone(StepContext ctx)
    {
        var realm = Realm(ctx);
        yield return ctx.Until(() => !Factions(realm).Any(f => (Get(f, "Leader") as Clan)?.StringId == ctx.Arg("clan") && Get(f, "IsIdeology") is not true), "the conspiracy to end", TimeSpan.FromSeconds(30));
        ctx.Assert(Clan.All.First(c => c.StringId == ctx.Arg("clan")).Kingdom == realm, "the player's house rose against the realm");
        ctx.Report("value", "gone");
    }

    // ---- a feud ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c>'s house, in realm <c>kingdom</c>, has a claim on another lord's fief and feuds over it,
    /// pressed until it comes to a head (not with <c>press</c> false). The player must be asked, and no petition filed for them. Reports the feud (value).
    /// </summary>
    private static IEnumerable<StepWait?> PlayerFeud(StepContext ctx)
    {
        var realm = Realm(ctx);
        var mine = ctx.HasArg("clan") ? Clan.All.First(c => c.StringId == ctx.Arg("clan")) : HeroNames.Single(ctx.Arg("heroName")).Clan;
        var feuds = Behavior("ClaimFeudBehavior");
        var titles = Behavior("FeudalTitleBehavior");
        var fabrication = Behavior("FeudalClaimFabricationBehavior");
        var fiefs = realm.Settlements.Where(s => (s.IsCastle || s.IsTown) && s.OwnerClan is { } o && o != mine && o != realm.RulingClan && !o.IsMinorFaction)
            .OrderBy(s => s.IsTown ? 1 : 0).ThenBy(s => s.StringId).ToList();
        object? record = null;
        foreach (var fief in fiefs)
        {
            var title = Call(FindType("BellumCivile.CheatCommands")!, "ResolveFeudalTitleForDebug", titles, fief.StringId);
            if (title == null) continue;
            var fab = new object?[] { mine, title, false, null, null };
            if (Call(fabrication, "TryStartFabrication", fab) is not true) { ctx.Log($"{fief.StringId}: {fab[4]}"); continue; }
            Call(fabrication, "DebugAdvanceFabrication", mine, 1f, null);
            var report = new object?[] { mine, null };
            var started = Call(feuds, "TryForceStartFeud", report) is true;
            ctx.Log($"{fief.StringId}: {report[1]}");
            if (!started) continue;
            record = ((IEnumerable)Call(feuds, "GetActiveFeuds")!).Cast<object>().FirstOrDefault(r => Get(r, "ClaimantClanId") as string == mine.StringId);
            break;
        }
        if (record == null) throw new StepFailedException($"{mine.StringId} could press no claim in {realm.StringId}");
        if (ctx.Arg("press", "true") == "false")
        {
            ctx.Report("value", Get(record, "RecordId") as string ?? "");
            yield break;
        }
        Call(record, "SetPressure", 100f);
        var before = Waiting();
        var push = new object?[] { mine, 1f, null };
        Call(feuds, "TryAdvanceFeudPressure", push);
        ctx.Log($"pressed: {push[2]}");
        ctx.Assert(Get(record, "State")?.ToString() == "Agitating", $"Bellum settled the player's feud for them ({Get(record, "State")})");
        ctx.Assert(Waiting() == before + 1, "the player was not asked");
        ctx.Report("value", Get(record, "RecordId") as string ?? "");
        yield break;
    }

    /// <summary>Server: waits until feud <c>id</c> is set aside.</summary>
    private static IEnumerable<StepWait?> FeudGone(StepContext ctx)
    {
        bool Open() => ((IEnumerable)Call(Behavior("ClaimFeudBehavior"), "GetActiveFeuds")!).Cast<object>().Any(r => Get(r, "RecordId") as string == ctx.Arg("id"));
        yield return ctx.Until(() => !Open(), "the feud to be set aside", TimeSpan.FromSeconds(30));
        ctx.Report("value", "gone");
    }

    // ---- fiefs demanded back ---------------------------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c>, who rules a realm, holds a castle taken from rebels of a lords' realm that has since
    /// reunited, and Bellum goes through its demands, as it does each hour. The player must be asked and still hold it.
    /// Reports the castle (value) and the realm that wants it (crown).
    /// </summary>
    private static IEnumerable<StepWait?> Restitution(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var realm = hero.Clan.Kingdom ?? throw new StepFailedException("the player is in no realm");
        ctx.Assert(realm.Leader == hero, "the player does not rule their realm");
        var fief = Settlement.All.Where(s => s.IsCastle && s.SiegeEvent == null && s.OwnerClan is { } o && !o.IsMinorFaction && o.Leader?.IsAlive == true && o.Kingdom is { } k && k != realm
                && !k.IsEliminated && !HasPlayers(k) && !k.IsAtWarWith(realm) && !k.StringId.Contains("_rebels") && o.Settlements.Count(x => x.IsTown || x.IsCastle) > 1)
            .OrderBy(s => s.StringId).FirstOrDefault() ?? throw new StepFailedException("no castle to hold");
        var house = fief.OwnerClan;
        var crown = house.Kingdom;
        ChangeOwnerOfSettlementAction.ApplyByDefault(hero, fief);
        yield return ctx.Until(() => fief.OwnerClan == hero.Clan, $"{fief.StringId} to be the player's", TimeSpan.FromSeconds(30));

        // The rebels are gone by now; Bellum only asks whether they are.
        var rebel = (Kingdom)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(Kingdom));
        (typeof(Kingdom).GetField("_isEliminated", Any) ?? throw new StepFailedException("Kingdom has no _isEliminated")).SetValue(rebel, true);
        var demandType = FindType("BellumCivile.CivilWarRestitutionDemand") ?? throw new StepFailedException("Bellum has no CivilWarRestitutionDemand (this test needs 1.5.9 or later)");
        var demand = Activator.CreateInstance(demandType)!;
        Set(demand, "Rebel", rebel);
        Set(demand, "Crown", crown);
        Set(demand, "Occupier", realm);
        ((IList)Get(demand, "Holdings")!).Add(Activator.CreateInstance(FindType("BellumCivile.WarScoreFiefSnapshotRecord")!, fief.StringId, crown.StringId, house.StringId, false, true));
        var war = Behavior("CivilWarResolutionBehavior");
        var demands = (IList)Get(war, "_restitutionDemands")!;
        demands.Add(demand);
        var before = Waiting();
        Call(war, "ProcessForeignRestitution");
        ctx.Assert(demands.Contains(demand) && fief.OwnerClan == hero.Clan && !crown.IsAtWarWith(realm), "Bellum answered the demand for the player");
        ctx.Assert(Waiting() == before + 1, "the player was not asked");
        ctx.Log($"{crown.StringId} demands {fief.StringId} for {house.StringId}");
        ctx.Report("value", fief.StringId);
        ctx.Report("crown", crown.StringId);
    }

    /// <summary>Either side: waits until settlement <c>fief</c> is held in realm <c>expect</c>.</summary>
    private static IEnumerable<StepWait?> FiefRealm(StepContext ctx)
    {
        var fief = Settlement.Find(ctx.Arg("fief")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("fief")}'");
        yield return ctx.Until(() => fief.OwnerClan?.Kingdom?.StringId == ctx.Arg("expect"), $"{fief.StringId} to be in {ctx.Arg("expect")}", TimeSpan.FromSeconds(30));
        ctx.Report("value", fief.OwnerClan!.Kingdom.StringId);
    }

    // ---- an exchange of prisoners ----------------------------------------------------------------------------------

    /// <summary>
    /// Server: realm <c>kingdom</c>, at war with realm <c>target</c>, votes on offering its ruler an exchange of prisoners.
    /// Each realm holds a lord of the other. With <c>carried</c>, the vote is over and the offer goes out: the game settles a
    /// vote at once in a realm with no player. Reports the lords (ours: of <c>kingdom</c>; theirs: of <c>target</c>).
    /// </summary>
    private static IEnumerable<StepWait?> ExchangeVote(StepContext ctx)
    {
        var realm = Realm(ctx);
        var mine = Realm(ctx, "target");
        ctx.Assert(realm.IsAtWarWith(mine), "the realms are not at war");
        Hero Capture(Kingdom from, Kingdom by)
        {
            var hold = by.Settlements.Where(s => s.IsFortification && s.SiegeEvent == null).OrderBy(s => s.StringId).FirstOrDefault() ?? throw new StepFailedException($"{by.StringId} has no hold");
            var lord = from.Clans.Where(c => !c.IsMinorFaction && !c.IsUnderMercenaryService).SelectMany(c => c.Heroes)
                .Where(h => h.IsLord && h.IsAlive && h.IsActive && !h.IsPrisoner && !h.IsChild && h.Clan.Leader != h && h.PartyBelongedTo?.MapEvent == null && h.PartyBelongedTo?.LeaderHero != h && h.GovernorOf == null)
                .OrderBy(h => h.StringId).FirstOrDefault() ?? throw new StepFailedException($"no lord of {from.StringId} to capture");
            TakePrisonerAction.Apply(hold.Party, lord);
            return lord;
        }
        var ours = Capture(realm, mine);
        var theirs = Capture(mine, realm);
        yield return ctx.Until(() => ours.IsPrisoner && theirs.IsPrisoner, "both lords to be captive", TimeSpan.FromSeconds(30));

        var planType = FindType("BellumCivile.PrisonerExchange") ?? throw new StepFailedException("Bellum has no PrisonerExchange (this test needs 1.5.9 or later)");
        object? Plan() => Call(planType, "Read", realm, mine, 1);
        ctx.Assert(Plan() != null, $"Bellum sees no exchange of {ours.StringId} and {theirs.StringId}");

        var liberty = Factions(realm).FirstOrDefault(f => Get(f, "Type")?.ToString() == "Liberty");
        if (liberty == null)
        {
            var args = new object?[] { new List<string> { realm.StringId, "Liberty" }, null };
            liberty = Call(FindType("BellumCivile.CheatCommands")!, "CreateFactionFromArgs", args) ?? throw new StepFailedException($"{realm.StringId}: {args[1]}");
        }
        var sponsor = ((IEnumerable)Get(liberty, "Members")!).Cast<Clan>().FirstOrDefault(c => c.Kingdom == realm && !c.IsMinorFaction && !c.IsUnderMercenaryService && c.Leader != null)
                      ?? throw new StepFailedException("the faction has no member to propose it");
        var now = CampaignTime.Now.ToDays;
        var court = Behavior("CourtAgendaBehavior");
        var agenda = Activator.CreateInstance(FindType("BellumCivile.CourtAgendaRecord")!)!;
        var objective = Activator.CreateInstance(FindType("BellumCivile.CourtObjectiveRecord")!)!;
        var exchange = Activator.CreateInstance(FindType("BellumCivile.CourtExchangeRecord")!)!;
        Set(objective, "Kind", "court_prisoner_exchange");
        Set(objective, "ActionId", "court_prisoner_exchange");
        Set(objective, "TargetId", mine.StringId);
        Set(objective, "DeadlineDay", now + 40);
        Set(exchange, "Target", mine);
        Set(agenda, "Realm", realm);
        Set(agenda, "Faction", liberty);
        Set(agenda, "Sponsor", sponsor);
        Set(agenda, "IntegrationId", "harness-exchange");
        Set(agenda, "ObjectiveData", objective);
        Set(agenda, "Exchange", exchange);
        Set(agenda, "SessionDate", CampaignTime.Now - CampaignTime.Days(2));
        Set(agenda, "VoteDate", CampaignTime.Now - CampaignTime.Days(1));
        var carried = ctx.HasArg("carried");
        Set(exchange, "Approved", carried);
        Set(agenda, "State", Enum.Parse(FindType("BellumCivile.CourtAgendaState")!, carried ? "Voting" : "Deliberating"));
        ((IList)Get(court, "_agendas")!).Add(agenda);
        ctx.State["bellum.exchange"] = agenda;
        if (!carried) Call(court, "AdvanceExchange", agenda);
        ctx.Assert(carried || realm.UnresolvedDecisions.Any(d => d.GetType().Name == "PrisonerExchangeDecision"), $"Bellum called no vote ({Get(agenda, "State")}, {Get(agenda, "CancellationReason")})");
        ctx.Log($"{sponsor.StringId} proposes to exchange {theirs.StringId} for {ours.StringId}");
        ctx.Report("ours", ours.StringId);
        ctx.Report("theirs", theirs.StringId);
        ctx.Report("value", sponsor.StringId);
    }

    /// <summary>
    /// Server: Bellum goes through its agenda twice with the offer of bellum.exchangeVote out. The envoy must wait for the
    /// player ruler's own answer, and the player be asked.
    /// </summary>
    private static IEnumerable<StepWait?> ExchangeEnvoy(StepContext ctx)
    {
        var agenda = ctx.State.TryGetValue("bellum.exchange", out var kept) && kept != null ? kept : throw new StepFailedException("no exchange vote was made");
        var court = Behavior("CourtAgendaBehavior");
        var before = Waiting();
        for (var i = 0; i < 2; i++) Call(court, "AdvanceExchange", agenda);
        ctx.Assert(Get(agenda, "State")?.ToString() == "Voting", $"Bellum answered the envoy for the player ({Get(agenda, "State")}, {Get(agenda, "CancellationReason")})");
        SetTime(ctx, play: true);
        try { yield return ctx.Until(() => Waiting() > before, "the envoy to reach the player", TimeSpan.FromSeconds(ctx.ArgInt("timeoutSeconds", 60))); }
        finally { SetTime(ctx, play: false); }
        ctx.Report("value", "asked");
    }

    /// <summary>Either side: waits until heroes <c>a</c> and <c>b</c> are free.</summary>
    private static IEnumerable<StepWait?> Freed(StepContext ctx)
    {
        var heroes = new[] { ctx.Arg("a"), ctx.Arg("b") }.Select(id => Hero.FindFirst(h => h.StringId == id) ?? throw new StepFailedException($"no hero '{id}'")).ToList();
        yield return ctx.Until(() => heroes.All(h => !h.IsPrisoner), "both lords to be freed", TimeSpan.FromSeconds(30));
        ctx.Report("value", "free");
    }
}
