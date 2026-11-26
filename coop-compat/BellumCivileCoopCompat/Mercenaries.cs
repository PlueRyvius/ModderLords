using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Party;

namespace BellumCivileCoopCompat
{
    // A relative leaving to found a mercenary company in co-op (docs/BELLUM-COOP-COVERAGE.md, stage 4d): a lord of the
    // player's house says farewell in conversation, and the player supports, blesses, asks them to stay or forbids it
    // (DynamicMercenaryBandBehavior).
    //
    // Bellum queues such a departure only for "the player's" house, and opens the farewell from its map screen. On a
    // dedicated server the player is Coop's placeholder, so a player's family was kept from Bellum's evaluation (the
    // departure would have happened unasked; PlayersNotAi). Now:
    //  - Server: a connected player's house is evaluated as that player's, so Bellum queues the departure for them.
    //    Bellum's tick for the departures (it needs a map screen) is replaced: a relative riding with the player asks for
    //    the farewell on the player's PC, again until answered; one who is away leaves at once, and Bellum's farewell
    //    letter reaches the player as a notice. The player's answer is carried out as the player: Bellum's own choice (its
    //    rolls for whether the relative obeys) and its outcome (the company, the 25000 denars, the relations).
    //  - Player's PC: the farewell opens as a map conversation, from the server's departures (StateMirror); the answer
    //    goes to the server.
    public static class Mercenaries
    {
        private const string BehaviourType = "BellumCivile.Behaviors.DynamicMercenaryBandBehavior";
        private static readonly TimeSpan AskAgain = TimeSpan.FromSeconds(15);
        private static readonly Dictionary<string, DateTime> Asked = new Dictionary<string, DateTime>();
        private static DateTime _next;
        private static int _queued, _asked, _letters, _sent, _done;

        public static string Summary() =>
            (_queued > 0 ? "; mercenary departures queued for players " + _queued : "")
            + (_asked > 0 ? "; farewells asked " + _asked : "") + (_letters > 0 ? "; farewell letters " + _letters : "")
            + (_done > 0 ? "; farewells answered for players " + _done : _sent > 0 ? "; farewell answers sent " + _sent : "");

        private static readonly string[] Choices = { "ChooseSupportedDeparture", "ChooseBlessedDeparture", "ChooseAskedDeparture", "ChooseForbiddenDeparture" };

        public static void Install(Harmony harmony)
        {
            var type = AccessTools.TypeByName(BehaviourType);
            var missing = B.Missing().ToList();
            if (type == null || missing.Count > 0)
            {
                SubModule.Log("Mercenaries: Bellum's family mercenary departures not found (" + string.Join(", ", missing) + "); a player's family stays as it is.");
                return;
            }
            harmony.Patch(AccessTools.Method(type, "EvaluateClan"), prefix: new HarmonyMethod(typeof(Mercenaries), nameof(EvaluatePrefix)) { priority = Priority.Low },
                finalizer: new HarmonyMethod(typeof(Mercenaries), nameof(Leave)));
            harmony.Patch(AccessTools.Method(type, "OnTick"), prefix: new HarmonyMethod(typeof(Mercenaries), nameof(TickPrefix)));
            harmony.Patch(AccessTools.Method(type, "ShowAwayDepartureLetter"), prefix: new HarmonyMethod(typeof(Mercenaries), nameof(LetterPrefix)));
            foreach (var name in Choices)
                harmony.Patch(AccessTools.Method(type, name), postfix: new HarmonyMethod(typeof(Mercenaries), nameof(ChoicePostfix)));
            Agency.Handle("farewell", OnAnswer);
            Agency.Listen("farewell", OnAsk);
            SubModule.Log("Mercenaries: a connected player's relative asks them before leaving for a mercenary company, and the answer is carried out on the server.");
        }

        // ---- server ----

        // A connected player's house is evaluated as that player's (PlayersNotAi lets it through when the player can be
        // asked), so Bellum queues the departure for them.
        private static void EvaluatePrefix(Clan clan, out IDisposable __state)
        {
            __state = null;
            if (!Coop.OnServer || AsPlayer.Current != null || clan?.Leader == null || !Coop.IsPlayerClan(clan) || !Prompts.CanAsk(clan.Leader))
                return;
            var before = B.IntentCount();
            __state = new Evaluation(AsPlayer.Enter(clan.Leader), before, clan);
        }

        private sealed class Evaluation : IDisposable
        {
            private readonly IDisposable _scope;
            private readonly int _before;
            private readonly Clan _clan;

            public Evaluation(IDisposable scope, int before, Clan clan) { _scope = scope; _before = before; _clan = clan; }

            public void Dispose()
            {
                _scope?.Dispose();
                if (B.IntentCount() > _before)
                {
                    _queued++;
                    SubModule.Log("Mercenaries: a departure from " + _clan.StringId + " is queued for its player.");
                }
            }
        }

        private static Exception Leave(Exception __exception, IDisposable __state)
        {
            __state?.Dispose();
            return __exception;
        }

