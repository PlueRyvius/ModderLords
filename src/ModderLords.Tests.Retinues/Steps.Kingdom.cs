using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using ModderLords.Testing;
using Retinues.Behaviors.Troops;
using Retinues.Domain;
using Retinues.Domain.Characters.Wrappers;
using Retinues.Domain.Factions;
using Retinues.Domain.Factions.Wrappers;
using Retinues.Editor;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace ModderLords.Tests.Retinues;

/// <summary>Steps for kingdom troops: a player who founds, gains or loses a kingdom, and its vassal clans.</summary>
public static partial class Steps
{
    private static void RegisterKingdom()
    {
        InGameTests.Register("retinues.foundKingdom", StepSide.Server, FoundKingdom);
        InGameTests.Register("retinues.giveCrown", StepSide.Server, GiveCrown);
        InGameTests.Register("retinues.addVassal", StepSide.Server, AddVassal);
        InGameTests.Register("retinues.makeClanTroops", StepSide.Server, MakeClanTroops);
        InGameTests.Register("retinues.factionTroops", StepSide.Any, FactionTroops);
        InGameTests.Register("retinues.pickVassalClan", StepSide.Client, PickVassalClan);
        InGameTests.Register("retinues.editorRefuses", StepSide.Client, EditorRefuses);
        InGameTests.Register("retinues.serverRefuses", StepSide.Server, ServerRefuses);
    }

    private static Kingdom KingdomArg(StepContext ctx) =>
        Kingdom.All.FirstOrDefault(k => k.StringId == ctx.Arg("kingdom")) ?? throw new StepFailedException($"no kingdom '{ctx.Arg("kingdom")}' in this game");

    private static WClan ClanArg(StepContext ctx) =>
        WClan.All.FirstOrDefault(c => c?.StringId == ctx.Arg("clan")) ?? throw new StepFailedException($"no clan '{ctx.Arg("clan")}' in this game");

    private static string Roots(IBaseFaction faction) =>
        $"basic {faction.RootBasic?.StringId ?? "none"}, elite {faction.RootElite?.StringId ?? "none"}";

