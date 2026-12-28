using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Library;

namespace BellumCivileCoopCompat
{
    // Server: Bellum's news reaches the players it is for (audit row 32).
    //
    // Bellum writes its news (elections, titles, pacts, feuds, wars, hostages, plots) to the message log of the game it
    // runs in. In Coop that is the server's, which nobody reads. Players' PCs run none of the ticks the news comes from.
    //
    // Three ways it tells "the player", and what happens to each on the server:
    // - Show(text, colour, realms, houses): Bellum decides by the player's realm, house and notification setting whether to
    //   show it. The same question is asked once for each connected player, as that player, and the line goes to those it
    //   is for. ShouldPrepare/ShouldShow answer yes when anyone would hear it, so that Bellum writes the text at all.
    // - ShowPersonal and plain messages behind "is this the player's realm (or house)?": the methods in Sites. While one runs,
    //   its hearers are known, "the player's clan" in it is one of theirs, and what it says goes to all of them.
    // - The outcome of a civil war or feud: a window for those in it, a line for the others (Outcomes).
    // While the server acts as one player (Prompts), everything it says goes to that player, as before.
    //
    // The text is written on the server, so it is in the server's language.
    public static class News
    {
        private const string B = "BellumCivile.Behaviors.";
        private const string Notifications = "BellumCivile.BellumCivileNotifications";

        private sealed class Site
        {
            public Site(string type, string method, Func<object[], IEnumerable<Hero>> hearers, bool reads = true)
            {
                Type = type; Method = method; Hearers = hearers; Reads = reads;
            }

            public string Type { get; }
            public string Method { get; }
            /// <summary>Which connected players this is for, from the method's arguments.</summary>
            public Func<object[], IEnumerable<Hero>> Hearers { get; }
            /// <summary>Whether the method itself asks for Clan.PlayerClan before it speaks.</summary>
            public bool Reads { get; }
        }

        private static readonly List<Site> Sites = new List<Site>
        {
            // A new sovereign: to their realm, the house endowed and the realm they came from.
            new Site(B + "CrownAccessionBehavior", "Finish", a => In(Get(a[0], "Realm") as Kingdom, Get(a[0], "ForeignOriginRealm") as Kingdom).Concat(Of(Get(a[0], "EndowmentHouse") as Clan))),
            new Site(B + "IdeologyEventShockBehavior", "CompleteCrownAccession", a => In(a[0] as Kingdom)),
            // An elective ruler's mandate changed by law, or drawing to its end.
            new Site(B + "ElectiveSuccessionBehavior", "ApplyMandateReform", a => In(a[0] as Kingdom)),
            new Site(B + "ElectiveSuccessionBehavior", "CheckMandate", a => In(a[0] as Kingdom)),
            // A line without heirs: its lands to the crown. A succession law proclaimed.
            new Site(B + "SuccessionLawBehavior", "ShowSuccessionLineEscheatNotification", a => In(a[3] as Kingdom).Concat(Of(a[1] as Clan)).Concat(Of(a[2] as Clan))),
            new Site(B + "SuccessionLawBehavior", "CompletePlayerLawChange", a => In(a[0] as Kingdom), reads: false),
            // Treaty hostages: home again, or what became of them in a war. A pledge a treaty could not deliver.
            new Site(B + "HostagePactBehavior", "Release", a => InPact(a[0]), reads: false),
            new Site(B + "HostagePactBehavior", "FinishWarDisposition", a => InPact(a[0]), reads: false),
            new Site(B + "HostagePactBehavior", "CancelHostageJudgment", a => InPact(a[0]), reads: false),
            new Site(B + "HostagePactBehavior", "RecoverTreatyDelivery", a => InPact(Pact(a[0] as string))),
            // A motion about a client realm, voted.
            new Site(B + "CourtAgendaBehavior", "FinishClientMotion", a => In(Get(a[0], "Realm") as Kingdom)),
            // Wars that wear themselves out, or end because one side can't go on.
            new Site(B + "WarScoreBehavior", "ShowWhitePeaceMessage", a => Everyone(), reads: false),
            new Site(B + "WarScoreBehavior", "ResolveTerminalConflict", a => Everyone(), reads: false),
            // A ruler's praise for, or patience with, a house in a civil war.
            new Site(B + "FactionManagerBehavior", "ApplyFuryVerdict", a => Of(a[0] as Clan)),
            // Someone's agents at work in a realm, nobody knows whose.
            new Site("BellumCivile.NotificationHelper", "ShowProxyWarUndetectedImpact", a => In(a[1] as Kingdom, a[2] as Kingdom), reads: false),
        };