        // Bellum's tick presents and resolves departures on its map screen; on the server this does it for the players.
        private static bool TickPrefix(object __instance)
        {
            if (!Coop.OnServer)
                return true;
            if (DateTime.UtcNow < _next)
                return false;
            _next = DateTime.UtcNow.AddSeconds(1);
            try
            {
                B.Repair?.Invoke(__instance, null);
                B.Ensure?.Invoke(__instance, null);
                B.Migrate?.Invoke(__instance, null);
                foreach (var intent in B.Intents(__instance).ToList())
                    Present(__instance, intent);
            }
            catch (Exception ex)
            {
                SubModule.Log("Mercenaries: the departures tick threw: " + ex.GetBaseException().Message);
            }
            return false;
        }

        private static void Present(object behaviour, object intent)
        {
            var id = B.HeroId(intent);
            var hero = Hero.FindFirst(h => h.StringId == id);
            var leader = hero?.Clan?.Leader;
            if (hero == null || !hero.IsAlive || hero.Clan == null || !Coop.IsPlayerClan(hero.Clan) || leader == hero)
            {
                B.Remove.Invoke(behaviour, new[] { intent });
                return;
            }
            if (!Prompts.CanAsk(leader))
                return;   // the player is away; the departure waits for them
            if (B.Decided(intent))
            {
                // Answered, but not yet carried out (a company could not be placed yet, or the support was not affordable).
                Resolve(behaviour, intent, hero, leader);
                return;
            }
            if (!(B.CanPlace.Invoke(behaviour, new object[] { hero, true }) is true))
                return;
            if (hero.PartyBelongedTo != null && hero.PartyBelongedTo == leader.PartyBelongedTo)
            {
                if (Asked.TryGetValue(id, out var at) && DateTime.UtcNow - at < AskAgain)
                    return;
                if (Agency.ToPlayer(leader, "farewell", id))
                {
                    Asked[id] = DateTime.UtcNow;
                    _asked++;
                }
                return;
            }
            // Away from the player: Bellum's letter (as the player), which reaches them as a notice.
            AsPlayer.Run(leader, () => B.Away.Invoke(behaviour, new[] { intent, (object)hero }));
        }

        private static void Resolve(object behaviour, object intent, Hero hero, Hero leader)
        {
            var before = hero.Clan;
            AsPlayer.Run(leader, () => B.Direct.Invoke(behaviour, new[] { intent, (object)hero }));
            if (!B.Intents(behaviour).Contains(intent))
            {
                Asked.Remove(hero.StringId);
                SubModule.Log("Mercenaries: " + leader.StringId + "'s answer for " + hero.StringId + " carried out: " + B.Resolution(intent) + "; "
                    + (hero.Clan == before ? "stays in " + before?.StringId : "now of " + hero.Clan?.StringId) + ".");
            }
        }

        // Server: Bellum's farewell letter, to the player as a notice.
        private static bool LetterPrefix(Hero hero, object placement)
        {
            if (!Coop.OnServer)
                return true;
            var company = AccessTools.Property(placement?.GetType(), "Company")?.GetValue(placement, null) as Clan
                ?? AccessTools.Field(placement?.GetType(), "Company")?.GetValue(placement) as Clan;
            var source = AccessTools.Property(placement?.GetType(), "SourceClan")?.GetValue(placement, null) as Clan
                ?? AccessTools.Field(placement?.GetType(), "SourceClan")?.GetValue(placement) as Clan;
            var leader = source?.Leader;
            if (leader != null && Agency.ToPlayer(leader, "notice", hero?.Name + " has left the " + source?.Name + " for the " + company?.Name
                    + ", sending word by letter: they could not say farewell in person."))
                _letters++;
            SubModule.Log("Mercenaries: " + hero?.StringId + " left " + source?.StringId + " for " + company?.StringId + " while away from its player.");
            return false;
        }

        // Server: the player's answer, as the player: Bellum's choice, then its outcome.
        private static void OnAnswer(Hero sender, string[] args)
        {
            if (args.Length < 2 || sender == null)
                return;
            var behaviour = RemoteCalls.Behaviour(BehaviourType);
            var hero = Hero.FindFirst(h => h.StringId == args[0]);
            var choice = Choices.FirstOrDefault(c => c == args[1]);
            var intent = behaviour == null || hero == null ? null : B.Intents(behaviour).FirstOrDefault(i => B.HeroId(i) == hero.StringId);
            string outcome;
            if (intent == null || choice == null)
                outcome = "no departure of theirs awaits an answer";
            else if (hero.Clan?.Leader != sender)
                outcome = "the departure is not the player's to answer";
            else if (B.Decided(intent))
                outcome = "already answered";
            else
            {
                outcome = "answered";
                AsPlayer.Run(sender, () =>
                {
                    B.Active.SetValue(behaviour, hero.StringId);
                    try { AccessTools.Method(behaviour.GetType(), choice).Invoke(behaviour, null); }
                    finally { B.Active.SetValue(behaviour, null); }
                });
                var resolution = B.Resolution(intent);
                if (args.Length > 2 && args[2] != resolution)
                {
                    SubModule.Log("Mercenaries: " + hero.StringId + " answered " + resolution + " on the server, " + args[2] + " on the player's PC.");
                    Agency.ToPlayer(sender, "notice", hero.Name + (resolution.EndsWith("Stay") ? " thinks better of it and stays with the family." : " has changed their mind and leaves after all."));
                }
                _done++;
                Resolve(behaviour, intent, hero, sender);
                outcome += ", " + resolution;
            }
            SubModule.Log("Mercenaries: " + sender.StringId + "'s " + args[1] + " for " + args[0] + ": " + outcome + ".");
        }

