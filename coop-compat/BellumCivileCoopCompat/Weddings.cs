using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.CampaignBehaviors;

namespace BellumCivileCoopCompat
{
    // Marriages into players' houses (audit row 30).
    //
    // Royal heirs. A player's house that takes in the heir to a crown gains a claim (or the heir's right) when the wedding
    // is "the player's". The server's Bellum asked that about its placeholder. The wedding is now recorded as the player
    // whose house the couple joins, and an heir married into any player's house still counts as heir.
    //
    // Offers from lords' houses. Bellum turns the game's own offers off and makes better ones to "the player": nobody on a
    // server. Now each lord's house looks, about once in Bellum's own review time, at each connected player's house as
    // Bellum does for the player (its best match, its score, its terms). Coop has offers per player already: the server
    // makes the offer through Coop, so its window, answer, waiting time and cancelling all work. Bellum's agreement (which
    // house the couple joins, the dowry) is kept on the server and sent to the player's PC, so both have the same terms,
    // and the wedding runs under them.
    internal static class Weddings
    {
        private const string B = "BellumCivile.Behaviors.";
        private const string OffersType = "GameInterface.Services.Heroes.Interfaces.MarriageOfferCampaignBehaviorInterface";
        private const string OffersService = "GameInterface.Services.Heroes.Interfaces.IMarriageOfferCampaignBehaviorInterface";
        /// <summary>Days between two offers to one player (Bellum's own number, when it has one).</summary>
        private static int _cooldown = 7;

        private static readonly List<string> Missing = new List<string>();
        private static readonly Random Chance = new Random();
        private static readonly object Owner = new object();
        private static WeakReference<Campaign> _listening = new WeakReference<Campaign>(null);
        private static Harmony _harmony;
        private static bool _hooked, _toldMissing;

        // Bellum
        private static Type _agreements, _agreement;
        private static MethodInfo _best, _create, _ready, _legal, _canFund, _weddingPrefix, _weddingFinalizer, _strategicOn, _interval, _threshold;
        private static FieldInfo _records;
        // Coop
        private static MethodInfo _createOffer, _cancelOffer, _removeEngagement, _decline, _tryGetId;
        private static PropertyInfo _offers;
        private static FieldInfo _ids;

        private static Clan _carrierHouse;
        private static object _offered;   // the agreement the server is making an offer of
        private static readonly List<string[]> Terms = new List<string[]>();   // player's PC: terms the server sent
        private static int _made, _weddings;

        /// <summary>What the server last did with an offer, newest last, for tests.</summary>
        public static readonly List<string> Log = new List<string>();

        public static string Summary() => (_made > 0 ? "; marriages offered to players " + _made : "") + (_weddings > 0 ? "; weddings under players' terms " + _weddings : "");

        public static void Install(Harmony harmony)
        {
            _harmony = harmony;
            Heirs(harmony);

            _agreements = AccessTools.TypeByName(B + "PlayerMarriageAgreementBehavior");
            _agreement = AccessTools.TypeByName("BellumCivile.PlayerMarriageAgreement");
            var helper = AccessTools.TypeByName(B + "BellumMarriageStrategyHelper");
            var options = AccessTools.TypeByName("BellumCivile.BellumCivileOptions");
            var wedding = AccessTools.TypeByName("BellumCivile.Patches.PlayerMarriageOfferWeddingPatch");
            _best = Method(helper, "FindBestPlayerClanOffer", 4);
            _create = Method(_agreement, "Create", 4);
            _ready = Method(_agreements, "Ready", 2);
            _legal = Method(_agreements, "StillLegal", 2);
            _canFund = Method(_agreements, "CanFund", 1);
            _weddingPrefix = Method(wedding, "Prefix", 3);
            _weddingFinalizer = Method(wedding, "Finalizer", 1);
            _strategicOn = Getter(options, "EnableBellumStrategicMarriageLogic");
            _interval = Getter(options, "MarriageEvaluationIntervalDays");
            _threshold = Getter(options, "MarriageAcceptanceThreshold");
            _records = _agreements == null ? null : AccessTools.Field(_agreements, "_agreements");
            if (_records == null) Missing.Add("PlayerMarriageAgreementBehavior._agreements");
            if (AccessTools.TypeByName("BellumCivile.BellumCivileConstants") is Type constants
                && AccessTools.Field(constants, "MarriagePlayerOfferCooldownDays")?.GetRawConstantValue() is int days) _cooldown = days;
            var capture = Method(_agreements, "Capture", 2);
            var hourly = Method(_agreements, "BeforeHourlyTick", 0);
            if (capture != null) harmony.Patch(capture, prefix: new HarmonyMethod(typeof(Weddings), nameof(CapturePrefix)));
            if (hourly != null) harmony.Patch(hourly, prefix: new HarmonyMethod(typeof(Weddings), nameof(HourlyPrefix)));
            Agency.Listen("match", OnTerms);
            SubModule.Log("Weddings: royal heirs who marry into a player's house, and lords' marriage offers to players.");
            if (Missing.Count > 0) SubModule.Log("Weddings: not found in this Bellum version: " + string.Join(", ", Missing));
            TryHookCoop();
        }

