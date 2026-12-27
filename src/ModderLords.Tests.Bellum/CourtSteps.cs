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
/// Steps for the kingdom screen's buttons that did nothing for a Coop player (the module's RemoteCalls, 1.16.0) and for the
/// court of a realm a player rules (CourtRulers): a councillor's work, the Crown's sponsorship, abdication, giving a fief
/// back, a non-aggression pact and a defensive pact.
/// </summary>
public static class CourtSteps
{
    private const string B = "BellumCivile.Behaviors.";

    public static void Register()
    {
        InGameTests.Register("bellum.seat", StepSide.Server, Seat);
        InGameTests.Register("bellum.councilWork", StepSide.Any, CouncilWork);
        InGameTests.Register("bellum.courtDue", StepSide.Server, CourtDue);
        InGameTests.Register("bellum.courtOpen", StepSide.Any, CourtOpen);
        InGameTests.Register("bellum.sponsor", StepSide.Client, Sponsor);
        InGameTests.Register("bellum.sponsored", StepSide.Any, Sponsored);
        InGameTests.Register("bellum.abdicate", StepSide.Client, Abdicate);
        InGameTests.Register("bellum.giveBack", StepSide.Client, GiveBack);
        InGameTests.Register("bellum.proposePact", StepSide.Client, ProposePact);
        InGameTests.Register("bellum.threat", StepSide.Server, Threat);
        InGameTests.Register("bellum.courtReview", StepSide.Server, CourtReview);
        InGameTests.Register("bellum.weaken", StepSide.Server, Weaken);
        InGameTests.Register("bellum.pactFoe", StepSide.Server, PactFoe);
        InGameTests.Register("bellum.joinPact", StepSide.Client, JoinPact);
        InGameTests.Register("bellum.convict", StepSide.Server, Convict);
        InGameTests.Register("bellum.secede", StepSide.Client, Secede);
        InGameTests.Register("bellum.endGrace", StepSide.Server, EndGrace);
        InGameTests.Register("bellum.leftRealm", StepSide.Any, LeftRealm);
    }