        private static readonly Dictionary<MethodBase, Site> ByMethod = new Dictionary<MethodBase, Site>();
        private static readonly MethodInfo PlayerClan = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
        [ThreadStatic] private static List<Hero> _hearers;
        [ThreadStatic] private static bool _asking;
        private static MethodInfo _shouldShow;
        private static volatile List<Hero> _players = new List<Hero>();
        private static int _mainThread, _replaced, _sent;

        public static string Summary() => _sent > 0 ? "; Bellum's news sent to players " + _sent : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            foreach (var site in Sites)
            {
                var type = AccessTools.TypeByName(site.Type);
                var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == site.Method && !m.IsAbstract);
                var label = site.Type.Substring(site.Type.LastIndexOf('.') + 1) + "." + site.Method;
                if (method == null) { missing.Add(label); continue; }
                ByMethod[method] = site;
                _replaced = 0;
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(News), nameof(SitePrefix)), finalizer: new HarmonyMethod(typeof(News), nameof(SiteFinalizer)),
                    transpiler: site.Reads ? new HarmonyMethod(typeof(News), nameof(Transpiler)) : null);
                if (site.Reads && _replaced == 0) missing.Add(label + "'s player test");
            }
            var notifications = AccessTools.TypeByName(Notifications);
            _shouldShow = notifications == null ? null : AccessTools.DeclaredMethod(notifications, "ShouldShow");
            if (_shouldShow == null || _shouldShow.GetParameters().Length != 6) { missing.Add("BellumCivileNotifications.ShouldShow"); _shouldShow = null; }
            else
            {
                harmony.Patch(_shouldShow, postfix: new HarmonyMethod(typeof(News), nameof(ShouldShowPostfix)));
                var shows = AccessTools.GetDeclaredMethods(notifications).Where(m => m.Name == "Show" && m.GetParameters().Length == 8).ToList();
                if (shows.Count != 2) missing.Add("BellumCivileNotifications.Show");
                foreach (var show in shows)
                    harmony.Patch(show, prefix: new HarmonyMethod(typeof(News), nameof(ShowPrefix)) { priority = Priority.First });
            }
            var display = AccessTools.Method(typeof(InformationManager), nameof(InformationManager.DisplayMessage), new[] { typeof(InformationMessage) });
            if (display == null) missing.Add("InformationManager.DisplayMessage");
            else harmony.Patch(display, prefix: new HarmonyMethod(typeof(News), nameof(DisplayPrefix)) { priority = Priority.First });
            Outcomes.Install(harmony, missing);
            Agency.Listen("news", ShowOnPlayerPc);
            SubModule.Log("News: on the server, Bellum's news goes to the players it is for (" + ByMethod.Count + " places besides its common one).");
            if (missing.Count > 0)
                SubModule.Log("News: not found in this Bellum version: " + string.Join(", ", missing));
        }

        /// <summary>Server, every few seconds on the main thread: who is connected.</summary>
        public static void Tick()
        {
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            _players = Coop.OnServer && Agency.Channel != null ? Hero.AllAliveHeroes.Where(Coop.IsConnectedPlayer).ToList() : new List<Hero>();
        }

        // ---- who hears it ----

        internal static IEnumerable<Hero> Everyone() => _players;

        internal static IEnumerable<Hero> In(params Kingdom[] realms) => _players.Where(p => p.Clan?.Kingdom != null && realms.Contains(p.Clan.Kingdom));

        internal static IEnumerable<Hero> Of(Clan house) => _players.Where(p => house != null && p.Clan == house);

        private static IEnumerable<Hero> InPact(object pact) => In(Get(pact, "FirstRealm") as Kingdom, Get(pact, "SecondRealm") as Kingdom);

        private static object Pact(string proposal)
        {
            var pacts = RemoteCalls.Behaviour(B + "HostagePactBehavior");
            var all = pacts == null ? null : AccessTools.Field(pacts.GetType(), "_pacts")?.GetValue(pacts) as System.Collections.IEnumerable;
            return all?.Cast<object>().FirstOrDefault(p => p != null && Get(p, "TreatyProposalId") as string == proposal);
        }

        internal static object Get(object o, string name) =>
            o == null ? null : AccessTools.Property(o.GetType(), name)?.GetValue(o, null) ?? AccessTools.Field(o.GetType(), name)?.GetValue(o);

        /// <summary>Who the news being told now is for, besides the player the server acts as; null outside such a place.</summary>
        internal static List<Hero> Hearers => _hearers;

        /// <summary>Server: one line to these players, in Bellum's colour.</summary>
        internal static void Send(IEnumerable<Hero> to, string text, Color color)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (var hero in to.Distinct().ToList())
                if (Agency.ToPlayer(hero, "news", text, color.ToUnsignedInteger().ToString())) _sent++;
        }

        internal static bool OnMain => _mainThread != 0 && Thread.CurrentThread.ManagedThreadId == _mainThread;

        // ---- places that ask for the player's clan before they speak ----

        private static void SitePrefix(MethodBase __originalMethod, object[] __args, ref List<Hero> __state)
        {
            __state = _hearers;
            if (!Coop.OnServer || !ByMethod.TryGetValue(__originalMethod, out var site)) return;
            try { _hearers = site.Hearers(__args).Distinct().ToList(); }
            catch (Exception ex) { SubModule.Log("News: who hears " + site.Method + " could not be told: " + ex.GetBaseException().Message); }
        }

        private static void SiteFinalizer(List<Hero> __state) => _hearers = __state;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                if (code.operand is MethodInfo called && called == PlayerClan)
                {
                    _replaced++;
                    code.opcode = OpCodes.Call;
                    code.operand = AccessTools.Method(typeof(News), nameof(HearingClan));
                }
                yield return code;
            }
        }

        /// <summary>"The player's clan" where the news is told: a hearer's on the server, the game's own otherwise.</summary>
        public static Clan HearingClan() =>
            Coop.OnServer && AsPlayer.Current == null && _hearers != null && _hearers.Count > 0 ? _hearers[0].Clan : Clan.PlayerClan;

        // ---- Bellum's common way ----

        // Bellum answered for the server's placeholder. A no there only means "not the placeholder's realm or house".
        private static void ShouldShowPostfix(Kingdom __0, Kingdom __1, Clan __2, Clan __3, bool __4, bool __5, ref bool __result)
        {
            if (__result || _asking || __4 || !Coop.OnServer || AsPlayer.Current != null) return;
            foreach (var hero in Near(__0, __1, __2, __3))
                if (!OnMain || Wants(hero, __0, __1, __2, __3, __5)) { __result = true; return; }
        }

        private static IEnumerable<Hero> Near(Kingdom first, Kingdom second, Clan house, Clan other) =>
            Of(house).Concat(Of(other)).Concat(In(first, second, house?.Kingdom, other?.Kingdom)).Distinct();

        private static bool Wants(Hero hero, Kingdom first, Kingdom second, Clan house, Clan other, bool major)
        {
            var wants = false;
            _asking = true;
            try { AsPlayer.Run(hero, () => wants = _shouldShow.Invoke(null, new object[] { first, second, house, other, false, major }) is true); }
            finally { _asking = false; }
            return wants;
        }

        private static bool ShowPrefix(object __0, Color __1, Kingdom __2, Kingdom __3, Clan __4, Clan __5, bool __6, bool __7)
        {
            // A personal line goes on to DisplayMessage, which knows who it is for.
            if (__6 || __0 == null || !Coop.OnServer) return true;
            var text = __0.ToString();
            void Tell() => Send(Everyone().Where(p => Wants(p, __2, __3, __4, __5, __7)).ToList(), text, __1);
            if (OnMain) Tell();
            else Prompts.Later(Tell);
            return false;
        }

        // ---- the message log ----

        private static bool DisplayPrefix(InformationMessage __0)
        {
            var message = __0;
            if (message == null) return true;
            if (Coop.OnServer)
            {
                var to = Prompts.Hearers();
                if (to == null) return true;
                Send(to, message.Information, message.Color);
                return false;
            }
            return _showing || !Coop.OnPlayerPc || !FromServer.Remove(message.Information ?? "", Local);
        }

        // Some of Bellum's events also run on a player's PC, which then has the line already (or gets it a moment later).
        private sealed class Lines
        {
            private readonly List<KeyValuePair<string, DateTime>> _lines = new List<KeyValuePair<string, DateTime>>();

            public void Add(string text)
            {
                _lines.RemoveAll(l => l.Value < DateTime.UtcNow.AddSeconds(-SameSeconds));
                _lines.Add(new KeyValuePair<string, DateTime>(text, DateTime.UtcNow));
            }

            /// <summary>True (and forgotten) when the line was here within the last seconds; otherwise it is noted in <paramref name="other"/>.</summary>
            public bool Remove(string text, Lines other)
            {
                var at = _lines.FindIndex(l => l.Key == text && l.Value >= DateTime.UtcNow.AddSeconds(-SameSeconds));
                if (at < 0) { other.Add(text); return false; }
                _lines.RemoveAt(at);
                return true;
            }
        }

        private const double SameSeconds = 15;
        private static bool _showing;
        private static readonly Lines FromServer = new Lines(), Local = new Lines();

        private static void ShowOnPlayerPc(string[] args)
        {
            if (args.Length < 2 || Local.Remove(args[0], FromServer)) return;
            var color = uint.TryParse(args[1], out var c) ? Color.FromUint(c) : Colors.White;
            _showing = true;   // not one of this PC's own lines
            try { InformationManager.DisplayMessage(new InformationMessage(args[0], color)); }
            finally { _showing = false; }
        }

        // ---- how a civil war or feud ended ----

        // Bellum notes who is in a conflict when it begins to end (by then a realm may be gone), and tells them when it has.
        private static class Outcomes
        {
            private sealed class Heard
            {
                public readonly HashSet<Hero> Inside = new HashSet<Hero>(), Chat = new HashSet<Hero>();
            }

            private static readonly ConditionalWeakTable<object, Heard> Known = new ConditionalWeakTable<object, Heard>();

            public static void Install(Harmony harmony, List<string> missing)
            {
                var type = AccessTools.TypeByName(B + "ConflictOutcomeBehavior");
                foreach (var (name, count, prefix, postfix) in new[] { ("Begin", 4, null, nameof(BeginPostfix)), ("BeginCivil", 4, null, nameof(CivilPostfix)), ("Publish", 3, nameof(PublishPrefix), nameof(PublishPostfix)) })
                {
                    var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
                    if (method == null) { missing.Add("ConflictOutcomeBehavior." + name); continue; }
                    harmony.Patch(method, prefix == null ? null : new HarmonyMethod(typeof(Outcomes), prefix), new HarmonyMethod(typeof(Outcomes), postfix));
                }
                Agency.Listen("outcome", args =>
                {
                    if (args.Length < 3) return;
                    InformationManager.ShowInquiry(new InquiryData(args[0], args[1], true, false, args[2], "", null, null), true);
                });
            }

            private static void BeginPostfix(Kingdom __1, Kingdom __2, Kingdom __3, object __result)
            {
                if (!Coop.OnServer || __result == null) return;
                var heard = Known.GetOrCreateValue(__result);
                foreach (var hero in In(__1, __2, __3)) heard.Inside.Add(hero);
                if (heard.Chat.Count == 0 && OnMain && _shouldShow != null)
                    foreach (var hero in Everyone().Where(p => Wants(p, __1, __2, null, null, false))) heard.Chat.Add(hero);
            }

            // The faction's own members, wherever they are by now.
            private static void CivilPostfix(object __0, object __result)
            {
                if (!Coop.OnServer || __result == null || !(Get(__0, "Members") is IEnumerable<Clan> members)) return;
                var heard = Known.GetOrCreateValue(__result);
                foreach (var hero in Everyone().Where(p => members.Contains(p.Clan))) heard.Inside.Add(hero);
            }

            private static void PublishPrefix(object __0, ref bool __state) => __state = __0 != null && !(Get(__0, "Ready") is true);

            private static void PublishPostfix(object __0, bool __state)
            {
                if (!__state || !Coop.OnServer || !(Get(__0, "Ready") is true) || !Known.TryGetValue(__0, out var heard)) return;
                foreach (var hero in heard.Inside)
                    if (Agency.ToPlayer(hero, "outcome", Get(__0, "Title") as string ?? "", Get(__0, "Body") as string ?? "", "Continue")) _sent++;
                Send(heard.Chat, Get(__0, "Chat") as string, Colors.Yellow);
            }
        }
    }
}