        private static MethodInfo Method(Type type, string name, int count)
        {
            var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
            if (method == null) Missing.Add((type?.Name ?? "?") + "." + name);
            return method;
        }

        private static MethodInfo Getter(Type type, string name)
        {
            var getter = type == null ? null : AccessTools.PropertyGetter(type, name);
            if (getter == null) Missing.Add("BellumCivileOptions." + name);
            return getter;
        }

        /// <summary>Coop's offers are patched once Coop has loaded; called at install and from the tick.</summary>
        public static void TryHookCoop()
        {
            if (_hooked || _harmony == null || Missing.Count > 0) return;
            var coop = AccessTools.TypeByName(OffersType);
            if (coop == null) return;
            _createOffer = AccessTools.DeclaredMethod(coop, "CreateMarriageOffer");
            _cancelOffer = AccessTools.DeclaredMethod(coop, "CancelMarriageOffer");
            _removeEngagement = AccessTools.DeclaredMethod(coop, "RemoveEngagement");
            _decline = AccessTools.DeclaredMethod(coop, "DeclineMarriageOffer");
            _offers = AccessTools.DeclaredProperty(coop, "PlayerMarriageOffers");
            _ids = AccessTools.Field(coop, "objectManager");
            _tryGetId = _ids == null ? null : AccessTools.Method(_ids.FieldType, "TryGetId");
            var accept = AccessTools.DeclaredMethod(coop, "AcceptMarriageOffer");
            var marry = AccessTools.DeclaredMethod(coop, "MarryHeroesViaOffer");
            if (_createOffer?.GetParameters().Length != 4 || _cancelOffer?.GetParameters().Length != 2 || _removeEngagement?.GetParameters().Length != 2
                || _decline?.GetParameters().Length != 3 || _offers == null || _tryGetId == null || accept?.GetParameters().Length != 3 || marry?.GetParameters().Length != 2)
            {
                if (!_toldMissing) SubModule.Log("Weddings: Coop's marriage offers have changed shape; lords' houses make players none.");
                _toldMissing = true;
                return;
            }
            _harmony.Patch(accept, prefix: new HarmonyMethod(typeof(Weddings), nameof(AcceptPrefix)));
            _harmony.Patch(marry, prefix: new HarmonyMethod(typeof(Weddings), nameof(MarryPrefix)), finalizer: new HarmonyMethod(typeof(Weddings), nameof(MarryFinalizer)));
            _hooked = true;
            SubModule.Log("Weddings: on the server, lords' houses offer players marriages through Coop.");
        }

        // ---- royal heirs in a player's house ----

