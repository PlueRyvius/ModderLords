using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: the court of a realm a player rules is run as that player.
    //
    // Bellum's court (terms, faction agendas, crises, the Crown's sponsorship, elective mandates, Royal Peace) leaves the
    // Crown's own choices to the player where the realm is Clan.PlayerClan's. On the server that is a placeholder, so the AI
    // ruled for the player, and PlayersNotAi switched the whole court of such a realm off: no terms, no faction business, no
    // mandate election, and a Royal Peace that was announced and never carried out.
    //
    // Here the court's ticks go on for those realms, and while they are at a realm a player rules, the server acts as that
    // player: Bellum itself then leaves the Crown's choices alone, and what it asks or tells "the player" goes to them. Bellum
    // asks for a realm's ruler (TryGetCourtRuler) as it comes to each realm, which is where the player is changed. A ruler
    // who is away is still "the player" to Bellum: their choices wait, and nobody makes them for them.
    //
    // Two things Bellum finishes later, on an hourly tick, get their player back the same way: a Royal Peace, and an
    // abdication (it checks that the one who abdicated is the player).
    public static class CourtRulers
    {
        private const string Court = "BellumCivile.Behaviors.CourtAgendaBehavior";
        private const string Accession = "BellumCivile.Behaviors.CrownAccessionBehavior";

        [ThreadStatic] private static bool _inside;
        [ThreadStatic] private static int _paused;
        [ThreadStatic] private static Turn _turn;
        private static readonly HashSet<string> Realms = new HashSet<string>();
        private static readonly HashSet<string> Failures = new HashSet<string>();

        private sealed class Turn
        {
            public Kingdom Realm;
            public Hero Ruler;
            public IDisposable Scope;
        }

        public static string Summary() => Realms.Count > 0 ? "; courts run for player rulers " + Realms.Count : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var court = AccessTools.TypeByName(Court);
            var accession = AccessTools.TypeByName(Accession);
            void Patch(Type type, string name, string prefix, string postfix, string finalizer, bool later = false)
            {
                var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name);
                if (method == null)
                {
                    if (!later) missing.Add((type?.Name ?? "a court") + "." + name);
                    return;
                }
                HarmonyMethod Of(string patch) => patch == null ? null : new HarmonyMethod(typeof(CourtRulers), patch) { priority = Priority.First };
                harmony.Patch(method, Of(prefix), Of(postfix), finalizer: Of(finalizer));
            }
            Patch(court, "Tick", nameof(TickPrefix), null, nameof(TickFinalizer));
            Patch(court, "PrepareCourtTermsHourly", nameof(TickPrefix), null, nameof(TickFinalizer), later: true);
            Patch(court, "TryGetCourtRuler", null, nameof(RulerPostfix), null);
            Patch(court, "ClientMotionRulers", nameof(PausePrefix), null, nameof(PauseFinalizer), later: true);
            Patch(court, "AdvanceRoyalPeace", nameof(RoyalPeacePrefix), null, nameof(ScopeFinalizer));
            Patch(accession, "Resolve", nameof(AbdicationPrefix), null, nameof(ScopeFinalizer));
            Patch(accession, "WaitForPlayerCrownFarewell", nameof(FarewellPrefix), null, null);
            SubModule.Log("Court rulers: on the server, the court of a realm a player rules is run as that player.");
            if (missing.Count > 0)
                SubModule.Log("Court rulers: not found in this Bellum version: " + string.Join(", ", missing));
        }

        private static void TickPrefix(ref bool __state)
        {
            if (!Coop.OnServer || _inside || AsPlayer.Current != null) return;
            _inside = __state = true;
        }

        private static Exception TickFinalizer(bool __state, Exception __exception)
        {
            if (!__state) return __exception;
            Leave();
            _inside = false;
            if (__exception == null) return null;
            // Let out of here, it would come back on every tick and the campaign's clock would never move again: the rest
            // of today's court business is lost instead.
            var said = __exception.ToString();
            lock (Realms)
                if (Failures.Add(said)) SubModule.Log("Court rulers: a court tick failed; the campaign goes on (said once): " + said);
            return null;
        }

        private static void PausePrefix() => _paused++;

        // These two return nothing: Harmony then rethrows an error as it was, with where it happened.
        private static void PauseFinalizer() => _paused--;

        // Not through __args: Harmony writes those back afterwards, which emptied the ruler and house this method hands out.
        private static void RulerPostfix(Kingdom __0, bool __result)
        {
            if (!_inside || _paused > 0 || !Coop.OnServer) return;
            var realm = __0;
            var ruler = __result ? realm?.RulingClan?.Leader : null;
            if (ruler != null && !Coop.IsPlayerHero(ruler)) ruler = null;
            if (_turn != null && ReferenceEquals(_turn.Realm, realm) && ReferenceEquals(_turn.Ruler, ruler)) return;
            // Bellum put a question to someone else on the way: their turn ends first.
            if (!ReferenceEquals(AsPlayer.Current, _turn?.Ruler)) return;
            Leave();
            if (ruler == null) return;
            var scope = Prompts.Enter(ruler, "the court of the player's realm");
            if (scope == null) return;
            _turn = new Turn { Realm = realm, Ruler = ruler, Scope = scope };
            lock (Realms)
                if (Realms.Add(realm.StringId)) SubModule.Log("Running the court of " + realm.StringId + " as its ruler, " + ruler.StringId + " (said once).");
        }

        private static void Leave()
        {
            var turn = _turn;
            _turn = null;
            turn?.Scope.Dispose();
        }

        private static void RoyalPeacePrefix(object[] __args, ref IDisposable __state)
        {
            if (!Coop.OnServer || AsPlayer.Current != null) return;
            var ruler = (Get(__args[0], "Realm") as Kingdom)?.RulingClan?.Leader;
            if (ruler != null && Coop.IsPlayerHero(ruler)) __state = Prompts.Enter(ruler, "a Royal Peace the player ordered");
        }

        private static void AbdicationPrefix(object[] __args, ref IDisposable __state)
        {
            if (!Coop.OnServer || AsPlayer.Current != null) return;
            var record = __args[0];
            if (!(Get(record, "VoluntaryAbdication") is true) || Get(record, "ElectiveElection") is true || Get(record, "Completed") is true) return;
            if (Get(record, "Predecessor") is Hero hero && hero.IsAlive && Coop.IsPlayerHero(hero)) __state = Prompts.Enter(hero, "the player's abdication");
        }

        private static void ScopeFinalizer(IDisposable __state) => __state?.Dispose();

        // The heir's farewell is a conversation on the player's map; the server has none to open, and would wait a day for it.
        private static bool FarewellPrefix(ref bool __result)
        {
            if (!Coop.OnServer) return true;
            __result = false;
            return false;
        }

        private static object Get(object o, string name) =>
            o == null ? null : AccessTools.Property(o.GetType(), name)?.GetValue(o, null) ?? AccessTools.Field(o.GetType(), name)?.GetValue(o);
    }
}
