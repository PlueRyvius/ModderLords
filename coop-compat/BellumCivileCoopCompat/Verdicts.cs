using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace BellumCivileCoopCompat
{
    // Server: judgments that fall on a player, or that are theirs to give, and that Bellum's AI made for them there.
    //
    // - A realm's council convicts a player's house of treason: they submit (lands forfeit, cast out) or defy the Crown (a
    //   civil war), as in single player. They were cast out with no choice. Never an execution: a player's death goes
    //   through Coop. Away: cast out by the game's own rule, as before. Unanswered: they submit, which comes to the same.
    // - A pact breaks while a player holds its hostage: they spare, keep or execute them. Bellum's AI chose by the player's
    //   traits. Away or unanswered: the hostage stays where they are, and the player is asked again the next day.
    // - A player demands a title another player holds, by right of claim: the holder yields or refuses. Bellum's estimate
    //   answered for them. Away or unanswered: the title stays, and nothing is spent.
    // - The realms' councils vote on a treaty: Bellum guesses each house's vote and charges its influence. A player cast no
    //   such vote, so they aren't charged.
    public static class Verdicts
    {
        private const string B = "BellumCivile.Behaviors.";
        private static readonly Prompts.Site Treason = new Prompts.Site("", "", null, Prompts.Fallback.Yes, "a judgment of treason");
        private static readonly Prompts.Site Hostage = new Prompts.Site("", "", null, Prompts.Fallback.Nothing, "the fate of a hostage they hold");
        private static readonly Prompts.Site Title = new Prompts.Site("", "", null, Prompts.Fallback.Nothing, "another player's demand for their title");
        private static readonly Dictionary<string, CampaignTime> AskedAbout = new Dictionary<string, CampaignTime>();
        private static MethodInfo _respond, _preview, _consequence;
        [ThreadStatic] private static bool _charging;
        private static int _count;

        public static string Summary() => _count > 0 ? "; judgments left to players " + _count : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            void Patch(string typeName, string name, int parameters, string prefix, string finalizer = null)
            {
                var type = AccessTools.TypeByName(typeName);
                var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == parameters);
                if (method == null) missing.Add(typeName.Substring(typeName.LastIndexOf('.') + 1) + "." + name);
                else harmony.Patch(method, prefix: new HarmonyMethod(typeof(Verdicts), prefix) { priority = Priority.First },
                    finalizer: finalizer == null ? null : new HarmonyMethod(typeof(Verdicts), finalizer));
            }
            Patch(B + "IdeologyBehavior", "TryResolvePlayerLegalExpulsionJudgment", 3, nameof(ConvictedPrefix));
            Patch(B + "IdeologyBehavior", "ShowPlayerTreasonJudgment", 7, nameof(JudgmentPrefix));
            Patch(B + "IdeologyBehavior", "QueuePlayerTreasonJudgmentAction", 1, nameof(JudgedPrefix));
            Patch(B + "HostagePactBehavior", "ResolveWarHostage", 2, nameof(HostagePrefix), nameof(ScopeFinalizer));
            Patch(B + "HostagePactBehavior", "OfferHostageDisposition", 2, nameof(OfferPrefix));
            Patch(B + "ForeignTreatyBehavior", "SpendCouncilCommitments", 2, nameof(ChargePrefix), nameof(ChargeFinalizer));
            Patch("BellumCivile.NpcInfluenceBudgetService", "SpendUpToReserve", 5, nameof(SpendPrefix));
            var titles = AccessTools.TypeByName("BellumCivile.FeudalTitlePlayerActionService");
            _respond = titles == null ? null : AccessTools.DeclaredMethod(titles, "TryExecuteRevocationWithResponse");
            _preview = titles == null ? null : AccessTools.DeclaredMethod(titles, "GetRevocationPreview");
            _consequence = titles == null ? null : AccessTools.DeclaredMethod(titles, "GetRevocationWarConsequence");
            if (_respond == null || _preview == null || _consequence == null) missing.Add("FeudalTitlePlayerActionService's demand and answer");
            else Patch("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteRevocation", 4, nameof(DemandPrefix));
            SubModule.Log("Verdicts: on the server, a player answers a judgment of treason and a demand for their title, and decides on a hostage they hold.");
            if (missing.Count > 0)
                SubModule.Log("Verdicts: not found in this Bellum version: " + string.Join(", ", missing));
        }

        // ---- treason ----

        private static bool ConvictedPrefix(MethodBase __originalMethod, object __instance, object[] __args, ref bool __result)
        {
            var hero = (__args[2] as Clan)?.Leader;
            if (!Coop.OnServer || hero == null || !Coop.IsPlayerHero(hero) || ReferenceEquals(AsPlayer.Current, hero) || !Prompts.CanAsk(hero))
                return true;
            var asked = false;
            Prompts.InFrame(hero, Treason, () => asked = __originalMethod.Invoke(__instance, __args) is true);
            if (!asked) return true;
            _count++;
            __result = true;   // Bellum leaves the matter with the player
            return false;
        }

        private static void JudgmentPrefix(object[] __args, ref bool __5)
        {
            if (Coop.OnServer) __5 = false;   // lands and exile, never the player's head
        }

        // Bellum keeps the player's choice for its next tick, when the server is no longer them.
        private static bool JudgedPrefix(Action __0)
        {
            var hero = AsPlayer.Current;
            if (!Coop.OnServer || hero == null || __0 == null) return true;
            var action = __0;
            Prompts.Later(() => Prompts.InFrame(hero, new Prompts.Site("", "", null, Prompts.Fallback.No, "their answer to the judgment"), action));
            return false;
        }

        // ---- a hostage ----

        private static void HostagePrefix(object[] __args, ref IDisposable __state)
        {
            if (!Coop.OnServer || __args[1] == null || AsPlayer.Current != null) return;
            var ruler = (Get(__args[1], "ReceivingHouse") as Clan)?.Leader;
            if (ruler != null && ruler.IsAlive && Coop.IsPlayerHero(ruler)) __state = Prompts.Enter(ruler, Hostage.What);
        }

        private static Exception ScopeFinalizer(IDisposable __state, Exception __exception)
        {
            __state?.Dispose();
            return __exception;
        }

        // Bellum's own question needs the map screen of the one it asks.
        private static bool OfferPrefix(MethodBase __originalMethod, object __instance, object[] __args)
        {
            var ruler = AsPlayer.Current;
            if (!Coop.OnServer || ruler == null) return true;
            object pact = __args[0], record = __args[1];
            var hostage = Get(record, "Hero") as Hero;
            if (hostage == null || !Prompts.CanAsk(ruler)) return false;
            var key = ruler.StringId + "|" + hostage.StringId;
            if (AskedAbout.TryGetValue(key, out var last) && last.ElapsedDaysUntilNow < 1f) return false;
            var type = __originalMethod.DeclaringType;
            var choose = AccessTools.Method(record.GetType(), "TryChoose");
            var outcomes = choose.GetParameters()[0].ParameterType;
            bool MayExecute() => Get(pact, "VoluntaryAggressor") != null && AccessTools.DeclaredMethod(type, "ExecutionAllowed", new[] { record.GetType() })?.Invoke(null, new[] { record }) is true;
            var other = Get(pact, "FirstHouse") == ruler.Clan ? Get(pact, "SecondRealm") : Get(pact, "FirstRealm");
            var choices = new List<InquiryElement>
            {
                new InquiryElement("Release", new TextObject("{=BC_Hostage_ReleaseChoice}Spare and release the hostage").ToString(), null),
                new InquiryElement("Retain", new TextObject("{=BC_Hostage_RetainChoice}Keep the hostage as a prisoner").ToString(), null),
                new InquiryElement("Execute", new TextObject("{=BC_Hostage_ExecuteChoice}Execute the hostage").ToString(), null, MayExecute(), ""),
            };
            AskedAbout[key] = CampaignTime.Now;
            _count++;
            Prompts.InFrame(ruler, Hostage, () => MBInformationManager.ShowMultiSelectionInquiry(new MultiSelectionInquiryData(
                new TextObject("{=BC_Hostage_DispositionTitle}A Broken Pledge").ToString(),
                "Your pledge with " + ((other as Kingdom)?.Name?.ToString() ?? "the other realm") + " is broken, and " + hostage.Name + " is still in your custody. What becomes of them?",
                choices, true, 1, 1, new TextObject("{=BC_Hostage_Decide}Confirm judgment").ToString(), new TextObject("{=BC_Hostage_Later}Decide later").ToString(),
                picked =>
                {
                    var choice = picked?.FirstOrDefault()?.Identifier as string;
                    var custody = AccessTools.DeclaredMethod(type, "InTreatyCustody");
                    if (choice == null || (Get(record, "ReceivingHouse") as Clan)?.Leader != ruler || Get(record, "Outcome")?.ToString() != "Pending"
                        || Get(pact, "Phase")?.ToString() != "Resolving" || custody?.Invoke(custody.IsStatic ? null : __instance, new[] { record }) is false
                        || (choice == "Execute" && !MayExecute())) return;
                    if (choose.Invoke(record, new[] { Enum.Parse(outcomes, choice) }) is true) Set(record, "ClemencyChosen", choice == "Release");
                    AccessTools.DeclaredMethod(type, "MaintainCustody", Type.EmptyTypes)?.Invoke(__instance, null);
                    SubModule.Log(ruler.StringId + " decided on hostage " + hostage.StringId + ": " + choice + ".");
                }, null)));
            return false;
        }

        // ---- a title demanded by another player ----

        private static bool DemandPrefix(object[] __args, ref bool __result, ref bool __2, ref string __3)
        {
            var sender = AsPlayer.Current;
            if (!Coop.OnServer || sender == null || __args[1] == null) return true;
            var id = Get(__args[1], "DeFactoHolderClanId") as string;
            var holder = Clan.All.FirstOrDefault(c => c?.StringId == id)?.Leader;
            if (holder == null || ReferenceEquals(holder, sender) || !Coop.IsPlayerHero(holder)) return true;
            var claimant = (Clan)__args[0];
            var title = __args[1];
            if (!(Get(_preview.Invoke(null, new[] { claimant, title }), "CanRevoke") is true)) return true;   // Bellum says why
            __result = false;
            __2 = false;
            if (!Prompts.CanAsk(holder))
            {
                __3 = holder.Name + " is away, and can't answer your demand";
                return false;
            }
            __3 = "your demand was put to " + holder.Name + ", who will answer it";
            _count++;
            var name = Get(title, "Name")?.ToString() ?? "your title";
            Prompts.InFrame(holder, Title, () => InformationManager.ShowInquiry(new InquiryData("A Demand for " + name,
                sender.Name + " of " + claimant.Name + " demands " + name + " by right of claim. " + _consequence.Invoke(null, new object[] { claimant, holder.Clan }),
                true, true, "Give it up", "Refuse", () => Answer(sender, holder, claimant, title, false), () => Answer(sender, holder, claimant, title, true)), true));
            return false;
        }

        private static void Answer(Hero sender, Hero holder, Clan claimant, object title, bool defies)
        {
            var values = new object[] { claimant, title, defies, null, null };
            var done = false;
            if (claimant.Leader == sender && Get(title, "DeFactoHolderClanId") as string == holder.Clan?.StringId)
                Prompts.InFrame(sender, new Prompts.Site("", "", null, Prompts.Fallback.No, "their demand for a title"), () => done = _respond.Invoke(null, values) is true);
            var said = done ? (defies ? " refused your demand." : " yielded to your demand.") : " answered your demand, but it no longer stands. " + values[4];
            Agency.ToPlayer(sender, "notice", holder.Name + said);
            if (!done) Agency.ToPlayer(holder, "notice", sender.Name + "'s demand no longer stands.");
            SubModule.Log(holder.StringId + (defies ? " refused " : " yielded to ") + sender.StringId + "'s demand for a title" + (done ? "." : "; it no longer stood: " + values[4]));
        }

        // ---- treaty votes ----

        private static void ChargePrefix() => _charging = true;

        private static Exception ChargeFinalizer(Exception __exception)
        {
            _charging = false;
            return __exception;
        }

        private static bool SpendPrefix(Clan __0, ref float __result)
        {
            if (!_charging || !Coop.OnServer || !Coop.IsPlayerClan(__0)) return true;
            __result = 0f;
            return false;
        }

        private static object Get(object o, string name) =>
            o == null ? null : AccessTools.Property(o.GetType(), name)?.GetValue(o, null) ?? AccessTools.Field(o.GetType(), name)?.GetValue(o);

        private static void Set(object o, string name, object value)
        {
            var property = AccessTools.Property(o.GetType(), name);
            if (property != null) property.SetValue(o, value, null);
            else AccessTools.Field(o.GetType(), name)?.SetValue(o, value);
        }
    }
}