        private static void Heirs(Harmony harmony)
        {
            var type = AccessTools.TypeByName(B + "DynasticHeirBehavior");
            var married = Method(type, "OnBeforeHeroesMarried", 3);
            if (married != null) harmony.Patch(married, prefix: new HarmonyMethod(typeof(Weddings), nameof(MarriedPrefix)), finalizer: new HarmonyMethod(typeof(Weddings), nameof(LeaveFinalizer)));
            var carrier = Method(type, "IsPlayerMarriageClaimCarrier", 2);
            if (carrier != null)
                harmony.Patch(carrier, prefix: new HarmonyMethod(typeof(Weddings), nameof(CarrierPrefix)), postfix: new HarmonyMethod(typeof(Weddings), nameof(CarrierPostfix)),
                    finalizer: new HarmonyMethod(typeof(Weddings), nameof(LeaveFinalizer)));
            var transfer = Method(type, "GetAcceptedMarriageTransferCandidate", 1);
            if (transfer != null) harmony.Patch(transfer, prefix: new HarmonyMethod(typeof(Weddings), nameof(TransferPrefix)), finalizer: new HarmonyMethod(typeof(Weddings), nameof(LeaveFinalizer)));
            var houses = Method(type, "GetDynasticCandidateClans", 1);
            if (houses != null) harmony.Patch(houses, postfix: new HarmonyMethod(typeof(Weddings), nameof(HousesPostfix)));
            var next = Method(type, "GetReigningHouseSuccessionCandidate", 1);
            if (next != null) harmony.Patch(next, postfix: new HarmonyMethod(typeof(Weddings), nameof(NextPostfix)));
            var review = Method(type, "RecalculateHeirForKingdom", 1);
            if (review != null)
            {
                _replaced = 0;
                harmony.Patch(review, prefix: new HarmonyMethod(typeof(Weddings), nameof(ReviewPrefix)), transpiler: new HarmonyMethod(typeof(Weddings), nameof(ReviewTranspiler)));
                if (_replaced == 0) Missing.Add("the player's house in DynasticHeirBehavior.RecalculateHeirForKingdom");
            }
        }

        private static int _replaced;
        private static readonly MethodInfo _hereditary = AccessTools.Method(AccessTools.TypeByName(B + "CrownAccessionBehavior"), "IsHereditaryRealm", new[] { typeof(Kingdom) });

        /// <summary>The player who leads this house, when the server may act as them now.</summary>
        private static Hero Player(Clan house) =>
            Coop.OnServer && AsPlayer.Current == null && News.OnMain && house != null && Coop.IsPlayerHero(house.Leader) ? house.Leader : null;

        private static void MarriedPrefix(Hero __0, Hero __1, out IDisposable __state)
        {
            __state = null;
            if (__0?.Clan == null || __1?.Clan == null) return;
            var house = Campaign.Current?.Models?.MarriageModel?.GetClanAfterMarriage(__0, __1);
            if (Player(house) is Hero player) __state = Prompts.Enter(player, "a wedding in their house");
        }

        private static void CarrierPrefix(Hero __1, out IDisposable __state) => __state = Player(__1?.Clan) is Hero player ? AsPlayer.Enter(player) : null;

        private static void CarrierPostfix(Hero __1, bool __result) { if (__result) _carrierHouse = __1?.Clan; }

        private static void TransferPrefix(Hero __0, out IDisposable __state) => __state = Player(__0?.Clan) is Hero player ? AsPlayer.Enter(player) : null;

        private static void LeaveFinalizer(IDisposable __state) => __state?.Dispose();

        // Bellum adds "the player's house" to those an heir may sit in; which of its members may is asked one by one
        // (PlayerHouses.Always: CalculateBestDynasticHeirForKingdom).
        private static void HousesPostfix(Kingdom __0, ref IEnumerable<Clan> __result)
        {
            if (!Coop.OnServer || __0 == null) return;
            var found = __result.ToList();
            __result = found.Concat(Clan.All.Where(c => c != null && !c.IsEliminated && !found.Contains(c) && PlayerHouses.IsHouse(c))).ToList();
        }

        // The crown an heir brought into a player's house goes to the player who leads it, as in single player.
        private static void NextPostfix(Kingdom __0, ref Hero __result)
        {
            var house = __result?.Clan;
            if (Coop.OnServer && house != null && house != __0?.RulingClan && PlayerHouses.IsHouse(house) && house.Leader != null && _hereditary?.Invoke(null, new object[] { __0 }) is false) __result = house.Leader;
        }

        private static void ReviewPrefix() => _carrierHouse = null;

        private static IEnumerable<CodeInstruction> ReviewTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var getter = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
            foreach (var code in instructions)
            {
                if (code.operand is MethodInfo called && called == getter)
                {
                    _replaced++;
                    code.operand = AccessTools.Method(typeof(Weddings), nameof(CarrierHouse));
                }
                yield return code;
            }
        }