    private static object Behavior(string name)
    {
        var type = FindType(B + name) ?? throw new StepFailedException($"Bellum has no {name}");
        return typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null)
               ?? throw new StepFailedException($"Bellum's {name} is not running");
    }

    private static System.Reflection.MethodInfo Method(object on, string name, int count)
    {
        var type = on as Type ?? on.GetType();
        return type.GetMethods(Any).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count)
               ?? throw new StepFailedException($"Bellum has no {type.Name}.{name} taking {count} arguments");
    }

    private static object? Call(object on, string name, params object?[] args)
    {
        var method = Method(on, name, args.Length);
        return method.Invoke(method.IsStatic ? null : on, args);
    }

    private static object? Get(object o, string member) => o.GetType().GetField(member, Any)?.GetValue(o) ?? o.GetType().GetProperty(member, Any)?.GetValue(o);

    private static Kingdom Realm(StepContext ctx) => KingdomById(ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'");

    private static Kingdom MyRealm() => Clan.PlayerClan?.Kingdom ?? throw new StepFailedException("the player is in no realm");

    private static StepWait InRealm(StepContext ctx, bool ruling = false) =>
        ctx.Until(() => Clan.PlayerClan?.Kingdom is { } k && (!ruling || k.RulingClan == Clan.PlayerClan), ruling ? "the player to rule a realm here" : "the player to be in a realm here", TimeSpan.FromSeconds(30));

    // ---- the council -----------------------------------------------------------------------------------------------

    private static object Office(object council, string name) => Enum.Parse(Method(council, "GetOfficeRecord", 2).GetParameters()[1].ParameterType, name);

    /// <summary>
    /// Server: a lord takes council office <c>office</c> (default Marshal) in realm <c>kingdom</c>. Reports the house (value) and
    /// a work of that office other than the one it has (work).
    /// </summary>
    private static IEnumerable<StepWait?> Seat(StepContext ctx)
    {
        var realm = Realm(ctx);
        var council = Behavior("PrivyCouncilBehavior");
        var office = Office(council, ctx.Arg("office", "Marshal"));
        var holder = Call(council, "GetOfficeHolder", realm, office) as Clan;
        if (holder == null)
        {
            var candidate = ((IEnumerable)Call(council, "GetAppointmentCandidatesForVote", realm, office)!).Cast<Clan>().FirstOrDefault()
                            ?? throw new StepFailedException($"no house can be {office} of {realm.StringId}");
            ctx.Assert(Call(council, "TryAppointOffice", realm, office, candidate, false) is true, $"{candidate.StringId} could not be made {office}");
            holder = candidate;
        }
        var now = Get(Call(council, "GetOfficeRecord", realm, office)!, "AssignmentId") as string;
        var registry = FindType("BellumCivile.PrivyCouncilAssignmentRegistry") ?? FindType(B + "PrivyCouncilAssignmentRegistry")
            ?? throw new StepFailedException("Bellum has no council assignments");
        var other = ((IEnumerable)Call(registry, "GetAssignments", office)!).Cast<object>().Select(a => (string)Get(a, "Id")!)
            .FirstOrDefault(id => !string.Equals(id, now, StringComparison.OrdinalIgnoreCase)) ?? throw new StepFailedException($"{office} has one work only");
        ctx.Log($"{holder.StringId} is {office} of {realm.StringId}, at work on {now}; other work: {other}");
        ctx.Report("value", holder.StringId);
        ctx.Report("work", other);
        yield break;
    }

    /// <summary>Either side: waits until the holder of <c>office</c> in realm <c>kingdom</c> works on <c>expect</c>.</summary>
    private static IEnumerable<StepWait?> CouncilWork(StepContext ctx)
    {
        var realm = Realm(ctx);
        var council = Behavior("PrivyCouncilBehavior");
        var office = Office(council, ctx.Arg("office", "Marshal"));
        string Read() => Call(council, "GetOfficeRecord", realm, office) is { } record ? Get(record, "AssignmentId") as string ?? "" : "";
        yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"the {office}'s work to be {ctx.Arg("expect")} (it is {Read()})", TimeSpan.FromSeconds(60));
        ctx.Assert(Read() == ctx.Arg("expect"), $"the {office}'s work is {Read()}, expected {ctx.Arg("expect")}");
        ctx.Report("value", Read());
    }

    // ---- the court of a player's realm -----------------------------------------------------------------------------

    /// <summary>Server: the court term of realm <c>kingdom</c> ends now, so Bellum opens the next one as time passes.</summary>
    private static IEnumerable<StepWait?> CourtDue(StepContext ctx)
    {
        var realm = Realm(ctx);
        var terms = Get(Behavior("CourtAgendaBehavior"), "_nextTerms") as IDictionary<string, CampaignTime> ?? throw new StepFailedException("Bellum keeps no court terms");
        ctx.Log($"{realm.StringId}'s next term: {(terms.TryGetValue(realm.StringId, out var next) ? next.ToString() : "none")}");
        terms[realm.StringId] = CampaignTime.Now;
        yield break;
    }

    /// <summary>Either side: waits until a court term is open in realm <c>kingdom</c>, with its ruler's sponsorship still to be chosen.</summary>
    private static IEnumerable<StepWait?> CourtOpen(StepContext ctx)
    {
        var realm = Realm(ctx);
        var court = Behavior("CourtAgendaBehavior");
        string Read()
        {
            var until = Call(court, "GetCrownFavorExpiry", realm) is CampaignTime t ? t : CampaignTime.Zero;
            var owner = Get(court, "_crownOwners") is IDictionary owners && owners.Contains(realm.StringId) ? owners[realm.StringId] as string : "nobody";
            // Bellum keeps -1 (or -2) for a choice still to be made.
            var chosen = Get(court, "_crownFavor") is IDictionary favors && favors.Contains(realm.StringId) && Convert.ToInt32(favors[realm.StringId]) is not (-1 or -2);
            return (until > CampaignTime.Now ? "open" : "closed") + "|" + owner + "|" + (chosen ? "chosen" : "to choose");
        }
        var wanted = "open|" + realm.RulingClan.StringId + "|to choose";
        yield return ctx.Until(() => Read() == wanted, $"{realm.StringId}'s court term ({Read()})", TimeSpan.FromSeconds(50));
        var value = Read();
        ctx.Assert(value == wanted, $"{realm.StringId}'s court is {value}, expected {wanted}");
        ctx.Report("value", value);
    }

    /// <summary>Player, a ruler: sponsors a court faction of their realm, as the Factions tab's button does. Reports its kind.</summary>
    private static IEnumerable<StepWait?> Sponsor(StepContext ctx)
    {
        var realm = MyRealm();
        var court = Behavior("CourtAgendaBehavior");
        ctx.Assert(Call(court, "CanSelectCrownFavor", realm) is true, "the button is off: " + Call(court, "GetCrownFavorSelectionHint", realm));
        var faction = ((IEnumerable)Call(Behavior("FactionManagerBehavior"), "GetFactionsInKingdom", realm)!).Cast<object>()
            .FirstOrDefault(f => Get(f, "IsIdeology") is true && (Get(f, "Members") as ICollection)?.Count > 0) ?? throw new StepFailedException($"{realm.StringId} has no court faction with members");
        var kind = Convert.ToInt32(Get(faction, "Type"));
        Call(court, "TrySelectCrownFavor", realm, faction, Clan.PlayerClan, Hero.MainHero, Call(court, "GetCrownFavorExpiry", realm));
        ctx.Log($"sponsors {Get(faction, "Type")}");
        ctx.Report("value", kind);
        yield break;
    }

    /// <summary>Either side: waits until the Crown of realm <c>kingdom</c> sponsors court faction kind <c>expect</c>.</summary>
    private static IEnumerable<StepWait?> Sponsored(StepContext ctx)
    {
        var realm = Realm(ctx);
        var court = Behavior("CourtAgendaBehavior");
        string Read() => Get(court, "_crownFavor") is IDictionary favors && favors.Contains(realm.StringId) ? Convert.ToInt32(favors[realm.StringId]).ToString() : "none";
        yield return ctx.Until(() => Read() == ctx.Arg("expect"), $"{realm.StringId}'s Crown to sponsor {ctx.Arg("expect")}", TimeSpan.FromSeconds(60));
        ctx.Assert(Read() == ctx.Arg("expect"), $"{realm.StringId}'s Crown sponsors {Read()}, expected {ctx.Arg("expect")}");
        ctx.Report("value", Read());
    }

    /// <summary>Player, a ruler: abdicates as the kingdom screen does, for an heir or (an elective realm) an election. Reports which.</summary>
    private static IEnumerable<StepWait?> Abdicate(StepContext ctx)
    {
        yield return InRealm(ctx, ruling: true);
        var realm = MyRealm();
        var crowns = Behavior("CrownAccessionBehavior");
        if (Call(Behavior("ElectiveSuccessionBehavior"), "UsesElection", realm) is true)
        {
            ctx.Assert(Call(crowns, "BeginElectiveAbdication", realm) is true, "the screen would say the realm can't be left");
            ctx.Report("value", "election");
            yield break;
        }
        var preview = new object?[] { realm, null, null };
        ctx.Assert(Call(crowns, "TryPreviewAbdication", preview) is true, $"no abdication: {preview[2]}");
        ctx.Log($"heir: {(Get(preview[1]!, "Heir") as Hero)?.StringId ?? "none"}");
        ctx.Assert(Call(crowns, "ConfirmAbdication", preview[1], null) is true, "the screen would say the abdication failed");
        ctx.Report("value", "heir");
    }

    // ---- judgments and secession -----------------------------------------------------------------------------------

    /// <summary>Server: the council of player <c>heroName</c>'s realm convicts their house of treason, as Bellum does when that vote passes.</summary>
    private static IEnumerable<StepWait?> Convict(StepContext ctx)
    {
        var clan = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var realm = clan.Kingdom ?? throw new StepFailedException("the player is in no realm");
        ctx.Assert(Call(Behavior("IdeologyBehavior"), "TryResolvePlayerLegalExpulsionJudgment", realm, realm.RulingClan, clan) is true, "the player was not asked");
        ctx.Assert(clan.Kingdom == realm, "the player was cast out before they answered");
        ctx.Report("value", realm.StringId);
        yield break;
    }

    /// <summary>Player: leaves their realm and keeps their lands, as the kingdom screen's choice does.</summary>
    private static IEnumerable<StepWait?> Secede(StepContext ctx)
    {
        yield return InRealm(ctx);
        MyRealm();
        ctx.Assert(Call(Behavior("WarPeaceRevampBehavior"), "TryStartPlayerLandedSecession", new object?[] { null }) is true, "the screen would fall back to the game's own departure");
        yield break;
    }

    /// <summary>Server: ends the peace Bellum gives every realm at the start of a campaign (no rebellions for 84 days).</summary>
    private static IEnumerable<StepWait?> EndGrace(StepContext ctx)
    {
        var factions = Behavior("FactionManagerBehavior");
        (Get(factions, "_initialCivilWarGrace") as IDictionary ?? throw new StepFailedException("Bellum has no starting peace")).Clear();
        ctx.Assert(Call(factions, "HasCivilWarGrace", Realm(ctx)) is not true, "the realm is still pacified");
        yield break;
    }

    /// <summary>
    /// Either side: waits until player <c>heroName</c>'s house is out of realm <c>kingdom</c>, and alive. With <c>free</c> it
    /// must be in no realm; otherwise in one at war with the old. Reports the realm it is in.
    /// </summary>
    private static IEnumerable<StepWait?> LeftRealm(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var realm = Realm(ctx);
        bool Done() => hero.IsAlive && hero.Clan.Kingdom != realm && (ctx.HasArg("free") ? hero.Clan.Kingdom == null : hero.Clan.Kingdom?.IsAtWarWith(realm) == true);
        yield return ctx.Until(Done, $"{hero.Clan.StringId} to leave {realm.StringId}", TimeSpan.FromSeconds(60));
        ctx.Assert(Done(), $"{hero.Clan.StringId} is in {hero.Clan.Kingdom?.StringId ?? "no realm"}");
        ctx.Report("value", hero.Clan.Kingdom?.StringId ?? "none");
    }

    // ---- fiefs and pacts -------------------------------------------------------------------------------------------

    /// <summary>Player: gives their fief <c>fief</c> back to the realm, as the clan screen's button does.</summary>
    private static IEnumerable<StepWait?> GiveBack(StepContext ctx)
    {
        var fief = Settlement.Find(ctx.Arg("fief")) ?? throw new StepFailedException($"no settlement '{ctx.Arg("fief")}'");
        ctx.Assert(fief.OwnerClan == Clan.PlayerClan, $"{fief.StringId} is not the player's");
        ctx.Assert(Call(Behavior("FiefDeliberationBehavior"), "QueueRelinquishedSettlementVote", fief) is not false, "the screen would call the game's own vote");
        yield break;
    }

    /// <summary>Player: proposes a non-aggression pact with a realm Bellum allows it with. Reports that realm.</summary>
    private static IEnumerable<StepWait?> ProposePact(StepContext ctx)
    {
        var realm = MyRealm();
        var pacts = Behavior("VoluntaryPactProposalBehavior");
        var reasons = new List<string>();
        Kingdom? target = null;
        foreach (var other in Kingdom.All.Where(k => k != realm && !k.IsEliminated).OrderBy(k => k.StringId))
        {
            var ask = new object?[] { realm, other, Clan.PlayerClan, null };
            if (Call(pacts, "CanPropose", ask) is true) { target = other; break; }
            reasons.Add($"{other.StringId}: {ask[3]}");
        }
        if (target == null) throw new StepFailedException("no realm to propose a pact to: " + string.Join("; ", reasons));
        var eligible = FindType("BellumCivile.TreatyHostageEligibility") ?? FindType(B + "TreatyHostageEligibility") ?? throw new StepFailedException("Bellum has no TreatyHostageEligibility");
        var hostage = ((IEnumerable)Call(eligible, "GetCandidates", realm)!).Cast<object>().Select(c => Get(c, "Hero") as Hero).First(h => h != null && h != Hero.MainHero);
        var options = FindType("BellumCivile.BellumCivileOptions")!;
        var days = Convert.ToInt32(options.GetProperty("HostagePactMinimumDurationDays", Any)?.GetValue(null) ?? options.GetField("HostagePactMinimumDurationDays", Any)?.GetValue(null));
        ctx.Assert(Call(pacts, "TryCreateAndFile", realm, target, Clan.PlayerClan, hostage, days, 0, null) is true, "the screen would say the proposal failed");
        ctx.Log($"proposed to {target.StringId}, hostage {hostage!.StringId}, {days} days");
        ctx.Report("value", target.StringId);
        yield break;
    }

    /// <summary>Server: every realm but <c>kingdom</c> becomes a grave threat, so that a defensive pact against its neighbours may be proposed.</summary>
    private static IEnumerable<StepWait?> Threat(StepContext ctx)
    {
        var realm = Realm(ctx);
        var threats = Behavior("DefensivePactThreatBehavior");
        foreach (var other in Kingdom.All.Where(k => k != realm && !k.IsEliminated && !k.StringId.Contains("_rebels")))
        {
            Call(threats, "ApplyThreatEventOnce", "harness:" + Guid.NewGuid().ToString("N"), other, CampaignTime.Now.ToDays, 100d);
            ctx.Log($"{other.StringId}: threat {Call(threats, "GetThreat", other.StringId, CampaignTime.Now.ToDays):0}");
        }
        yield break;
    }

    /// <summary>Server: Bellum sorts the houses of player <c>heroName</c>'s realm into its court factions, as it does every day. Fails when it puts the player's in one.</summary>
    private static IEnumerable<StepWait?> CourtReview(StepContext ctx)
    {
        var clan = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var realm = clan.Kingdom ?? throw new StepFailedException("the player is in no realm");
        var manager = Behavior("FactionManagerBehavior");
        ctx.Assert(Call(manager, "GetIdeologicalFaction", clan) == null, "the player is in a court faction already");
        var review = Method(Behavior("IdeologyBehavior"), "ReviewCourtMembership", 4);
        var factions = Activator.CreateInstance(review.GetParameters()[2].ParameterType, Call(manager, "GetFactionsInKingdom", realm));
        review.Invoke(Behavior("IdeologyBehavior"), new[] { realm, manager, factions, true });
        ctx.Assert(Call(manager, "GetIdeologicalFaction", clan) == null, "Bellum put the player in a court faction");
        yield break;
    }

    /// <summary>
    /// Server: lords' houses leave realm <c>kingdom</c> for the strongest other realm until it has about half that realm's
    /// strength. Before the days pass: houses take their lands along, and Bellum then works out the frontiers again.
    /// </summary>
    private static IEnumerable<StepWait?> Weaken(StepContext ctx)
    {
        var realm = Realm(ctx);
        var mine = HeroNames.Single(ctx.Arg("heroName")).Clan;
        var foe = Kingdom.All.Where(k => k != realm && !k.IsEliminated && !k.StringId.Contains("_rebels")).OrderByDescending(k => k.CurrentTotalStrength).First();
        foreach (var clan in realm.Clans.Where(c => c != realm.RulingClan && !c.IsEliminated && !c.IsUnderMercenaryService && c.Leader?.IsAlive == true
                     && c != mine).OrderByDescending(c => c.CurrentTotalStrength).ToList())
        {
            if (realm.CurrentTotalStrength < foe.CurrentTotalStrength * 0.55f) break;
            ChangeKingdomAction.ApplyByJoinToKingdom(clan, foe, default, false);
            yield return ctx.Delay(TimeSpan.FromSeconds(1));
        }
        ctx.Log($"{realm.StringId} strength {realm.CurrentTotalStrength:0}, {foe.StringId} {foe.CurrentTotalStrength:0}");
        ctx.Assert(realm.CurrentTotalStrength < foe.CurrentTotalStrength * 0.7f, $"{realm.StringId} is still too strong");
        ctx.Report("value", foe.StringId);
    }

    /// <summary>
    /// Server: realm <c>kingdom</c> gets what Bellum wants of one that forms a defensive pact against the strongest other
    /// realm: it is at peace, its ruler dislikes the other's, and it is much the weaker. Reports that other realm.
    /// </summary>
    private static IEnumerable<StepWait?> PactFoe(StepContext ctx)
    {
        var realm = Realm(ctx);
        var peace = FindType("BellumCivile.BellumPeaceResolutionContext")?.GetMethod("RunBellumPeaceResolution", Any)
            ?? throw new StepFailedException("Bellum has no BellumPeaceResolutionContext.RunBellumPeaceResolution");
        foreach (var enemy in Kingdom.All.Where(k => k != realm && !k.IsEliminated && k.IsAtWarWith(realm)).ToList())
            peace.Invoke(null, new object[] { (Action)(() => MakePeaceAction.Apply(realm, enemy)) });
        yield return ctx.Until(() => !Kingdom.All.Any(k => k != realm && !k.IsEliminated && k.IsAtWarWith(realm)), $"{realm.StringId} to be at peace", TimeSpan.FromSeconds(30));
        var foe = Kingdom.All.Where(k => k != realm && !k.IsEliminated && !k.StringId.Contains("_rebels")).OrderByDescending(k => k.CurrentTotalStrength).First();
        ctx.Log($"{realm.StringId} strength {realm.CurrentTotalStrength:0}, {foe.StringId} {foe.CurrentTotalStrength:0}");
        ctx.Assert(realm.CurrentTotalStrength < foe.CurrentTotalStrength * 0.8f, $"{realm.StringId} is not much weaker than {foe.StringId}");
        var (a, b) = (realm.RulingClan.Leader, foe.RulingClan.Leader);
        ChangeRelationAction.ApplyRelationChangeBetweenHeroes(a, b, -40 - a.GetRelation(b), false);
        ctx.Log($"rulers' relation: {a.GetRelation(b)}");
        ctx.Report("value", foe.StringId);
    }

    /// <summary>Player: proposes a defensive pact against a realm the Diplomacy tab allows it against. Reports that realm.</summary>
    private static IEnumerable<StepWait?> JoinPact(StepContext ctx)
    {
        var realm = MyRealm();
        var pacts = Behavior("DefensivePactBehavior");
        // What the server just changed (peace, the rulers' relation) is on its way here.
        bool Ready() => Kingdom.All.Any(k => k != realm && !k.IsEliminated && Call(pacts, "Assess", realm, k) is { } a && Get(a, "IsEligible") is true);
        for (var i = 0; i < 40 && !Ready(); i++) yield return ctx.Delay(TimeSpan.FromSeconds(0.5));
        var seen = new List<string>();
        Kingdom? target = null;
        foreach (var other in Kingdom.All.Where(k => k != realm && !k.IsEliminated).OrderBy(k => k.StringId))
        {
            var assessment = Call(pacts, "Assess", realm, other);
            seen.Add(other.StringId + ": " + (assessment == null ? "still being assessed" : Get(assessment, "IsEligible") is true ? "eligible" : $"not eligible, threat {Get(assessment, "Threat"):0}"));
            if (assessment != null && Get(assessment, "IsEligible") is true) { target = other; break; }
        }
        ctx.Log(string.Join("; ", seen));
        if (target == null) throw new StepFailedException("no realm to form a defensive pact against: " + string.Join("; ", seen));
        ctx.Assert(Call(pacts, "TryFileJoinVote", Clan.PlayerClan, target, null) is true, "the screen would say the proposal failed");
        ctx.Report("value", target.StringId);
        yield break;
    }
}
