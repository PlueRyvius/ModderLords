using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: a player ruler answers when a reunited realm demands its fiefs back (Bellum 1.5.9 and later).
    //
    // A realm that ends its civil war demands the fiefs other realms took meanwhile. Bellum asks "the player" to give them
    // back or refuse, which means war; for a lord its AI chooses. On the server its AI chose for player rulers too: their
    // fiefs were handed over, or their realm went to war. Now (PlayerRulers makes Bellum tell player rulers apart):
    // - Bellum's own hourly round answers for lords only, and leaves player rulers' demands waiting.
    // - Each connected player ruler is asked about one demand at a time, as that player. Unanswered, or while they are
    //   away, nothing happens and they are asked again after a day.
    // - Bellum remembers one open question for "the player". Here each player has their own, so one never holds up another's.
    public static class Restitution
    {
        private const string Behavior = "BellumCivile.Behaviors.CivilWarResolutionBehavior";

        private static readonly Prompts.Site Demand = new Prompts.Site("", "", null, Prompts.Fallback.Nothing, "a demand for fiefs taken in a civil war");

        private static MethodInfo _process;
        private static FieldInfo _demands, _active, _occupier, _agreed;
        private static bool _running;

        /// <summary>The demand each player ruler was asked about, and when.</summary>
        private static readonly Dictionary<Hero, (object Demand, CampaignTime At)> Open = new Dictionary<Hero, (object, CampaignTime)>();

        public static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName(Behavior);
            _process = type == null ? null : AccessTools.DeclaredMethod(type, "ProcessForeignRestitution", Type.EmptyTypes);
            if (_process == null)
            {
                SubModule.Log("Restitution: this Bellum has no demands for fiefs taken in a civil war.");
                return;
            }
            var record = AccessTools.TypeByName("BellumCivile.CivilWarRestitutionDemand");
            _demands = AccessTools.Field(type, "_restitutionDemands");
            _active = AccessTools.Field(type, "_activeRestitutionInquiry");
            _occupier = record == null ? null : AccessTools.Field(record, "Occupier");
            _agreed = record == null ? null : AccessTools.Field(record, "ReturnAgreed");
            var show = AccessTools.DeclaredMethod(type, "ShowRestitutionDemand");
            var close = AccessTools.DeclaredMethod(type, "TryCloseRestitutionInquiry");
            if (new object[] { _demands, _active, _occupier, _agreed, show, close }.Any(m => m == null))
            {
                SubModule.Log("Restitution: Bellum's demands for fiefs have changed shape; a player ruler's wait unanswered.");
                return;
            }
            harmony.Patch(_process, prefix: new HarmonyMethod(typeof(Restitution), nameof(ProcessPrefix)), transpiler: new HarmonyMethod(typeof(Pollers), nameof(Pollers.Transpiler)));
            harmony.Patch(show, prefix: new HarmonyMethod(typeof(Restitution), nameof(ShowPrefix)), postfix: new HarmonyMethod(typeof(Restitution), nameof(ShowPostfix)));
            harmony.Patch(close, prefix: new HarmonyMethod(typeof(Restitution), nameof(ClosePrefix)));
            SubModule.Log("Restitution: on the server, a player ruler answers a demand for fiefs taken in a civil war.");
        }

        private static Hero Ruler(object demand) => demand != null && (_occupier.GetValue(demand) as Kingdom)?.Leader is Hero hero && Coop.IsPlayerHero(hero) ? hero : null;

        private static bool ProcessPrefix(object __instance)
        {
            if (!Coop.OnServer || _running)
                return true;
            _running = true;
            try { Run(__instance); }
            catch (Exception ex) { SubModule.Log("Restitution: Bellum failed on the demands: " + ex.GetBaseException().Message); }
            finally { _running = false; }
            return false;
        }

        private static void Run(object behavior)
        {
            var list = _demands.GetValue(behavior) as IList;
            if (list == null || list.Count == 0)
                return;
            _active.SetValue(behavior, null);

            // Lords first: a player's demand only waits in Bellum's round, but its question would end the round.
            var players = list.Cast<object>().Where(d => Ruler(d) != null).ToList();
            foreach (var demand in players) list.Remove(demand);
            foreach (var demand in players) list.Add(demand);
            _process.Invoke(behavior, null);
            _active.SetValue(behavior, null);

            foreach (var demand in list.Cast<object>().ToList())
            {
                var ruler = Ruler(demand);
                if (ruler == null || _agreed.GetValue(demand) is true || !Prompts.CanAsk(ruler))
                    continue;
                if (Open.TryGetValue(ruler, out var open) && list.Contains(open.Demand) && open.At.ElapsedDaysUntilNow < 1f)
                    continue;
                Tribunals.ClearNotices();   // Bellum waits for "the player" to read a war's outcome first; nobody reads one here
                // As that player, with this demand alone, so Bellum's round neither asks them another's nor decides a lord's as them.
                var alone = (IList)Activator.CreateInstance(list.GetType());
                alone.Add(demand);
                _demands.SetValue(behavior, alone);
                try { Prompts.InFrame(ruler, Demand, () => _process.Invoke(behavior, null)); }
                finally
                {
                    _demands.SetValue(behavior, list);
                    _active.SetValue(behavior, null);
                }
                if (!alone.Contains(demand)) list.Remove(demand);
            }
        }

        // Only to the ruler it is about.
        private static bool ShowPrefix(object[] __args) =>
            !Coop.OnServer || !(Ruler(__args[0]) is Hero ruler) || ReferenceEquals(AsPlayer.Current, ruler);

        private static void ShowPostfix(object __instance, object[] __args)
        {
            if (!Coop.OnServer || !(Ruler(__args[0]) is Hero ruler) || !ReferenceEquals(AsPlayer.Current, ruler))
                return;
            Open[ruler] = (__args[0], CampaignTime.Now);
            _active.SetValue(__instance, null);
        }

        // The ruler's answer: Bellum checks it against its one open question.
        private static void ClosePrefix(object __instance, object[] __args)
        {
            var ruler = AsPlayer.Current;
            if (!Coop.OnServer || ruler == null || !Open.TryGetValue(ruler, out var open) || !ReferenceEquals(open.Demand, __args[0]))
                return;
            Open.Remove(ruler);
            _active.SetValue(__instance, open.Demand);
        }
    }
}