        /// <summary>"The player's house" the heir married into: on the server, the one just found.</summary>
        public static Clan CarrierHouse() => Coop.OnServer && _carrierHouse != null ? _carrierHouse : Clan.PlayerClan;

        // ---- server: a lord's house looks for a match in a player's ----

        /// <summary>Server, every few seconds.</summary>
        public static void Tick()
        {
            TryHookCoop();
            if (!_hooked || Campaign.Current == null || _listening.TryGetTarget(out var known) && ReferenceEquals(known, Campaign.Current)) return;
            _listening = new WeakReference<Campaign>(Campaign.Current);
            CampaignEvents.DailyTickClanEvent.AddNonSerializedListener(Owner, OnDailyClan);
        }

        private static void OnDailyClan(Clan clan)
        {
            if (!Coop.OnServer || clan == null || clan.IsEliminated || clan.Kingdom == null || PlayerHouses.IsHouse(clan) || Coop.IsPlayerClan(clan)) return;
            if (!(_strategicOn.Invoke(null, null) is true)) return;
            var days = Math.Max(1, _interval.Invoke(null, null) is int n ? n : 84);
            foreach (var hero in News.Everyone().Where(h => h.Clan?.Leader == h))
            {
                bool looks;
                lock (Chance) looks = Chance.NextDouble() * days < 1;
                if (looks) Prompts.Later(() => Consider(clan, hero));
            }
        }

        /// <summary>
        /// Server: Bellum's best match between this lord's house and this player's; when it is good enough, an offer is
        /// made. The match's terms go to the player's PC first, the offer (Coop's own message) a few seconds later. For
        /// tests: what came of it.
        /// </summary>
        public static string Consider(Clan clan, Hero player)
        {
            string Done(string what)
            {
                Log.Add(clan?.StringId + " to " + player?.StringId + ": " + what);
                if (Log.Count > 100) Log.RemoveAt(0);
                return what;
            }
            if (!_hooked) return Done("offers are off");
            if (clan == null || !Prompts.CanAsk(player) || player.Clan?.Leader != player || player.IsPrisoner) return Done("the player is not there");
            var offer = Offer(player, out var id);
            if (offer == null) return Done("Coop has no offers for this player");
            if (!Free(offer)) return Done("another offer is open or was made lately");
            object match = null;
            AsPlayer.Run(player, () => match = _best.Invoke(null, new[] { clan, RemoteCalls.Behaviour(B + "FactionManagerBehavior"), RemoteCalls.Behaviour(B + "DynasticHeirBehavior"), (object)null }));
            if (match == null) return Done("no match");
            if (!(News.Get(match, "Score") is float score) || score < Convert.ToSingle(_threshold.Invoke(null, null))) return Done("no match good enough");
            if (News.Get(match, "FundingBlocked") is true) return Done("the dowry cannot be paid");
            var suitor = (Hero)News.Get(match, "Suitor");
            var candidate = (Hero)News.Get(match, "Candidate");
            var own = suitor.Clan == player.Clan ? suitor : candidate;
            var other = own == suitor ? candidate : suitor;
            // The player's own hand too, as in single player, when the couple is to live in their house.
            if (own.Clan != player.Clan || own != player && Coop.IsPlayerHero(own) || Coop.IsPlayerHero(other)
                || own == player && News.Get(News.Get(match, "Outcome"), "Destination") != player.Clan) return Done("a match with a player");
            if (Waiting() is Dictionary<Hero, Hero> engaged && engaged.Any(p => p.Key == own || p.Value == own || p.Key == other || p.Value == other)) return Done("already engaged");
            object record = null;
            AsPlayer.Run(player, () => record = Build(own, other, News.Get(News.Get(match, "Outcome"), "Destination") as Clan, Convert.ToInt32(News.Get(match, "Dowry"))));
            if (record == null) return Done("no terms");
            Agency.ToPlayer(player, "match", RemoteCalls.Encode(own), RemoteCalls.Encode(other), RemoteCalls.Encode((object)News.Get(record, "Destination")), News.Get(record, "Dowry").ToString());
            Prompts.Later(() =>
            {
                var open = Offer(player, out var key);
                if (open == null || !Free(open) || own.Spouse != null || other.Spouse != null) return;
                Records().Add(record);
                _createOffer.Invoke(Service(), new[] { key, open, own, (object)other });
                _made++;
                SubModule.Log("Weddings: " + clan.StringId + " offers " + other.StringId + " to " + own.StringId + " of " + player.StringId + "'s house (score " + score.ToString("0") + ", to live in "
                    + (News.Get(record, "Destination") as Clan)?.StringId + ", dowry " + News.Get(record, "Dowry") + ").");
            });
            return Done("offered " + other.StringId + " to " + own.StringId);
        }

