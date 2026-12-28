using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.Library;
using TaleWorlds.Localization;

namespace BellumCivileCoopCompat
{
    // Server: a player's household is run by the player.
    //
    // Bellum gives a lord's vacant villages to their family, hires them captains (5,000 denars a year) and retires a
    // companion from a command they hold without an estate or indenture. A player does the first two themselves, and is asked
    // about the third. PlayerHouses.Household makes Bellum tell players' houses from lords' there. What is left is here:
    // - Who could take over a party of the player's is worked out as that player, whose own party and members count then.
    // - Bellum's three questions (an indenture running out, a new commander, companions without either after an old save)
    //   go to each player for their own household (Pollers calls Asking around Bellum's tick). Bellum keeps one mark each
    //   for "a question is open" and "already warned"; here each player's own open question and records count instead.
    // - Nobody answers: an indenture runs out, and a party waits for its commander. Bellum's "no" would disband it.
    internal static class Lordships
    {
        private const string Behavior = "BellumCivile.Behaviors.LordshipBehavior";
        public const string What = "a lordship's question";

        private static readonly Dictionary<string, FieldInfo> Fields = new Dictionary<string, FieldInfo>();
        private static MethodInfo _candidates;
        private static int _expired;

        public static string Summary() => _expired > 0 ? "; players told of an ended indenture " + _expired : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var type = AccessTools.TypeByName(Behavior);
            foreach (var name in new[] { "_indentureInquiryOpen", "_replacementInquiryOpen", "_indentureRenewalPending", "_replacementPromptPending", "_retirementQueued", "_warned", "_appointments", "_indentures" })
            {
                var field = type == null ? null : AccessTools.Field(type, name);
                if (field == null) missing.Add(name);
                else Fields[name] = field;
            }
            _candidates = type == null ? null : AccessTools.DeclaredMethod(type, "ReplacementCandidates");
            if (_candidates == null || !typeof(IEnumerable<Hero>).IsAssignableFrom(_candidates.ReturnType)) missing.Add("ReplacementCandidates");
            else harmony.Patch(_candidates, prefix: new HarmonyMethod(typeof(Lordships), nameof(CandidatesPrefix)));
            var maintain = type == null ? null : AccessTools.DeclaredMethod(type, "MaintainIndentures");
            if (maintain == null) missing.Add("MaintainIndentures");
            else harmony.Patch(maintain, prefix: new HarmonyMethod(typeof(Lordships), nameof(IndenturesPrefix)), postfix: new HarmonyMethod(typeof(Lordships), nameof(IndenturesPostfix)));
            var tick = type == null ? null : AccessTools.DeclaredMethod(type, "OnTick");
            if (tick == null) missing.Add("OnTick");
            else harmony.Patch(tick, prefix: new HarmonyMethod(typeof(Lordships), nameof(TickPrefix)) { priority = Priority.First });
            var retire = type == null ? null : AccessTools.DeclaredMethod(type, "CanRetireParty");
            if (retire == null) missing.Add("CanRetireParty");
            else harmony.Patch(retire, postfix: new HarmonyMethod(typeof(Lordships), nameof(RetirePostfix)));
            SubModule.Log("Lordships: a player's villages, captains and indentures are the player's own to give.");
            if (missing.Count > 0) SubModule.Log("Lordships: not found in this Bellum version: LordshipBehavior." + string.Join(", ", missing));
        }

        // ---- a player's own party ----

        // A regent who is no kin of the house (a companion, say) is a retainer to Bellum, and a retainer without an estate
        // loses their command. A player regent is spared in single player because theirs is the main party. The server has
        // none, so it took their party from them and made them a fugitive.
        private static void RetirePostfix(MobileParty __0, ref bool __result)
        {
            if (__result && Coop.OnServer && (Coop.IsPlayerHero(__0?.LeaderHero) || Coop.IsPlayerHero(__0?.Owner))) __result = false;
        }

        // ---- who could take over ----

