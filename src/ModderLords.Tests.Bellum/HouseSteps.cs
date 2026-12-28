using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Library;
using TaleWorlds.Localization;
using static ModderLords.Tests.Bellum.Steps;

namespace ModderLords.Tests.Bellum;

/// <summary>
/// Steps for a player's own house in Bellum: news told to it, its villages, its terms in a civil war, marriages offered to
/// it, and the regency after a player whose heir is a child (the module's News, Lordships, Terms, Weddings and Regencies).
/// </summary>
public static class HouseSteps
{
    private const string B = "BellumCivile.Behaviors.";
    private const string Module = "BellumCivileCoopCompat.";

    public static void Register()
    {
        InGameTests.Register("bellum.announce", StepSide.Server, Announce);
        InGameTests.Register("bellum.noNotice", StepSide.Client, NoNotice);
        InGameTests.Register("bellum.giveFief", StepSide.Server, GiveFief);
        InGameTests.Register("bellum.ageWar", StepSide.Server, AgeWar);
        InGameTests.Register("bellum.proposeTerms", StepSide.Client, ProposeTerms);
        InGameTests.Register("bellum.termsState", StepSide.Server, TermsState);
        InGameTests.Register("bellum.realmKind", StepSide.Any, RealmKind);
        InGameTests.Register("bellum.marriageOffer", StepSide.Server, MarriageOffer);
        InGameTests.Register("bellum.acceptMarriage", StepSide.Client, AcceptMarriage);
        InGameTests.Register("bellum.childHeir", StepSide.Server, ChildHeir);
        InGameTests.Register("bellum.playerDies", StepSide.Server, PlayerDies);
        InGameTests.Register("bellum.chooseRegent", StepSide.Client, ChooseRegent);
        InGameTests.Register("bellum.regency", StepSide.Any, Regency);
        InGameTests.Register("bellum.comeOfAge", StepSide.Server, ComeOfAge);
        InGameTests.Register("bellum.playedHero", StepSide.Client, PlayedHero);
    }

