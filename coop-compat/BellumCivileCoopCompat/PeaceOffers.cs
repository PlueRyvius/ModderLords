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
    // Player agency, terms in a civil war or claim feud (docs/BELLUM-COOP-COVERAGE.md, stage 3): a player who rules one
    // side is asked before their war ends.
    //
    // When both sides are weary, or the other side's council votes terms, Bellum sends a courier to "the player" if they
    // rule the side that must agree, and the war goes on until they accept. On the server that was the placeholder, so
    // a player ruler's civil war was ended over their head. Now, on the server:
    // - Bellum's "does the player rule this side?" means any player (PlayerHouses.Always), so the courier is sent.
    // - The courier's notice is a map notice, which a server can't show. Its letter (Bellum's own question, with the terms)
    //   goes straight to that ruler (Prompts), and their answer is Bellum's: accept, or continue the conflict. Unanswered:
    //   the conflict continues, and Bellum may offer again later.
    // - A ruler who is not connected keeps the courier until it expires (Bellum's own deadline); then the offer lapses.
    // - Bellum asks one player. When players rule both weary sides, the second is asked after the first accepts.
    public static class PeaceOffers
    {
        private static MethodInfo _process, _inspect, _decline, _isExhaustion, _war, _remove, _queue;
        private static FieldInfo _couriers, _first, _second, _consent, _expires, _delivered;
        private static readonly ConditionalWeakTable<object, object> Shown = new ConditionalWeakTable<object, object>();
        /// <summary>Couriers to the second player ruler, whose opponent has already accepted.</summary>
        private static readonly ConditionalWeakTable<object, object> Second = new ConditionalWeakTable<object, object>();

        private static readonly Prompts.Site Terms = new Prompts.Site("", "", null, Prompts.Fallback.No, "terms to end an internal war");

        public static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName(InternalPeace.Behavior);
            var notice = AccessTools.TypeByName("BellumCivile.InternalPeaceCourierNotice");
            if (type != null && notice != null)
            {
                _process = AccessTools.Method(type, "ProcessCourier", new[] { typeof(string), typeof(Kingdom), typeof(Kingdom) });
                _inspect = AccessTools.Method(type, "InspectCourier", new[] { notice });
                _decline = AccessTools.Method(type, "DeclineCourier");
                _isExhaustion = AccessTools.Method(type, "IsExhaustionOffer", new[] { typeof(string) });
                _war = AccessTools.Method(type, "GetCourierWar", new[] { typeof(Kingdom), typeof(Kingdom) });
                _remove = AccessTools.Method(type, "Remove", new[] { typeof(string) });
                _queue = AccessTools.Method(type, "QueueSettlementWithReason");
                _couriers = AccessTools.Field(type, "_couriers");
                _first = AccessTools.Field(type, "_first");
                _second = AccessTools.Field(type, "_second");
                _consent = AccessTools.Field(type, "_consentLeader");
                _expires = AccessTools.Field(notice, "ExpiresDay");
                _delivered = AccessTools.Field(notice, "Delivered");
            }
            var respond = type == null || notice == null ? null : AccessTools.Method(type, "RespondToCourier", new[] { notice, typeof(bool) });
            if (new object[] { _process, _inspect, _decline, _isExhaustion, _war, _remove, _queue, _couriers, _first, _second, _consent, _expires, _delivered, respond }.Any(m => m == null)
                || _queue.GetParameters().Length != 6 || _decline.GetParameters().Length != 2)
            {
                SubModule.Log("Peace offers: not found in this Bellum version: the couriers (InternalPeaceSettlementBehavior.ProcessCourier, InspectCourier, RespondToCourier).");
                return;
            }
            harmony.Patch(_process, prefix: new HarmonyMethod(typeof(PeaceOffers), nameof(ProcessPrefix)) { priority = Priority.First });
            harmony.Patch(respond, prefix: new HarmonyMethod(typeof(PeaceOffers), nameof(RespondPrefix)), postfix: new HarmonyMethod(typeof(PeaceOffers), nameof(RespondPostfix)));
            SubModule.Log("Peace offers: on the server, terms to end a civil war or feud are put to the player who rules that side.");
        }

        // Bellum's settlement tick, for a courier waiting on the ruler of `second`.
        private static bool ProcessPrefix(object __instance, string __0, Kingdom __1, Kingdom __2)
        {
            var ruler = __2?.RulingClan?.Leader;
            if (!Coop.OnServer || AsPlayer.Current != null || !Coop.IsPlayerHero(ruler))
                return true;
            var courier = Courier(__instance, __0);
            if (!Prompts.CanAsk(ruler))
            {
                if (courier == null || CampaignTime.Now.ToDays >= (float)_expires.GetValue(courier))
                    _decline.Invoke(__instance, new[] { __0, _war.Invoke(null, new object[] { __1, __2 }) });
                return false;
            }
            if (courier != null) _delivered.SetValue(courier, true);   // no map notice on the server
            Prompts.InFrame(ruler, Terms, () =>
            {
                _process.Invoke(__instance, new object[] { __0, __1, __2 });   // Bellum's own checks and deadline
                var now = Courier(__instance, __0);
                if (now == null || Shown.TryGetValue(now, out _)) return;
                Shown.Add(now, now);
                _inspect.Invoke(__instance, new[] { now });
            });
            return false;
        }

        private sealed class Answered
        {
            public string Key;
            public Kingdom First, Second;
            public bool Weary;
        }

        private static void RespondPrefix(object __instance, object __0, bool __1, out Answered __state)
        {
            __state = null;
            if (!Coop.OnServer || !__1 || __0 == null || Second.TryGetValue(__0, out _))
                return;
            var key = AccessTools.Field(__0.GetType(), "ConflictId")?.GetValue(__0) as string;
            if (key == null || !ReferenceEquals(Courier(__instance, key), __0))
                return;
            __state = new Answered
            {
                Key = key, First = Realm(_first, __instance, key), Second = Realm(_second, __instance, key), Weary = _isExhaustion.Invoke(__instance, new object[] { key }) is true,
            };
        }

        // Accepted. A weary peace nobody voted on needs the other ruler too, when that is a player.
        private static void RespondPostfix(object __instance, Answered __state)
        {
            if (__state == null || !__state.Weary || !Coop.IsPlayerHero(__state.First?.RulingClan?.Leader))
                return;
            var key = __state.Key;
            if (!((IDictionary)_first.GetValue(__instance)).Contains(key) || ((IDictionary)_consent.GetValue(__instance)).Contains(key))
                return;   // not accepted after all: Bellum withdrew the offer
            var reason = ((IDictionary)AccessTools.Field(__instance.GetType(), "_settlementReason").GetValue(__instance))[key];
            _remove.Invoke(__instance, new object[] { key });
            var asked = _queue.Invoke(__instance, new[] { __state.Second, __state.First, null, true, false, reason }) is true;
            var courier = Courier(__instance, key);
            if (asked && courier != null) Second.Add(courier, courier);
            SubModule.Log("Peace offers: " + __state.Second?.StringId + " accepts; " + __state.First.StringId + ", also a player's, " + (asked ? "is asked next." : "is not asked (Bellum withdrew the offer); the war goes on."));
        }

        private static object Courier(object behavior, string key) => ((IDictionary)_couriers.GetValue(behavior))[key];

        private static Kingdom Realm(FieldInfo ids, object behavior, string key)
        {
            var id = ((IDictionary)ids.GetValue(behavior))[key] as string;
            return id == null ? null : Kingdom.All.FirstOrDefault(k => k.StringId == id);
        }
    }
}