        private static bool CandidatesPrefix(object __instance, MobileParty __0, ref IEnumerable<Hero> __result)
        {
            var clan = __0?.ActualClan;
            if (!Coop.OnServer || AsPlayer.Current != null || clan == null || !PlayerHouses.IsHouse(clan) || !Coop.IsPlayerHero(clan.Leader)) return true;
            List<Hero> found = null;
            // A list: Bellum's own sequence would be read after the server stopped acting as the player.
            AsPlayer.Run(clan.Leader, () => found = ((IEnumerable<Hero>)_candidates.Invoke(__instance, new object[] { __0 })).ToList());
            __result = found ?? new List<Hero>();
            return false;
        }

        // ---- the questions ----

        // Bellum's own run, for the server's placeholder, would start every player's five days without telling them.
        private static void TickPrefix(object __instance)
        {
            if (Coop.OnServer && AsPlayer.Current == null && Fields.TryGetValue("_warned", out var warned)) warned.SetValue(__instance, true);
        }

        /// <summary>
        /// Server: Bellum's marks as they are for this player, until disposed. Null when they still have a question of this
        /// kind open, or this Bellum has other marks.
        /// </summary>
        public static IDisposable Asking(object behavior, Hero hero, Prompts.Site site)
        {
            if (Fields.Count < 8 || Prompts.IsAsked(hero, site)) return null;
            return new Marks(behavior, hero.Clan);
        }

        private sealed class Marks : IDisposable
        {
            private readonly object _behavior;
            private readonly IList _all, _own;

            public Marks(object behavior, Clan clan)
            {
                _behavior = behavior;
                _all = (IList)Fields["_appointments"].GetValue(behavior);
                _own = (IList)Activator.CreateInstance(_all.GetType());
                var unwarned = false;
                foreach (var record in _all)
                {
                    if (!ReferenceEquals(News.Get(record, "OwningClan"), clan)) continue;
                    _own.Add(record);
                    unwarned |= News.Get(record, "PlayerTransition") is true && News.Get(record, "Deadline") is float deadline && deadline < 0;
                }
                Set("_indentureInquiryOpen", false);
                Set("_replacementInquiryOpen", false);
                Set("_indentureRenewalPending", true);
                Set("_replacementPromptPending", true);
                Set("_retirementQueued", false);
                Set("_warned", !unwarned);
                Set("_appointments", _own);
            }

            private void Set(string name, object value) => Fields[name].SetValue(_behavior, value);

            public void Dispose()
            {
                Set("_appointments", _all);
                Release(_behavior);
                Set("_indentureRenewalPending", false);
                Set("_replacementPromptPending", false);
                Set("_warned", true);
            }
        }

        private static void Release(object behavior)
        {
            Fields["_indentureInquiryOpen"].SetValue(behavior, false);
            Fields["_replacementInquiryOpen"].SetValue(behavior, false);
        }

        /// <summary>A list nobody answered (who takes over, an indenture's term): asked again, not decided.</summary>
        public static void Unanswered()
        {
            var behavior = RemoteCalls.Behaviour(Behavior);
            if (behavior != null && Fields.Count == 8) Release(behavior);
        }

        // ---- an indenture that ran out ----

        private static void IndenturesPrefix(object __instance, out List<KeyValuePair<object, Clan>> __state)
        {
            __state = null;
            if (!Coop.OnServer || !Fields.TryGetValue("_indentures", out var field) || !(field.GetValue(__instance) is IList contracts)) return;
            __state = contracts.Cast<object>().Select(c => new KeyValuePair<object, Clan>(c, News.Get(c, "Employer") as Clan))
                .Where(c => c.Value != null && PlayerHouses.IsHouse(c.Value)).ToList();
        }