    /// <summary>
    /// Server: a hero's clan (<c>heroName</c>) founds and rules a new kingdom (<c>name</c>), through the game's
    /// KingdomManager.CreateKingdom, which Coop's server calls for a player's request too. In single player Retinues then
    /// shows "{kingdom} Troops"; the step answers OK, as retinues.giveFief does. Reports the kingdom's id.
    /// </summary>
    private static IEnumerable<StepWait?> FoundKingdom(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var clan = hero.Clan ?? throw new StepFailedException($"{hero.Name} has no clan");
        ctx.Assert(clan.Kingdom == null, $"{clan.Name} is already in {clan.Kingdom?.Name}");
        var name = new TextObject(ctx.Arg("name", "Harness Realm"));
        InquiryData? asked = null;
        void Capture(InquiryData data, bool pause, bool priority)
        {
            if (!IsNotice(data)) asked = data;
        }
        InformationManager.OnShowInquiry += Capture;
        try
        {
            // By reflection: the optional parameters differ between game versions.
            var manager = Campaign.Current.KingdomManager;
            var create = manager.GetType().GetMethods().FirstOrDefault(m => m.Name == "CreateKingdom")
                ?? throw new StepFailedException("this game has no KingdomManager.CreateKingdom");
            var args = create.GetParameters().Select(p => p.ParameterType == typeof(TextObject) ? name
                : p.ParameterType == typeof(CultureObject) ? clan.Culture
                : p.ParameterType == typeof(Clan) ? clan
                : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            create.Invoke(manager, args);
            yield return ctx.Until(() => clan.Kingdom != null && clan.Kingdom.RulingClan == clan, $"{clan.Name} to rule a kingdom", Sync);
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(Coop.InSession ? 2 : 10);
            while (asked == null && DateTime.UtcNow < until) yield return null;
        }
        finally
        {
            InformationManager.OnShowInquiry -= Capture;
        }
        if (asked != null)
        {
            foreach (var wait in UntilShown(ctx, asked)) yield return wait;
            ctx.Log($"answered '{asked.TitleText}' with '{asked.NegativeText}'");
            InformationManager.HideInquiry();
            asked.NegativeAction?.Invoke();
        }
        ctx.Report("asked", asked?.TitleText ?? "");
        ctx.Report("value", clan.Kingdom!.StringId);
    }

    /// <summary>
    /// Server: the crown of a kingdom (<c>kingdom</c>) passes to a clan in it, a hero's (<c>heroName</c>) or
    /// <c>clan</c>, with the game's ChangeRulingClanAction, as an election and an abdication end. With neither, the first
    /// other clan led by nobody's player takes it. Reports the new ruling clan's id.
    /// </summary>
    private static IEnumerable<StepWait?> GiveCrown(StepContext ctx)
    {
        var kingdom = KingdomArg(ctx);
        var clan = ctx.HasArg("heroName") ? HeroArg(ctx).Clan
            : ctx.HasArg("clan") ? ClanArg(ctx).Base
            : kingdom.Clans.Where(c => c != kingdom.RulingClan && !c.IsEliminated && !c.IsUnderMercenaryService && c.Leader != null && !TroopOwners.IsOwnerClan(c))
                .OrderBy(c => c.StringId, StringComparer.Ordinal).FirstOrDefault();
        ctx.Assert(clan != null && clan.Kingdom == kingdom, $"{clan?.Name?.ToString() ?? "no clan"} is not in {kingdom.Name}, so it cannot rule it");
        ChangeRulingClanAction.Apply(kingdom, clan!);
        yield return ctx.Until(() => kingdom.RulingClan == clan, $"{clan!.Name} to rule {kingdom.Name}", Sync);
        ctx.Report("value", clan!.StringId);
    }

    /// <summary>
    /// Server: a lords' clan with no troop trees of its own, not a player's and not ruling, joins a kingdom
    /// (<c>kingdom</c>). Reports its id.
    /// </summary>
    private static IEnumerable<StepWait?> AddVassal(StepContext ctx)
    {
        var kingdom = KingdomArg(ctx);
        var pick = WClan.All
            .Where(c => c?.Base != null && !c.Base.IsEliminated && !c.Base.IsBanditFaction && !c.Base.IsMinorFaction && !c.Base.IsRebelClan
                && c.Base.Leader != null && c.Base.Kingdom != null && c.Base.Kingdom != kingdom && c.Base.Kingdom.RulingClan != c.Base
                && !TroopOwners.IsOwnerClan(c.Base) && c.RootBasic == null && c.RootElite == null)
            .OrderBy(c => c.Base.Settlements.Count).ThenBy(c => c.StringId, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new StepFailedException("no lords' clan can join");
        ChangeKingdomAction.ApplyByJoinToKingdom(pick.Base, kingdom, showNotification: false);
        yield return ctx.Until(() => pick.Base.Kingdom == kingdom, $"{pick.Name} to join {kingdom.Name}", Sync);
        ctx.Log($"{pick.Name} joined {kingdom.Name}: {Roots(pick)}");
        ctx.Report("name", pick.Name);
        ctx.Report("value", pick.StringId);
    }

    /// <summary>
    /// Server: makes a clan's (<c>clan</c>) troop trees from its culture, as a ruler does from the editor in single player
    /// (a save hosted later brings such troops along). Reports <c>basicRoot</c>.
    /// </summary>
    private static IEnumerable<StepWait?> MakeClanTroops(StepContext ctx)
    {
        var clan = ClanArg(ctx);
        TroopUnlockerBehavior.InitializeClanTroopsFromCultureRoots(clan);
        yield return ctx.Until(() => clan.RootBasic != null && clan.RootElite != null, $"{clan.Name} to have troop trees", Sync);
        ctx.Report("basicRoot", clan.RootBasic!.StringId);
        ctx.Report("value", clan.RootBasic.StringId);
    }

    /// <summary>
    /// Any: the troop trees of a kingdom (<c>kingdom</c>) or a clan (<c>clan</c>) and everything Retinues saves for each
    /// of its custom troops, settled. For compares. <c>expectedRoots</c> "some" or "none" waits for that first;
    /// <c>expectedRuler</c> (a hero's name) waits until that hero leads the faction here.
    /// </summary>
    private static IEnumerable<StepWait?> FactionTroops(StepContext ctx)
    {
        // A kingdom founded in the session reaches a player's game a moment after the server.
        if (ctx.HasArg("kingdom"))
            yield return ctx.Until(() => Kingdom.All.Any(k => k.StringId == ctx.Arg("kingdom")), $"the kingdom '{ctx.Arg("kingdom")}'", Sync);
        IBaseFaction faction = ctx.HasArg("kingdom") ? WKingdom.Get(KingdomArg(ctx)) : ClanArg(ctx);
        if (ctx.HasArg("expectedRuler"))
        {
            Hero? Leader() => faction is WKingdom k ? k.Base.Leader : ((WClan)faction).Base.Leader;
            yield return ctx.Until(() => Leader() is { } l && HeroNames.Is(l, ctx.Arg("expectedRuler")),
                $"{faction.Name} to be led by {ctx.Arg("expectedRuler")}", Sync);
        }
        if (ctx.HasArg("expectedRoots"))
        {
            var some = ctx.Arg("expectedRoots") == "some";
            yield return ctx.Until(() => some ? faction.RootBasic != null && faction.RootElite != null : faction.RootBasic == null && faction.RootElite == null,
                $"{faction.Name} to have {(some ? "its own" : "no")} troop trees", Sync);
        }
        string Read() => Roots(faction) + "\n" + string.Join("\n", faction.Troops
            .Where(t => t != null && !t.IsHero && t.IsCustom)
            .GroupBy(t => t.StringId).Select(g => g.First())
            .OrderBy(t => t.StringId, StringComparer.Ordinal)
            .Select(t => "## " + t.StringId + "\n" + Canonical(t.SerializeAll())));
        yield return ctx.Settled(() => Read(), $"{faction.Name}'s troops");
        var text = Read();
        ctx.Dump("troops", text);
        ctx.Log($"{faction.Name}: {Roots(faction)}");
        ctx.Report("basicRoot", faction.RootBasic?.StringId ?? "");
        ctx.Report("eliteRoot", faction.RootElite?.StringId ?? "");
        ctx.Report("value", text);
    }

    /// <summary>
    /// Player, a ruler: picks a vassal clan with no troop trees (<c>clan</c>) from the editor's left banner. In single
    /// player the editor offers to make its trees, and the step takes the offer (<c>make</c>: "new", the default, or
    /// "copy") and wants them made. In Coop the player's game must make none, because the server would not have them: the
    /// step wants a notice that says why, and still no trees <c>holdSeconds</c> (6) later. Offered them anyway, it takes
    /// the offer, so the failure names the troops made.
    /// </summary>
    private static IEnumerable<StepWait?> PickVassalClan(StepContext ctx)
    {
        var clan = ClanArg(ctx);
        yield return ctx.Until(() => Player.IsRuler && clan.Base.Kingdom == Player.Kingdom?.Base, $"{clan.Name} to be in the player's kingdom here", Sync);
        ctx.Assert(clan.RootBasic == null && clan.RootElite == null, $"{clan.Name} already has troop trees: {Roots(clan)}");
        var popups = new PopupWatch();
        string? notice = null;
        EditorState.Reset(EditorLaunchArgs.Player(Player.Kingdom));
        try
        {
            var action = Action("SelectLeftBannerPopup");
            ctx.Assert(action.Execute(true), $"the left banner did not open: {action.Reason(true)}");
            yield return ctx.Until(() => popups.Any, "the list of the kingdom's clans", TimeSpan.FromSeconds(10));
            var list = popups.Take() as MultiSelectionInquiryData ?? throw new StepFailedException("the left banner opened no list of clans");
            foreach (var wait in UntilShown(ctx, list)) yield return wait;
            var index = list.InquiryElements.FindIndex(e => (e.Identifier as WClan)?.StringId == clan.StringId);
            ctx.Assert(index >= 0, $"{clan.Name} is not in the list: {string.Join(", ", list.InquiryElements.Select(e => e.Title))}");
            Answer(list, "s:" + index);

            var until = DateTime.UtcNow + TimeSpan.FromSeconds(ctx.HasArg("holdSeconds") ? ctx.ArgInt("holdSeconds") : 6);
            var answers = new Queue<string>(new[] { "1", ctx.Arg("make", "new") == "copy" ? "1" : "2" });
            while (DateTime.UtcNow < until)
            {
                if (popups.Any)
                {
                    var popup = popups.Take();
                    if (IsNotice(popup))
                    {
                        // The run closes notices itself.
                        notice = ((InquiryData)popup).Text;
                        ctx.Log($"notice '{Title(popup)}': {notice}");
                    }
                    else
                    {
                        ctx.Assert(answers.Count > 0, $"asked '{Title(popup)}', a question too many");
                        foreach (var wait in UntilShown(ctx, popup)) yield return wait;
                        var answer = answers.Dequeue();
                        ctx.Log($"pop-up '{Title(popup)}': {answer}");
                        Answer(popup, answer);
                    }
                }
                yield return null;
            }
        }
        finally
        {
            popups.Dispose();
            EditorState.ClearInstance();
        }
        var made = clan.RootBasic != null || clan.RootElite != null;
        if (Coop.IsClient)
        {
            ctx.Assert(!made, $"this player's game made troops for {clan.Name} that the server does not have: {Roots(clan)}");
            ctx.Assert(!string.IsNullOrEmpty(notice), $"picking {clan.Name} did nothing and said nothing");
        }
        else
        {
            ctx.Assert(clan.RootBasic != null && clan.RootElite != null, $"{clan.Name} has no troop trees after making them: {Roots(clan)}");
        }
        ctx.Report("notice", notice ?? "");
        ctx.Report("value", made ? "made" : "none");
    }

    /// <summary>
    /// Player, in Coop: the editor must refuse an action (<c>action</c>) on a troop of a faction this player does not
    /// lead (<c>troop</c>), with a reason, and running it anyway must do nothing.
    /// </summary>
    private static IEnumerable<StepWait?> EditorRefuses(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var action = Action(ctx.Arg("action"));
        object? arg = action.ArgType == typeof(bool) ? true : troop;
        // The refusal follows Coop's sync of who rules, a moment after the server.
        yield return ctx.Until(() => ReasonFor(action, troop, arg) != null, $"the editor to refuse {action.Name} on {troop.StringId}", Sync);
        var before = Canonical(troop.SerializeAll());
        var popups = new PopupWatch();
        var selection = Select(troop);
        try
        {
            var reason = action.Reason(arg);
            ctx.Assert(!action.Execute(arg), $"{action.Name} ran on {troop.StringId} although the editor refuses it: {reason}");
            yield return ctx.Delay(TimeSpan.FromSeconds(1));
            ctx.Assert(!popups.Any, $"{action.Name} opened a pop-up on {troop.StringId} although the editor refuses it");
            ctx.Assert(Canonical(troop.SerializeAll()) == before, $"{action.Name} changed {troop.StringId} although the editor refuses it");
            ctx.Report("value", reason?.ToString());
        }
        finally
        {
            popups.Dispose();
            selection.Dispose();
        }
    }

    /// <summary>
    /// Server, in Coop: an edit (<c>action</c>) of a troop (<c>troop</c>) sent for a hero (<c>heroName</c>) who does not
    /// lead its faction is refused, as if a player's game had sent it past its own editor's check.
    /// </summary>
    private static IEnumerable<StepWait?> ServerRefuses(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var troop = TroopArg(ctx);
        var faction = troop.AssignedMapFaction ?? throw new StepFailedException($"{troop.StringId} is no faction's troop");
        var run = typeof(Player).Assembly.GetType("Retinues.Compatibility.Coop.CoopActions", false)?.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
            ?? throw new StepFailedException("this Retinues has no CoopActions.Run");
        var before = Canonical(faction.SerializeAll()) + Canonical(troop.SerializeAll());
        // Faction kind and id, troop, equipment set, slot, batch size, the action's argument, then a pop-up answer.
        var name = ctx.Arg("action");
        var args = new List<string>
        {
            faction is WKingdom ? "kingdom" : "clan", faction.StringId, troop.StringId, "0", "0", "1",
            Action(name).ArgType == typeof(bool) ? "1" : troop.StringId, ctx.Arg("answer", "y"),
        };
        var (ok, message) = ((bool, string))run.Invoke(null, new object[] { hero, name, args });
        ctx.Log($"{name} on {troop.StringId} of {faction.Name} as {hero.Name}: {(ok ? "done" : "refused")}, {message}");
        ctx.Assert(!ok, $"the server let {hero.Name} run {name} on {troop.StringId} of {faction.Name}, which they do not lead");
        ctx.Assert(Canonical(faction.SerializeAll()) + Canonical(troop.SerializeAll()) == before, $"the refused {name} changed {faction.Name} or {troop.StringId}");
        ctx.Report("value", message);
        yield break;
    }
}
