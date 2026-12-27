using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Player agency, royal elections (docs/BELLUM-COOP-COVERAGE.md, stage 3): each player's house casts its own vote, and
    // a player who is elected gets the crown.
    //
    // When an elective realm chooses its sovereign, Bellum freezes the ballot, asks "the player" to confirm or change
    // their support, and waits for that answer. On the server "the player" is a placeholder, so Bellum's AI voted for
    // every player's house and nobody was asked or waited for. Now, on the server:
    // - A player's vote is theirs (PlayerHouses.Always): the AI no longer picks it, and what they chose is kept.
    // - Once the ballot is frozen, each connected player in the realm gets Bellum's question, as that player (Prompts).
    //   The crown is settled when all of them have answered. Unanswered: the support they already gave stands (none, if
    //   they gave none). A player who is not connected, or leaves, is not waited for.
    // - Bellum keeps one "the player has confirmed" mark for a ballot. With several players it is kept per player here,
    //   and Bellum's own mark is taken off again, or the first answer would close the vote to the others.
    // - PlayersNotAi keeps players' clans out of a crown's line of heirs. The winner of an election is not drawn in by a
    //   bloodline: while Bellum settles that accession, the elected player's clan may take the crown (Crowning). Without
    //   this Bellum found its winner "unavailable" and opened an emergency vote instead.
    public static class Elections
    {
        private const string Behavior = "BellumCivile.Behaviors.ElectiveSuccessionBehavior";

        private sealed class Ballot
        {
            public readonly HashSet<Clan> Confirmed = new HashSet<Clan>();
            public readonly Dictionary<Clan, DateTime> Asked = new Dictionary<Clan, DateTime>();
        }

        private static readonly ConditionalWeakTable<object, Ballot> Ballots = new ConditionalWeakTable<object, Ballot>();
        [ThreadStatic] private static Stack<object> _accessions;

        private static PropertyInfo _instance;
        private static FieldInfo _elections, _inquiry;
        private static MethodInfo _get, _ask, _confirm;

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var type = AccessTools.TypeByName(Behavior);
            _instance = type == null ? null : AccessTools.Property(type, "Instance");
            _elections = type == null ? null : AccessTools.Field(type, "_elections");
            _inquiry = type == null ? null : AccessTools.Field(type, "_inquiry");
            _get = type == null ? null : AccessTools.Method(type, "Get", new[] { typeof(Kingdom) });
            _ask = type == null ? null : AccessTools.Method(type, "ProcessInquiry");
            _confirm = type == null ? null : AccessTools.Method(type, "ConfirmInquiry");
            var select = type == null ? null : AccessTools.Method(type, "SelectSuccessor");
            var refresh = type == null ? null : AccessTools.Method(type, "Refresh");
            if (_instance == null || _elections == null || _inquiry == null || _get == null || _ask == null || _confirm == null || select == null || refresh == null
                || _confirm.GetParameters().Length != 2 || select.GetParameters().Length != 1)
            {
                missing.Add("the election question (ElectiveSuccessionBehavior.SelectSuccessor, ProcessInquiry, ConfirmInquiry, Refresh)");
                _ask = null;
            }
            else
            {
                harmony.Patch(select, prefix: new HarmonyMethod(typeof(Elections), nameof(SelectPrefix)), postfix: new HarmonyMethod(typeof(Elections), nameof(SelectPostfix)));
                harmony.Patch(_confirm, postfix: new HarmonyMethod(typeof(Elections), nameof(ConfirmPostfix)));
                harmony.Patch(refresh, postfix: new HarmonyMethod(typeof(Elections), nameof(RefreshPostfix)));
            }

            var accession = AccessTools.TypeByName(CrownAccession.Accession);
            var resolve = accession == null ? null : AccessTools.Method(accession, "Resolve");
            if (resolve == null || resolve.GetParameters().Length != 1)
                missing.Add("CrownAccessionBehavior.Resolve");
            else
                harmony.Patch(resolve, prefix: new HarmonyMethod(typeof(Elections), nameof(ResolvePrefix)), finalizer: new HarmonyMethod(typeof(Elections), nameof(ResolveFinalizer)));

            SubModule.Log("Elections: on the server each connected player casts their house's vote for a sovereign, and an elected player is crowned.");
            if (missing.Count > 0)
                SubModule.Log("Elections: not found in this Bellum version: " + string.Join("; ", missing));
        }

        // ---- the elected player's crown ----

        private static void ResolvePrefix(object __0) => (_accessions ?? (_accessions = new Stack<object>())).Push(__0);

        private static Exception ResolveFinalizer(Exception __exception)
        {
            if (_accessions != null && _accessions.Count > 0) _accessions.Pop();
            return __exception;
        }

        /// <summary>Whether Bellum is now settling an election this clan's leader won.</summary>
        public static bool Crowning(object who)
        {
            if (!(who is Clan clan) || _accessions == null || _accessions.Count == 0)
                return false;
            var accession = _accessions.Peek();
            return Is(accession, "ElectiveElection") && Read(accession, "Heir") is Hero heir && heir.Clan == clan;
        }

        // ---- the vote ----

        private static void SelectPrefix(object __0, out object __state) => __state = Read(__0, "Heir");

        // Bellum has counted the ballot. While a connected player has not answered, it is as if Bellum still waited.
        private static void SelectPostfix(object __instance, object __0, object __state, ref bool __result)
        {
            if (!Coop.OnServer || !__result || Is(__0, "Emergency"))
                return;
            var record = _get.Invoke(__instance, new[] { Read(__0, "Realm") });
            if (record == null || !Votes(record).Any(v => Waiting(record, v)))
                return;
            AccessTools.Field(__0.GetType(), "Heir")?.SetValue(__0, __state);
            __result = false;
        }

        private static bool Waiting(object record, object vote)
        {
            if (!Asks(vote, out var clan, out _))
                return false;
            var ballot = Ballots.GetOrCreateValue(record);
            // A question that was lost never holds a crown for longer than two answers would take.
            return !ballot.Confirmed.Contains(clan)
                && (!ballot.Asked.TryGetValue(clan, out var at) || (DateTime.UtcNow - at).TotalSeconds < 2 * Prompts.AnswerSeconds + 60);
        }

        /// <summary>Whether this vote is a connected player's to cast.</summary>
        private static bool Asks(object vote, out Clan clan, out Hero hero)
        {
            clan = Read(vote, "Clan") as Clan;
            hero = clan?.Leader;
            return Prompts.CanAsk(hero) && ReferenceEquals(Read(vote, "Speaker"), hero);
        }

        // The ballot was made again (a voter or candidate died or left): everybody is asked about the new one.
        private static void RefreshPostfix(object __0)
        {
            if (__0 == null || !Ballots.TryGetValue(__0, out var ballot))
                return;
            ballot.Confirmed.Clear();
            ballot.Asked.Clear();
        }

        // A player confirmed, as themself. Bellum's single mark becomes theirs alone.
        private static void ConfirmPostfix(object __0)
        {
            var clan = AsPlayer.Current?.Clan;
            if (!Coop.OnServer || __0 == null || clan == null)
                return;
            var ballot = Ballots.GetOrCreateValue(__0);
            if (Is(__0, "PlayerConfirmed"))
            {
                ballot.Confirmed.Add(clan);
                Write(__0, "PlayerConfirmed", false);
            }
            else ballot.Asked.Remove(clan);   // their choice is no longer on the ballot: ask again
        }

        /// <summary>Server, every few seconds: puts a frozen ballot to the connected players who have not had it.</summary>
        public static void Tick()
        {
            if (_ask == null || !Coop.OnServer || AsPlayer.Current != null || !(_instance.GetValue(null, null) is object behavior))
                return;
            foreach (var record in ((_elections.GetValue(behavior) as IEnumerable) ?? new object[0]).Cast<object>().ToList())
            {
                if (record == null || !Is(record, "Frozen") || Is(record, "Completed") || !(Read(record, "Finalists") is ICollection finalists) || finalists.Count == 0)
                    continue;
                foreach (var vote in Votes(record).ToList())
                {
                    if (!Asks(vote, out var clan, out var hero)) continue;
                    var ballot = Ballots.GetOrCreateValue(record);
                    if (ballot.Confirmed.Contains(clan) || ballot.Asked.ContainsKey(clan)) continue;
                    ballot.Asked[clan] = DateTime.UtcNow;
                    Ask(behavior, record, vote, hero);
                }
            }
        }

        private static void Ask(object behavior, object record, object vote, Hero hero)
        {
            // "Confirm support" unanswered: what they support stands. The list behind "Change support" unanswered: the same,
            // and not the list's first name.
            Prompts.Site site = null;
            site = new Prompts.Site("", "", null, Prompts.Fallback.Yes, "the election of a sovereign")
            {
                Unanswered = (i, a) => Prompts.InFrame(hero, site, () => _confirm.Invoke(behavior, new[] { record, Read(vote, "Supported") })),
            };
            Write(record, "PlayerConfirmed", false);
            _inquiry.SetValue(behavior, null);
            try { Prompts.InFrame(hero, site, () => _ask.Invoke(behavior, null)); }
            finally { _inquiry.SetValue(behavior, null); }   // Bellum's "a question is open" mark would keep the next player from being asked
        }

        // ---- Bellum's records ----

        private static IEnumerable<object> Votes(object record) => ((Read(record, "Votes") as IEnumerable) ?? new object[0]).Cast<object>();

        private static bool Is(object instance, string member) => Read(instance, member) is true;

        private static object Read(object instance, string member)
        {
            if (instance == null) return null;
            var field = AccessTools.Field(instance.GetType(), member);
            return field != null ? field.GetValue(instance) : AccessTools.Property(instance.GetType(), member)?.GetValue(instance, null);
        }

        private static void Write(object instance, string member, object value)
        {
            var field = AccessTools.Field(instance.GetType(), member);
            if (field != null) field.SetValue(instance, value);
            else AccessTools.Property(instance.GetType(), member)?.SetValue(instance, value, null);
        }
    }
}