        private static void IndenturesPostfix(object __instance, List<KeyValuePair<object, Clan>> __state)
        {
            if (__state == null || __state.Count == 0 || !(Fields["_indentures"].GetValue(__instance) is IList left)) return;
            foreach (var ended in __state.Where(c => !left.Contains(c.Key) && News.Get(c.Key, "Holder") is Hero h && h.IsAlive && h.Clan == c.Value))
            {
                _expired++;
                News.Send(News.Of(ended.Value), Names.Plain((Hero)News.Get(ended.Key, "Holder")) + "'s indenture with your house has ended.", Colors.Yellow);
            }
        }
    }

    // Estates a ruler gives to a landless vassal, and the notice of a title or estate gained.
    //
    // - A player who rules may give a village to a landless vassal house, another player's too: Bellum lists lords only.
    // - A lord ruler may give one with the vassal's oath. The oath is sworn in a conversation, on the player's PC, where
    //   Bellum gave the estate on that PC alone. The PC now tells the server, which gives it once the player's house is in
    //   that realm, at most once for each time it joined.
    // - Bellum's map notice "Title Acquired" is made where the title changes hands: on the server, for its placeholder. The
    //   server now tells the player's PC which title or estate it was, and that PC makes the notice.
    internal static class Estates
    {
        private const string Behavior = "BellumCivile.Behaviors.LordshipBehavior";
        private const string Acquisition = "BellumCivile.Behaviors.TitleAcquisitionBehavior";
        private static readonly TimeSpan OathTime = TimeSpan.FromMinutes(3);

        private sealed class Oath { public Hero Hero; public Kingdom Realm; public DateTime Until; }
        private sealed class Notice { public Hero Hero; public string Kind, Id; public int Rights; }

        private static readonly List<Oath> Oaths = new List<Oath>();
        private static readonly Dictionary<Clan, (Kingdom Realm, DateTime At)> Joined = new Dictionary<Clan, (Kingdom, DateTime)>();
        private static readonly List<Notice> Notices = new List<Notice>();
        private static MethodInfo _landless, _complete, _grantOf;
        private static ConstructorInfo _notice;
        private static WeakReference<Campaign> _listening = new WeakReference<Campaign>(null);
        private static readonly object Owner = new object();
        private static int _oaths, _told;

        public static string Summary() => (_oaths > 0 ? "; vassals' oaths kept for players " + _oaths : "") + (_told > 0 ? "; title notices sent to players " + _told : "");

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var type = AccessTools.TypeByName(Behavior);
            var exile = AccessTools.TypeByName("BellumCivile.Behaviors.ExiledClanRecoveryBehavior");
            _landless = exile == null ? null : AccessTools.DeclaredMethod(exile, "IsLandlessForExile", new[] { typeof(Clan) });
            _complete = type == null ? null : AccessTools.DeclaredMethod(type, "CompleteVassalOath");
            _grantOf = type == null ? null : AccessTools.DeclaredMethod(type, "GetGrant", new[] { typeof(Hero) });
            var may = type == null ? null : AccessTools.DeclaredMethod(type, "CanGrantVassalEstate");
            var list = type == null ? null : AccessTools.DeclaredMethod(type, "LandlessVassalRecipients");
            if (_landless == null) missing.Add("IsLandlessForExile");
            if (may == null) missing.Add("CanGrantVassalEstate");
            else harmony.Patch(may, postfix: new HarmonyMethod(typeof(Estates), nameof(MayPostfix)));
            if (list == null) missing.Add("LandlessVassalRecipients");
            else harmony.Patch(list, postfix: new HarmonyMethod(typeof(Estates), nameof(RecipientsPostfix)));
            if (_complete == null || _grantOf == null) missing.Add("CompleteVassalOath");
            else harmony.Patch(_complete, prefix: new HarmonyMethod(typeof(Estates), nameof(OathPrefix)));

            var titles = AccessTools.TypeByName(Acquisition);
            var notice = AccessTools.TypeByName("BellumCivile.TitleAcquiredMapNotification");
            _notice = notice?.GetConstructors().FirstOrDefault(c => c.GetParameters().Length == 4);
            foreach (var (name, postfix, count) in new[] { ("Acquired", nameof(AcquiredPostfix), 4), ("Granted", nameof(GrantedPostfix), 1), ("Acceded", nameof(AccededPostfix), 3) })
            {
                var method = titles == null ? null : AccessTools.DeclaredMethod(titles, name);
                if (method == null || method.GetParameters().Length != count) missing.Add("TitleAcquisitionBehavior." + name);
                else harmony.Patch(method, postfix: new HarmonyMethod(typeof(Estates), postfix));
            }
            if (_notice == null) missing.Add("TitleAcquiredMapNotification");
            Agency.Handle("oath", OnOath);
            Agency.Listen("title", OnTitle);
            SubModule.Log("Estates: players can be given a vassal's estate, and are told of titles they gain.");
            if (missing.Count > 0) SubModule.Log("Estates: not found in this Bellum version: " + string.Join(", ", missing));
        }

        // ---- a player ruler gives an estate to another player ----

        private static bool Landless(Clan clan) => _landless?.Invoke(null, new object[] { clan }) is true;

        // Bellum tests a lord's house for land here and "the player's" never (a lord ruler's gift at the oath). From one
        // player to another its rule for a player's gift holds.
        private static void MayPostfix(Clan __0, Hero __2, ref bool __result)
        {
            if (__result && Coop.InSession && PlayerHouses.IsHouse(__0) && PlayerHouses.IsHouse(__2?.Clan) && !Landless(__2.Clan)) __result = false;
        }

        private static void RecipientsPostfix(Clan __0, ref IEnumerable<Hero> __result)
        {
            var realm = __0?.Kingdom;
            if (!Coop.InSession || realm?.RulingClan != __0 || !PlayerHouses.IsHouse(__0)) return;
            var players = realm.Clans.Where(c => c != null && c != __0 && !c.IsEliminated && !c.IsUnderMercenaryService && PlayerHouses.IsHouse(c) && Landless(c))
                .Select(c => c.Leader).Where(h => h?.IsAlive == true && !h.IsDisabled && !h.IsChild).ToList();
            if (players.Count > 0) __result = (__result ?? Enumerable.Empty<Hero>()).Concat(players).Distinct().ToList();
        }

        // ---- the estate given with an oath ----

        private static bool OathPrefix(object __0)
        {
            if (!Coop.OnPlayerPc) return true;
            if (News.Get(__0, "Realm") is Kingdom realm) Agency.ToServer("oath", realm.StringId);
            return false;
        }

        private static void OnOath(Hero sender, string[] args)
        {
            var realm = args.Length < 1 ? null : Kingdom.All.FirstOrDefault(k => k?.StringId == args[0]);
            if (realm == null || sender?.Clan?.Leader != sender) return;
            Oaths.RemoveAll(o => o.Hero == sender);
            // Coop's own message that they joined may still be on its way.
            Oaths.Add(new Oath { Hero = sender, Realm = realm, Until = DateTime.UtcNow.AddSeconds(30) });
        }

        /// <summary>Server, every few seconds.</summary>
        public static void Tick()
        {
            var campaign = Campaign.Current;
            if (campaign != null && (!_listening.TryGetTarget(out var known) || !ReferenceEquals(known, campaign)))
            {
                _listening = new WeakReference<Campaign>(campaign);
                Oaths.Clear(); Joined.Clear();
                lock (Notices) Notices.Clear();
                CampaignEvents.OnClanChangedKingdomEvent.AddNonSerializedListener(Owner, OnJoined);
            }
            foreach (var oath in Oaths.ToList())
            {
                if (oath.Hero.Clan != null && Joined.TryGetValue(oath.Hero.Clan, out var joined) && joined.Realm == oath.Realm
                    && oath.Hero.Clan.Kingdom == oath.Realm && DateTime.UtcNow < joined.At + OathTime)
                {
                    Oaths.Remove(oath);
                    Joined.Remove(oath.Hero.Clan);   // one oath each time they join
                    Keep(oath);
                }
                else if (DateTime.UtcNow > oath.Until) Oaths.Remove(oath);
            }
            List<Notice> due;
            lock (Notices) { due = Notices.ToList(); Notices.Clear(); }
            foreach (var of in due.GroupBy(n => n.Hero))
            {
                if (!Coop.IsConnectedPlayer(of.Key)) continue;
                StateMirror.SendTo(of.Key);   // their PC must know the title's new holder first
                foreach (var title in of.GroupBy(n => (n.Kind, n.Id)))
                    if (Agency.ToPlayer(of.Key, "title", title.Key.Kind, title.Key.Id, title.Aggregate(0, (r, n) => r | n.Rights).ToString())) _told++;
            }
        }

        private static void OnJoined(Clan clan, Kingdom from, Kingdom to, ChangeKingdomAction.ChangeKingdomActionDetail detail, bool show)
        {
            if (clan == null || !Coop.OnServer || !Coop.IsPlayerHero(clan.Leader)) return;
            if (to == null || clan.IsUnderMercenaryService) Joined.Remove(clan);
            else Joined[clan] = (to, DateTime.UtcNow);
        }

        private static void Keep(Oath oath)
        {
            var behavior = RemoteCalls.Behaviour(Behavior);
            var ruler = oath.Realm.Leader;
            if (behavior == null || _complete == null || ruler == null || Coop.IsPlayerHero(ruler)) return;
            var type = _complete.GetParameters()[0].ParameterType;
            var sworn = Activator.CreateInstance(type, true);
            AccessTools.Field(type, "Recipient").SetValue(sworn, oath.Hero);
            AccessTools.Field(type, "Ruler").SetValue(sworn, ruler);
            AccessTools.Field(type, "Realm").SetValue(sworn, oath.Realm);
            var had = _grantOf.Invoke(behavior, new object[] { oath.Hero });
            Prompts.InFrame(oath.Hero, new Prompts.Site("", "", null, Prompts.Fallback.Nothing, "a vassal's oath"),
                () => _complete.Invoke(behavior, Reflect.Args(_complete, sworn)));
            var grant = _grantOf.Invoke(behavior, new object[] { oath.Hero });
            _oaths++;
            SubModule.Log("Estates: " + oath.Hero.StringId + " swore to " + oath.Realm.StringId + (grant == null || grant == had ? "; the ruler gave no estate." : "; an estate came with it."));
            if (grant != null && grant != had && News.Get(grant, "Village") is TaleWorlds.CampaignSystem.Settlements.Settlement village)
                News.Send(new[] { oath.Hero }, ruler.Name + " grants you the revenues of " + village.Name + ".", Colors.Green);
        }

        // ---- "Title Acquired" ----

        private static void Tell(Hero hero, string kind, string id, int rights)
        {
            if (hero != null && !string.IsNullOrEmpty(id))
                lock (Notices) Notices.Add(new Notice { Hero = hero, Kind = kind, Id = id, Rights = rights });
        }

        private static void AcquiredPostfix(Clan __0, object __1, string __2, string __3)
        {
            if (!Coop.OnServer || __0 == null || __1 == null || !Coop.IsPlayerHero(__0.Leader)) return;
            var rights = (News.Get(__1, "DeJureHolderClanId") as string == __0.StringId && __2 != __0.StringId ? 1 : 0)
                | (News.Get(__1, "DeFactoHolderClanId") as string == __0.StringId && __3 != __0.StringId ? 2 : 0);
            if (rights != 0) Tell(__0.Leader, "title", News.Get(__1, "TitleId") as string, rights);
        }

        private static void GrantedPostfix(object __0)
        {
            if (Coop.OnServer && News.Get(__0, "Holder") is Hero holder && Coop.IsPlayerHero(holder)) Tell(holder, "estate", holder.StringId, 0);
        }

        private static void AccededPostfix(Kingdom __0, Hero __1, Hero __2)
        {
            if (Coop.OnServer && __0 != null && __2 != null && __1 != __2 && Coop.IsPlayerHero(__2)) Tell(__2, "realm", __0.StringId, 3);
        }

        private static void OnTitle(string[] args)
        {
            if (args.Length < 3 || _notice == null || Hero.MainHero?.Clan == null) return;
            int.TryParse(args[2], out var rights);
            object title = null, grant = null;
            var titles = RemoteCalls.Behaviour("BellumCivile.Behaviors.FeudalTitleBehavior");
            switch (args[0])
            {
                case "estate":
                    grant = _grantOf?.Invoke(RemoteCalls.Behaviour(Behavior), new object[] { Hero.MainHero });
                    break;
                case "realm":
                    var realm = Kingdom.All.FirstOrDefault(k => k?.StringId == args[1]);
                    title = titles == null || realm == null ? null : AccessTools.Method(titles.GetType(), "GetKingdomPoliticalTitle", new[] { typeof(Kingdom) })?.Invoke(titles, new object[] { realm });
                    break;
                default:
                    title = titles == null ? null : AccessTools.Method(titles.GetType(), "GetTitle", new[] { typeof(string) })?.Invoke(titles, new object[] { args[1] });
                    break;
            }
            if (title == null && grant == null) return;
            if (_notice.Invoke(new[] { title, grant, Hero.MainHero, (object)rights }) is TaleWorlds.Core.InformationData notice && notice.IsValid())
                Campaign.Current.CampaignInformationManager.NewMapNoticeAdded(notice);
        }
    }
}