    private static object Behavior(string name)
    {
        var type = FindType(B + name) ?? throw new StepFailedException($"Bellum has no {name}");
        return typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null)
               ?? throw new StepFailedException($"Bellum's {name} is not running");
    }

    private static object? Get(object o, string member) => o.GetType().GetField(member, Any)?.GetValue(o) ?? o.GetType().GetProperty(member, Any)?.GetValue(o);

    private static Hero HeroOf(StepContext ctx, string arg = "heroId") =>
        Hero.FindFirst(h => h.StringId == ctx.Arg(arg)) ?? throw new StepFailedException($"no hero '{ctx.Arg(arg)}'");

    // ---- news ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: Bellum announces <c>text</c> about realm <c>kingdom</c>, or about a lords' realm at peace with every
    /// player's when none is given, the way its behaviours do (BellumCivileNotifications.Show).
    /// </summary>
    private static IEnumerable<StepWait?> Announce(StepContext ctx)
    {
        var realm = ctx.HasArg("kingdom") ? KingdomById(ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'")
            : Kingdom.All.Where(k => !k.IsEliminated && !k.Clans.Any(FeudSteps.IsPlayerClan)).OrderBy(k => k.StringId).First();
        var show = FindType("BellumCivile.BellumCivileNotifications")?.GetMethods(Any).FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length == 8 && m.GetParameters()[0].ParameterType == typeof(TextObject))
                   ?? throw new StepFailedException("Bellum has no BellumCivileNotifications.Show");
        show.Invoke(null, new object?[] { new TextObject(ctx.Arg("text")), Colors.Yellow, realm, null, null, null, false, false });
        ctx.Report("value", realm.StringId);
        yield break;
    }

    /// <summary>Player: no notice or news with <c>contains</c> has come. Run it after a later one arrived.</summary>
    private static IEnumerable<StepWait?> NoNotice(StepContext ctx)
    {
        var recent = FindType(Module + "Agency")?.GetProperty("Recent", Any)?.GetValue(null) as List<string> ?? throw new StepFailedException("the compat module has no Agency");
        ctx.Assert(!recent.Any(r => r.Contains(ctx.Arg("contains"))), "the player was told: " + ctx.Arg("contains"));
        yield break;
    }

    // ---- villages --------------------------------------------------------------------------------------------------

    /// <summary>Server: player <c>heroName</c>'s house is given a lord's castle that has villages. Reports the castle (value).</summary>
    private static IEnumerable<StepWait?> GiveFief(StepContext ctx)
    {
        var hero = HeroNames.Single(ctx.Arg("heroName"));
        var fief = Settlement.All.Where(s => s.IsCastle && s.SiegeEvent == null && s.BoundVillages.Count > 0 && s.OwnerClan is { } o && !o.IsMinorFaction && o.Kingdom is { } k && !k.Clans.Any(FeudSteps.IsPlayerClan)
                && !k.StringId.Contains("_rebels") && o.Settlements.Count(x => x.IsTown || x.IsCastle) > 1)
            .OrderBy(s => s.StringId).FirstOrDefault() ?? throw new StepFailedException("no castle to give");
        ChangeOwnerOfSettlementAction.ApplyByDefault(hero, fief);
        yield return ctx.Until(() => fief.OwnerClan == hero.Clan, $"{fief.StringId} to be the player's", Sync);
        ctx.Report("value", fief.StringId);
    }

    // ---- terms -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Player: puts terms with realm <c>enemy</c>, the other side of their realm's civil war, to their council, as the
    /// choice of terms on the kingdom screen does: a white peace, or with <c>concede</c> "yes" the enemy's victory.
    /// </summary>
    private static IEnumerable<StepWait?> ProposeTerms(StepContext ctx)
    {
        var mine = Clan.PlayerClan?.Kingdom ?? throw new StepFailedException("the player has no realm");
        var enemy = KingdomById(ctx.Arg("enemy")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("enemy")}'");
        var peace = Behavior("InternalPeaceSettlementBehavior");
        var identify = peace.GetType().GetMethods(Any).FirstOrDefault(m => m.Name == "TryIdentify" && m.GetParameters().Length == 4) ?? throw new StepFailedException("Bellum has no TryIdentify");
        var args = new object?[] { mine, enemy, null, null };
        yield return ctx.Until(() => identify.Invoke(identify.IsStatic ? null : peace, args) is true, "this PC to know the war is an internal one", TimeSpan.FromSeconds(30));
        peace.GetType().GetMethod("Propose", Any)!.Invoke(peace, new[] { mine, enemy, args[2], ctx.Arg("concede", "") == "yes" ? enemy.StringId : "" });
        ctx.Report("value", (string)args[2]!);
    }

    /// <summary>
    /// Server: the war between realms <c>a</c> and <c>b</c> began <c>days</c> ago. The game lets no kingdom propose peace to
    /// an enemy that would lose by it in a war's first 150 days, whatever the terms.
    /// </summary>
    private static IEnumerable<StepWait?> AgeWar(StepContext ctx)
    {
        var a = KingdomById(ctx.Arg("a")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("a")}'");
        var b = KingdomById(ctx.Arg("b")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("b")}'");
        ctx.Assert(a.IsAtWarWith(b), "they are not at war");
        var started = typeof(StanceLink).GetField("_warStartDate", Any) ?? throw new StepFailedException("the game has no StanceLink._warStartDate");
        started.SetValue(a.GetStanceWith(b), CampaignTime.DaysFromNow(-ctx.ArgInt("days", 200)));
        ctx.Report("value", a.GetStanceWith(b).WarStartDate.ElapsedDaysUntilNow.ToString("0"));
        yield break;
    }

    /// <summary>
    /// Server: what stands between realms <c>a</c> (whose council votes) and <c>b</c>: how Bellum classes the war, the
    /// votes open in <c>a</c> and the terms Bellum keeps for them. With <c>expect</c>, the class of war it must be.
    /// </summary>
    private static IEnumerable<StepWait?> TermsState(StepContext ctx)
    {
        var a = KingdomById(ctx.Arg("a")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("a")}'");
        var b = KingdomById(ctx.Arg("b")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("b")}'");
        var scores = Behavior("WarScoreBehavior");
        var war = scores.GetType().GetMethods(Any).First(m => m.Name == "GetActiveWar" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType == typeof(Kingdom)).Invoke(scores, new object[] { a, b });
        var kind = war == null ? "none" : Get(war, "ConflictType")?.ToString() ?? "?";
        var offers = Get(Behavior("InternalPeaceSettlementBehavior"), "_offerDecisions") as IDictionary;
        ctx.Log($"war {kind}; votes: {string.Join(", ", a.UnresolvedDecisions.Select(d => d.GetType().Name))}; terms kept: {string.Join(", ", offers?.Keys.Cast<string>() ?? new string[0])}; "
            + $"parley pending {(war == null ? "" : Get(war, "ParleyPending"))}; {a.StringId}: {string.Join(", ", a.Clans.Select(c => c.StringId))}");
        ctx.Assert(!ctx.HasArg("expect") || kind == ctx.Arg("expect"), $"Bellum classes the war as {kind}");
        ctx.Report("value", kind);
        yield break;
    }

    /// <summary>
    /// Either side: what Bellum takes realm <c>kingdom</c> for. <c>expect</c>: "rebels" (a civil war's temporary realm) or
    /// "feud" (a claim feud's, kept off the lists of realms). Coop's own id for it says neither (RealmIds).
    /// </summary>
    private static IEnumerable<StepWait?> RealmKind(StepContext ctx)
    {
        var realm = KingdomById(ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}'");
        var helper = FindType("BellumCivile.BellumKingdomVisibilityHelper")!;
        bool Is(string test) => helper.GetMethod(test, Any)!.Invoke(null, new object[] { realm }) is true;
        string Kind() => Is("IsCivilWarShell") ? "rebels" : Is("IsTemporaryFeudKingdom") && Is("ShouldHideFromKingdomLists") ? "feud" : "lasting";
        var until = DateTime.UtcNow.AddSeconds(30);   // a player's PC learns it with the server's next state
        while (Kind() != ctx.Arg("expect") && DateTime.UtcNow < until) yield return null;
        var asked = FindType(Module + "RealmIds")!.GetMethod("Of", Any)!.Invoke(null, new object[] { realm.StringId });
        ctx.Log($"{realm.StringId} is Bellum's {asked}: {Kind()}");
        ctx.Assert(Kind() == ctx.Arg("expect") && Is("IsTemporaryBellumKingdom"), $"Bellum takes {realm.StringId} for a {Kind()} realm");
        ctx.Report("value", asked?.ToString() ?? "");
    }

    // ---- marriages offered -----------------------------------------------------------------------------------------

    /// <summary>
    /// Server: lords' houses look for a match in player <c>heroName</c>'s house, as they do now and then, until one makes an
    /// offer. The player's house is made welcome first (relations). Reports the couple: value (of the player's house),
    /// other, house (where they are to live), dowry.
    /// </summary>
    private static IEnumerable<StepWait?> MarriageOffer(StepContext ctx)
    {
        var player = HeroNames.Single(ctx.Arg("heroName"));
        var weddings = FindType(Module + "Weddings") ?? throw new StepFailedException("the compat module offers no marriages");
        var consider = weddings.GetMethod("Consider", Any)!;
        ctx.Log($"{player.StringId}: {(player.IsFemale ? "woman" : "man")} of {player.Age:0.0}, {player.HeroState}");
        // Bellum weds nobody under 25, nor a woman over 41, and the harness's character may be either.
        if (player.Age < 26 || player.Age > 40) player.SetBirthDay(CampaignTime.YearsFromNow(-30));
        if (player.Clan.Renown < 6000) player.Clan.AddRenown(6000 - player.Clan.Renown, false);
        var made = "";
        for (var round = 0; round < 2 && made == ""; round++)
        {
            if (round == 1) player.SetBirthDay(CampaignTime.YearsFromNow(-30));
            var said = new List<string>();
            foreach (var clan in Clan.All.Where(c => !c.IsEliminated && !c.IsMinorFaction && !c.IsBanditFaction && c.Kingdom != null && c.Leader?.IsAlive == true && !FeudSteps.IsPlayerClan(c)).OrderBy(c => c.StringId))
            {
                CharacterRelationManager.SetHeroRelation(player, clan.Leader, 100);
                var what = (string)consider.Invoke(null, new object[] { clan, player })!;
                said.Add(what);
                if (what.StartsWith("offered")) { made = what; break; }
            }
            ctx.Log($"at {player.Age:0}, house of tier {player.Clan.Tier}: " + string.Join(", ", said.GroupBy(s => s).Select(g => $"{g.Key} x{g.Count()}")));
            if (made == "") ctx.Log(WhyNoMatch(player));
        }
        ctx.Assert(made != "", "no house made an offer");
        var ids = made.Substring("offered ".Length).Split(new[] { " to " }, StringSplitOptions.None);
        object? Record() => ((IEnumerable)Get(Behavior("PlayerMarriageAgreementBehavior"), "_agreements")!).Cast<object>()
            .FirstOrDefault(r => (Get(r, "Other") as Hero)?.StringId == ids[0] && (Get(r, "Player") as Hero)?.StringId == ids[1]);
        yield return ctx.Until(() => Record() != null, "the offer to go out", TimeSpan.FromSeconds(20));
        ctx.Report("value", ids[1]);
        ctx.Report("other", ids[0]);
        ctx.Report("house", ((Clan)Get(Record()!, "Destination")!).StringId);
        ctx.Report("dowry", Get(Record()!, "Dowry")!.ToString());
    }

    // Bellum's own reasons for turning each pairing with the player's house down, counted.
    private static string WhyNoMatch(Hero player)
    {
        var helper = FindType(B + "BellumMarriageStrategyHelper")!;
        var contextType = helper.GetNestedType("EvaluationContext", Any)!;
        MethodInfo Of(Type type, string name, int count) => type.GetMethods(Any).First(m => m.Name == name && m.GetParameters().Length == count);
        var manager = Behavior("FactionManagerBehavior");
        var reasons = new List<string>();
        // The module's own scope: with Coop's alone the module still keeps the player's house out of Bellum's matchmaking.
        using ((IDisposable)FindType(Module + "AsPlayer")!.GetMethod("Enter", Any)!.Invoke(null, new object[] { player })!)
        {
            var ctor = contextType.GetConstructors(Any).First(c => c.GetParameters().Length > 1);
            var context = ctor.Invoke(ctor.GetParameters().Select((p, i) => i == 0 ? manager : i == 1 ? true : p.DefaultValue).ToArray());
            foreach (var suitor in Hero.AllAliveHeroes.Where(h => h.IsLord && !h.IsChild && h.Spouse == null && h.IsFemale != player.IsFemale && h.Clan is { IsMinorFaction: false, Kingdom: not null }).ToList())
            {
                var alone = Of(helper, "GetOfferParticipantRejectionReason", 3).Invoke(null, new object[] { suitor, false, false })!.ToString();
                if (alone != "None") { reasons.Add("suitor " + alone); continue; }
                var own = Of(helper, "GetOfferParticipantRejectionReason", 3).Invoke(null, new object[] { player, true, false })!.ToString();
                if (own != "None") { reasons.Add("player " + own); continue; }
                var pair = Of(helper, "GetPairRejectionReason", 5).Invoke(null, new[] { suitor, player, manager, true, (object)false })!.ToString();
                if (pair != "None") { reasons.Add("pair " + pair); continue; }
                foreach (var home in new[] { suitor.Clan, player.Clan })
                {
                    var where = home == player.Clan ? "player's house: " : "lord's house: ";
                    var choose = new object?[] { suitor, player, home, null };
                    if (Of(contextType, "CanChooseHousehold", 4).Invoke(context, choose) is not true) { reasons.Add(where + (choose[3] ?? "not allowed")); continue; }
                    var match = Of(helper, "EvaluateHousehold", 5).Invoke(null, new[] { suitor, player, context, home, (object)false });
                    reasons.Add(where + (match == null ? "no match" : $"their side {Math.Round((float)Get(match, "SuitorAcceptance")! / 25) * 25}, blocked {Get(match, "FundingBlocked")}, dowry {Get(match, "Dowry")}"));
                }
            }
        }
        return string.Join("; ", reasons.GroupBy(r => r).OrderByDescending(g => g.Count()).Take(14).Select(g => $"{g.Key} x{g.Count()}"));
    }

    /// <summary>
    /// Player: the offer to wed <c>heroId</c> to <c>otherId</c> has arrived with the server's terms (<c>house</c>,
    /// <c>dowry</c>), and is accepted as its window does.
    /// </summary>
    private static IEnumerable<StepWait?> AcceptMarriage(StepContext ctx)
    {
        var own = HeroOf(ctx);
        var other = HeroOf(ctx, "otherId");
        object? Record() => ((IEnumerable)Get(Behavior("PlayerMarriageAgreementBehavior"), "_agreements")!).Cast<object>().FirstOrDefault(r => Get(r, "Player") == own && Get(r, "Other") == other);
        yield return ctx.Until(() => Record() != null, "the offer to arrive", TimeSpan.FromSeconds(60));
        var house = (Get(Record()!, "Destination") as Clan)?.StringId;
        var dowry = Get(Record()!, "Dowry")?.ToString();
        ctx.Assert(house == ctx.Arg("house") && dowry == ctx.Arg("dowry"), $"this PC says {house} and {dowry}, the server {ctx.Arg("house")} and {ctx.Arg("dowry")}");
        InformationManager.HideInquiry();
        Campaign.Current.GetCampaignBehavior<MarriageOfferCampaignBehavior>().OnMarriageOfferAcceptedOnPopUp();
        ctx.Report("value", house!);
    }

    // ---- a regency -------------------------------------------------------------------------------------------------

    /// <summary>
    /// Server: player <c>heroName</c> has one child and no other kin: a lord's child joins their house as theirs. Reports
    /// the child (value).
    /// </summary>
    private static IEnumerable<StepWait?> ChildHeir(StepContext ctx)
    {
        var player = HeroNames.Single(ctx.Arg("heroName"));
        var child = Hero.AllAliveHeroes.Where(h => (ctx.HasArg("adult") ? h.IsLord && h.Age >= 18 && h.Age < 30 && h.Spouse == null : h.IsChild && h.Age > 6 && h.Age < 14) && !h.IsFemale && h.Clan is { } c && c.Kingdom != null && c.Leader != h && !c.IsMinorFaction && !FeudSteps.IsPlayerClan(c)
                && h.PartyBelongedTo == null).OrderBy(h => h.StringId).FirstOrDefault() ?? throw new StepFailedException("no lord's child to be found");
        child.Father = player.IsFemale ? null : player;
        child.Mother = player.IsFemale ? player : null;
        child.Clan = player.Clan;
        yield return ctx.Until(() => child.Clan == player.Clan, $"{child.StringId} to join the player's house", Sync);
        ctx.Log($"{child.StringId}, {child.Age:0}, is {player.StringId}'s child; the house: {string.Join(", ", player.Clan.Heroes.Where(h => h.IsAlive).Select(h => $"{h.StringId} {h.Age:0}"))}");
        ctx.Report("value", child.StringId);
    }

    /// <summary>Server: player <c>heroName</c> dies of old age. Reports the dead hero (value).</summary>
    private static IEnumerable<StepWait?> PlayerDies(StepContext ctx)
    {
        var player = ctx.HasArg("heroId") ? HeroOf(ctx) : HeroNames.Single(ctx.Arg("heroName"));
        ctx.Assert(player.PartyBelongedTo?.MapEvent == null, "the player is in a battle");
        KillCharacterAction.ApplyByOldAge(player, true);
        yield return ctx.Until(() => player.IsDead, "the player to die", TimeSpan.FromSeconds(20));
        ctx.Report("value", player.StringId);
    }

    /// <summary>
    /// Player: Bellum's window is choosing a regent for <c>ward</c>, offers <c>regent</c>, and that one is chosen as its
    /// last button does.
    /// </summary>
    private static IEnumerable<StepWait?> ChooseRegent(StepContext ctx)
    {
        var regency = Behavior("RegencyBehavior");
        object? Pending() => regency.GetType().GetField("_pendingPlayerSuccession", Any)!.GetValue(regency);
        yield return ctx.Until(() => Pending() != null, "the server to say whom the choice is for", TimeSpan.FromSeconds(60));
        ctx.Assert(Get(Pending()!, "WardHeroId") as string == ctx.Arg("ward"), $"the choice is for {Get(Pending()!, "WardHeroId")}");
        var offered = (List<string>)Get(Pending()!, "CandidateHeroIds")!;
        ctx.Assert(offered.Contains(ctx.Arg("regent")), "offered: " + string.Join(", ", offered));
        // Coop's window opens after the death's scene: give it its time, as a player would.
        yield return ctx.Delay(TimeSpan.FromSeconds(ctx.ArgInt("waitSeconds", 15)));
        var regent = HeroOf(ctx, "regent");
        var approve = regency.GetType().GetMethod("TryApprovePreparedPlayerSuccessor", Any)!;
        ctx.Assert(approve.Invoke(regency, new object[] { regent }) is true, "Bellum does not take them as regent on this PC");
        var type = FindType("SandBox.CampaignBehaviors.HeirSelectionCampaignBehavior") ?? throw new StepFailedException("the game has no heir selection");
        var game = typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))!.MakeGenericMethod(type).Invoke(Campaign.Current, null);
        type.GetMethod("OnHeirSelectionOver", Any)!.Invoke(game, new object[] { regent });
        ctx.Report("value", regent.StringId);
    }

    /// <summary>
    /// Either side: the regency of the house hero <c>heroId</c> is in, waited for to be <c>expect</c>: "ward|regent" (their
    /// ids), or "none". A regent must lead the house and a party too.
    /// </summary>
    private static IEnumerable<StepWait?> Regency(StepContext ctx)
    {
        var hero = HeroOf(ctx);
        string Read()
        {
            var record = ((IEnumerable)Get(Behavior("RegencyBehavior"), "_regencies")!).Cast<object>().FirstOrDefault(r => Get(r, "ClanId") as string == hero.Clan?.StringId);
            return record == null ? "none" : $"{Get(record, "WardHeroId")}|{Get(record, "RegentHeroId")}";
        }
        var expect = ctx.HasArg("ward") ? ctx.Arg("ward") + "|" + ctx.Arg("regent") : "none";
        yield return ctx.Until(() => Read() == expect, $"the regency to be {expect}", TimeSpan.FromSeconds(60));
        if (expect != "none")
        {
            var regent = HeroOf(ctx, "regent");
            ctx.Assert(regent.Clan?.Leader == regent, $"the house is led by {regent.Clan?.Leader?.StringId}");
            ctx.Assert(regent.PartyBelongedTo?.LeaderHero == regent, $"the regent leads no party (state {regent.HeroState}, in {regent.PartyBelongedTo?.StringId ?? "none"})");
        }
        ctx.Report("value", Read());
    }

    /// <summary>Server: child <c>heroId</c> is nineteen, brought up as the game does, and free to act.</summary>
    private static IEnumerable<StepWait?> ComeOfAge(StepContext ctx)
    {
        var child = HeroOf(ctx);
        child.SetBirthDay(CampaignTime.YearsFromNow(-19));
        SetTime(ctx, play: true);
        try { yield return ctx.Until(() => child.IsActive, $"{child.StringId} to be grown up (now {child.HeroState})", TimeSpan.FromSeconds(120)); }
        finally { SetTime(ctx, play: false); }
        ctx.Report("value", child.HeroState.ToString());
    }

    /// <summary>Player: the hero this player plays, waited for to be <c>expect</c>, leading their own party and house.</summary>
    private static IEnumerable<StepWait?> PlayedHero(StepContext ctx)
    {
        yield return ctx.Until(() => Hero.MainHero?.StringId == ctx.Arg("expect"), $"the player to be {ctx.Arg("expect")}", TimeSpan.FromSeconds(60));
        yield return ctx.Until(() => Clan.PlayerClan?.Leader == Hero.MainHero && Hero.MainHero.PartyBelongedTo?.LeaderHero == Hero.MainHero, "them to lead their house and party", TimeSpan.FromSeconds(30));
        ctx.Report("value", Hero.MainHero.StringId);
        ctx.Report("name", HeroNames.Plain(Hero.MainHero) ?? "");
    }
}