        // ---- player's PC ----

        // The server asks for the farewell: it opens as a map conversation, unless the player is busy (asked again later).
        private static void OnAsk(string[] args)
        {
            var behaviour = args.Length > 0 ? RemoteCalls.Behaviour(BehaviourType) : null;
            var hero = behaviour == null ? null : Hero.FindFirst(h => h.StringId == args[0]);
            if (hero?.CharacterObject == null || PartyBase.MainParty == null || !(B.CanPresent.Invoke(null, null) is true))
                return;
            if (!B.Intents(behaviour).Any(i => B.HeroId(i) == hero.StringId))
                return;   // the server's departures have not reached this PC yet; asked again later
            B.Active.SetValue(behaviour, hero.StringId);
            Campaign.Current.CurrentConversationContext = ConversationContext.Default;
            CampaignMapConversation.OpenConversation(new ConversationCharacterData(CharacterObject.PlayerCharacter, PartyBase.MainParty),
                new ConversationCharacterData(hero.CharacterObject, PartyBase.MainParty));
            SubModule.Log("Mercenaries: " + hero.StringId + "'s farewell opened.");
        }

        // The player's answer: Bellum's own choice runs here for the conversation's reply; the server carries it out.
        private static void ChoicePostfix(object __instance, MethodBase __originalMethod)
        {
            if (!Coop.OnPlayerPc)
                return;
            var id = B.Active.GetValue(__instance) as string ?? Hero.OneToOneConversationHero?.StringId;
            var intent = B.Intents(__instance).FirstOrDefault(i => B.HeroId(i) == id);
            if (id != null && Agency.ToServer("farewell", id, __originalMethod.Name, intent == null ? "" : B.Resolution(intent)))
            {
                _sent++;
                SubModule.Log("Mercenaries: " + id + "'s " + __originalMethod.Name + " sent to the server.");
            }
        }

        // Bellum's members, looked up once.
        private static class B
        {
            private static readonly Type Behaviour = AccessTools.TypeByName(BehaviourType);
            private static readonly Type Intent = AccessTools.TypeByName("BellumCivile.DynamicMercenaryDepartureIntent");
            private static readonly FieldInfo List = F("_playerDepartureIntents");
            public static readonly FieldInfo Active = F("_activeDepartureConversationHeroId");
            public static readonly MethodInfo Remove = M("RemovePlayerDepartureIntent"), CanPlace = M("CanPlaceCandidateNow"), Direct = M("ResolveDirectPlayerDeparture"),
                Away = M("ResolveAwayPlayerDeparture"), CanPresent = M("CanPresentPlayerDeparture"), Repair = M("RepairLegacyPartyPositions"),
                Ensure = M("EnsureCollectionsInitialized"), Migrate = M("MigrateLegacyPlayerDepartures");
            private static readonly PropertyInfo Id = Intent == null ? null : AccessTools.Property(Intent, "HeroId");
            private static readonly PropertyInfo Res = Intent == null ? null : AccessTools.Property(Intent, "Resolution");

            public static IEnumerable<string> Missing() => new (string, object)[]
            {
                ("_playerDepartureIntents", List), ("_activeDepartureConversationHeroId", Active), ("RemovePlayerDepartureIntent", Remove),
                ("CanPlaceCandidateNow", CanPlace), ("ResolveDirectPlayerDeparture", Direct), ("ResolveAwayPlayerDeparture", Away),
                ("CanPresentPlayerDeparture", CanPresent), ("DynamicMercenaryDepartureIntent.HeroId", Id), ("DynamicMercenaryDepartureIntent.Resolution", Res),
            }.Where(m => m.Item2 == null).Select(m => m.Item1)
                .Concat(Choices.Where(c => M(c) == null)).Concat(new[] { "EvaluateClan", "OnTick", "ShowAwayDepartureLetter" }.Where(c => M(c) == null));

            public static IEnumerable<object> Intents(object behaviour) => (List?.GetValue(behaviour) as IEnumerable)?.Cast<object>().Where(i => i != null) ?? Enumerable.Empty<object>();

            public static int IntentCount() => RemoteCalls.Behaviour(BehaviourType) is object b ? Intents(b).Count() : 0;

            public static string HeroId(object intent) => Id?.GetValue(intent, null) as string ?? "";

            public static string Resolution(object intent) => Res?.GetValue(intent, null)?.ToString() ?? "";

            public static bool Decided(object intent) => Resolution(intent) is string r && r != "" && r != "Undecided";

            private static FieldInfo F(string name) => Behaviour == null ? null : AccessTools.Field(Behaviour, name);

            private static MethodInfo M(string name) => Behaviour == null ? null : AccessTools.Method(Behaviour, name);
        }
    }
}