        private static object Build(Hero own, Hero other, Clan destination, int dowry)
        {
            if (own == null || other == null || destination == null) return null;
            var record = _create.Invoke(null, new object[] { own, other, destination, false });
            AccessTools.Field(_agreement, "Dowry").SetValue(record, dowry);
            return record;
        }

        private static IList Records() => (IList)_records.GetValue(RemoteCalls.Behaviour(_agreements.FullName));

        private static object Find(Hero a, Hero b) => Records().Cast<object>().FirstOrDefault(r => r != null
            && (News.Get(r, "Player") == a && News.Get(r, "Other") == b || News.Get(r, "Player") == b && News.Get(r, "Other") == a));

        // ---- Coop's offers ----

        private static object Service() => Coop.Service(OffersService);

        private static string Id(Hero hero)
        {
            var args = new object[] { hero, null };
            return _tryGetId.Invoke(_ids.GetValue(Service()), args) is true ? (string)args[1] : null;
        }

        private static object Offer(Hero player, out string id)
        {
            id = Service() == null ? null : Id(player);
            return id == null ? null : ((IDictionary)_offers.GetValue(Service(), null))[id];
        }

        private static bool Free(object offer) => News.Get(offer, "CurrentOfferedPlayerClanHeroId") == null
            && (Ticks(CampaignTime.Now) - Convert.ToInt64(News.Get(offer, "LastMarriageOfferTimeNumTicks"))) / (double)Ticks(CampaignTime.Days(1f)) >= _cooldown;

        private static readonly FieldInfo TimeTicks = AccessTools.Field(typeof(CampaignTime), "_numTicks");

        private static long Ticks(CampaignTime time) => Convert.ToInt64(TimeTicks.GetValue(time));

        /// <summary>The couples promised but not yet free to wed.</summary>
        private static Dictionary<Hero, Hero> Waiting() => Campaign.Current?.GetCampaignBehavior<MarriageOfferCampaignBehavior>() is MarriageOfferCampaignBehavior game
            ? AccessTools.Field(typeof(MarriageOfferCampaignBehavior), "_acceptedMarriageOffersThatWaitingForAvailability")?.GetValue(game) as Dictionary<Hero, Hero> : null;

        // The player accepted, on the server: Bellum's own last checks, for that player.
        private static bool AcceptPrefix(object __instance, string __0, string __1, string __2)
        {
            foreach (var record in Records().Cast<object>().Where(r => r != null).ToList())
            {
                var own = News.Get(record, "Player") as Hero;
                var other = News.Get(record, "Other") as Hero;
                if (own == null || other == null || Id(own) != __1 || Id(other) != __2) continue;
                var player = own.Clan?.Leader;
                if (!Coop.IsPlayerHero(player) || Id(player) != __0) return true;
                var args = new[] { record, null };
                var agreed = false;
                AsPlayer.Run(player, () => agreed = _legal.Invoke(null, args) is true && _canFund.Invoke(null, new[] { record }) is true);
                if (agreed)
                {
                    AccessTools.Field(_agreement, "Accepted").SetValue(record, true);
                    return true;
                }
                Agency.ToPlayer(player, "notice", args[1]?.ToString() ?? "The dowry can no longer be paid.");
                _decline.Invoke(__instance, new object[] { __0, __1, __2 });
                Records().Remove(record);
                SubModule.Log("Weddings: " + own.StringId + " and " + other.StringId + " can no longer marry on the agreed terms; the offer was withdrawn.");
                return false;
            }
            return true;
        }

        private sealed class Wedding
        {
            public IDisposable As;
            public object Scope, Record;
        }

        // Coop marries the couple: under Bellum's agreement, as in single player.
        private static bool MarryPrefix(Hero __0, Hero __1, out Wedding __state)
        {
            __state = null;
            var record = Find(__0, __1);
            var player = (News.Get(record, "PlayerHouse") as Clan)?.Leader;
            if (record == null || !Coop.IsPlayerHero(player)) return true;
            var state = new Wedding { Record = record, As = Prompts.Enter(player, "a wedding in their house") };
            var args = new object[] { __0, __1, null };
            var goes = state.As != null && _weddingPrefix.Invoke(null, args) is true;
            state.Scope = args[2];
            __state = state;
            if (!goes) SubModule.Log("Weddings: Bellum called off the wedding of " + __0.StringId + " and " + __1.StringId + ".");
            return goes;
        }

        private static void MarryFinalizer(Hero __0, Hero __1, Wedding __state)
        {
            if (__state == null) return;
            try
            {
                if (__state.Scope != null) _weddingFinalizer.Invoke(null, new[] { __state.Scope });
                Records().Remove(__state.Record);
                if (__0.Spouse == __1) _weddings++;
            }
            finally { __state.As?.Dispose(); }
        }

        // Bellum drops an agreement whose offer the game no longer has. On the server the offers are Coop's, one per player.
        private static bool HourlyPrefix()
        {
            if (!Coop.OnServer) return true;
            if (!_hooked || Service() == null || !News.OnMain) return false;
            var waiting = Waiting();
            foreach (var record in Records().Cast<object>().ToList())
            {
                var own = News.Get(record, "Player") as Hero;
                var other = News.Get(record, "Other") as Hero;
                var player = (News.Get(record, "PlayerHouse") as Clan)?.Leader;
                var queued = own != null && waiting != null && waiting.TryGetValue(own, out var partner) && partner == other;
                var offer = player == null ? null : Offer(player, out _);
                var active = own != null && other != null && offer != null
                    && News.Get(offer, "CurrentOfferedPlayerClanHeroId") as string == Id(own) && News.Get(offer, "CurrentOfferedOtherClanHeroId") as string == Id(other);
                if (!queued && !active) { Records().Remove(record); continue; }
                if (!Coop.IsPlayerHero(player)) continue;
                var args = new[] { record, null };
                var legal = true;
                AsPlayer.Run(player, () => legal = _legal.Invoke(null, args) is true);
                if (legal) continue;
                if (queued) _removeEngagement.Invoke(Service(), new object[] { waiting, own });
                if (active) _cancelOffer.Invoke(Service(), new[] { Id(player), offer });
                Records().Remove(record);
                if (args[1] != null) Agency.ToPlayer(player, "notice", args[1].ToString());
                SubModule.Log("Weddings: the match of " + own.StringId + " and " + other.StringId + " was dropped: " + args[1]);
            }
            return false;
        }

        // ---- player's PC: the server's terms, not this PC's reckoning ----

        private static void OnTerms(string[] args)
        {
            if (args.Length < 4) return;
            Terms.RemoveAll(t => t[0] == args[0] && t[1] == args[1]);
            Terms.Add(args);
            if (Terms.Count > 10) Terms.RemoveAt(0);
        }

        private static bool CapturePrefix(object __instance, Hero __0, Hero __1, ref bool __result)
        {
            if (!Coop.OnPlayerPc || !(_strategicOn.Invoke(null, null) is true)) return true;
            var native = Campaign.Current?.GetCampaignBehavior<MarriageOfferCampaignBehavior>();
            if (native == null || News.Get(native, "IsThereActiveMarriageOffer") is true) return true;
            foreach (var sent in Terms.ToList())
            {
                if (RemoteCalls.Decode(sent[0], typeof(Hero), Hero.MainHero) != __0 || RemoteCalls.Decode(sent[1], typeof(Hero), Hero.MainHero) != __1) continue;
                Terms.Remove(sent);
                int.TryParse(sent[3], out var dowry);
                var record = Build(__0, __1, RemoteCalls.Decode(sent[2], typeof(Clan), Hero.MainHero) as Clan, dowry);
                if (record == null) return true;
                ((IList)_records.GetValue(__instance)).Add(record);
                __result = true;
                return false;
            }
            return true;
        }
    }
}
