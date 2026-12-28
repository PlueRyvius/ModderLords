using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.Localization;
using TaleWorlds.ObjectSystem;

namespace BellumCivileCoopCompat
{
    // Player agency, Bellum's own actions (docs/BELLUM-COOP-COVERAGE.md, stage 3d, A3 and A4): titles, lordships, claim
    // feud petitions, succession law, an elective succession vote, dismissing a councillor.
    //
    // Each of these buttons shows Bellum's own screens and questions and then calls one of Bellum's methods that changes
    // the campaign (FeudalTitlePlayerActionService.TryExecuteGrant, RealmLawBehavior.TryApplyPlayerLaw, ...), with no
    // UI inside it. On a player's PC that final call is caught: it is sent to the server with its arguments by id (the
    // player's own clan and hero as "the player", since a player's ids differ between PCs), and does nothing here. The
    // server runs the same method as that player (Bellum's own checks and costs apply), tells them what Bellum answered
    // when it refused, and sends them its state so their screens show the result.
    public static class RemoteCalls
    {
        private const string B = "BellumCivile.Behaviors.";

        /// <summary>Bellum's methods a player's PC sends to the server: (type, method).</summary>
        public static readonly (string Type, string Method)[] Targets =
        {
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteRenunciation"),
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteUsurpation"),
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteRevocation"),
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteDissolution"),
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteRename"),
            ("BellumCivile.FeudalTitlePlayerActionService", "TrySetServiceLevel"),
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteGrant"),
            (B + "FeudalClaimFabricationBehavior", "TryStartFabrication"),
            (B + "SuccessionChallengeBehavior", "StartPlayerChallenge"),
            (B + "LordshipBehavior", "TryRevoke"),
            (B + "LordshipBehavior", "TryGrantFromPlayerHouse"),
            (B + "ClaimFeudBehavior", "TryPetitionFeud"),
            (B + "PrivyCouncilBehavior", "TryDismissOfficeHolderByRuler"),
            (B + "RealmLawBehavior", "TryApplyPlayerLaw"),
            (B + "ElectiveSuccessionBehavior", "SetPlayerSupport"),
            // A faction's title petition and marriage review: these mark the court business; Bellum's standing question
            // (Pollers) then asks the player.
            (B + "CourtAgendaBehavior", "RequestTitlePetitionReview"),
            (B + "CourtAgendaBehavior", "RequestDynasticReview"),
            // Crown actions and council proposals: a motion travels by its identity, and the server files the same motion
            // from what Bellum offers that player there (as Bellum's own filing re-checks it).
            (B + "CourtAgendaBehavior", "FilePlayerCrownBusiness"),
            (B + "CourtAgendaBehavior", "FileMandateMotion"),
            (B + "CourtAgendaBehavior", "TryScheduleRoyalPeace"),
            // Forming a title: the chosen formation travels as its type, seed, child titles and name, and the server builds
            // it again with Bellum's own builder for that player.
            (B + "FeudalTitleBehavior", "TryFormTitleWithDetails"),
            // Dialogue lines (stage 4a): a retainer's indenture, returning a vassal estate, releasing a client kingdom. The
            // lordship grant and revocation lines call TryGrantFromPlayerHouse and TryRevoke above.
            (B + "LordshipBehavior", "TrySignIndenture"),
            (B + "LordshipBehavior", "ReturnVassalLordship"),
            (B + "ClientKingdomBehavior", "TryVoluntarilyRelease"),
            // Vote lobbying (stage 4b): a persuaded or bribed lord's vote, as Bellum records it once the persuasion succeeds
            // or the bribe is accepted. The lobbying conversation runs on the PC; these are the calls that record the vote.
            (B + "FiefDeliberationBehavior", "SetBribedCandidateVote"),
            (B + "FiefDeliberationBehavior", "SetBribedVote"),
            (B + "PolicyDeliberationBehavior", "SetBribedVote"),
            (B + "ExpulsionDeliberationBehavior", "SetBribedVote"),
            (B + "CouncilAppointmentDeliberationBehavior", "SetCommittedCandidateVote"),
            (B + "ElectiveSuccessionBehavior", "TryCommitPromise"),
            (B + "CourtAgendaBehavior", "CommitMandate"),
            // Buttons of the kingdom screen (1.16.0): giving a fief back to the realm, abdicating, proposing a non-aggression
            // pact, forming, joining or leaving a defensive pact, a councillor's work, the Crown's sponsorship of a court
            // faction, and leaving, abandoning or surrendering a claim feud.
            (B + "FiefDeliberationBehavior", "QueueRelinquishedSettlementVote"),
            (B + "CrownAccessionBehavior", "ConfirmAbdication"),
            (B + "CrownAccessionBehavior", "BeginElectiveAbdication"),
            (B + "VoluntaryPactProposalBehavior", "TryCreateAndFile"),
            (B + "DefensivePactBehavior", "TryFileJoinVote"),
            (B + "DefensivePactBehavior", "TryFileDepartureVote"),
            (B + "PrivyCouncilBehavior", "TrySetOfficeAssignment"),
            (B + "CourtAgendaBehavior", "TrySelectCrownFavor"),
            (B + "ClaimFeudBehavior", "TryWithdrawPlayerSupport"),
            (B + "ClaimFeudBehavior", "TryAbandonPlayerFeud"),
            (B + "ClaimFeudBehavior", "TrySurrenderPlayerFeud"),
            // Terms chosen for one's own civil war or claim feud (Terms).
            (B + "InternalPeaceSettlementBehavior", "Propose"),
            // Leaving a realm with one's lands: Bellum's war of independence.
            (B + "WarPeaceRevampBehavior", "TryStartPlayerLandedSecession"),
        };

        /// <summary>
        /// The same in later Bellum versions only, so not reported when absent. 1.5.9: the usurpation its Hierarchy screen now
        /// calls (it no longer goes through TryExecuteUsurpation), and resigning a council office.
        /// </summary>
        public static readonly (string Type, string Method)[] Later =
        {
            ("BellumCivile.FeudalTitlePlayerActionService", "TryExecuteUsurpationWithExpectedTenure"),
            (B + "PrivyCouncilBehavior", "TryResignPlayerOffice"),
        };

        /// <summary>
        /// Calls a conversation goes on from: on the PC they answer "done", so the conversation takes its success line;
        /// the server's own answer follows (a notice when Bellum refuses there, and its state either way).
        /// </summary>
        public static readonly HashSet<string> Hopeful = new HashSet<string>
        {
            "LordshipBehavior.TryGrantFromPlayerHouse", "LordshipBehavior.TryRevoke", "LordshipBehavior.TrySignIndenture",
            "LordshipBehavior.ReturnVassalLordship", "ClientKingdomBehavior.TryVoluntarilyRelease",
            "ElectiveSuccessionBehavior.TryCommitPromise", "CourtAgendaBehavior.CommitMandate",
            // Screens that would say "unavailable", or let the game's own vote run, on any other answer.
            "FiefDeliberationBehavior.QueueRelinquishedSettlementVote", "CrownAccessionBehavior.ConfirmAbdication",
            "CrownAccessionBehavior.BeginElectiveAbdication", "VoluntaryPactProposalBehavior.TryCreateAndFile",
            "DefensivePactBehavior.TryFileJoinVote", "DefensivePactBehavior.TryFileDepartureVote", "PrivyCouncilBehavior.TrySetOfficeAssignment",
            "WarPeaceRevampBehavior.TryStartPlayerLandedSecession",
        };

        /// <summary>
        /// What must still hold on the server for a call that Bellum itself doesn't check, as its screen only offered it then:
        /// the reason to refuse, or null.
        /// </summary>
        private static readonly Dictionary<string, Func<Hero, object[], string>> Checks = new Dictionary<string, Func<Hero, object[], string>>
        {
            ["FiefDeliberationBehavior.QueueRelinquishedSettlementVote"] = (sender, values) =>
                (values[0] as Settlement)?.OwnerClan == sender.Clan && sender.Clan != null ? null : "That fief is not yours any more.",
        };

        /// <summary>Bellum's "could not be completed" messages, which would follow every call sent to the server: (type, method).</summary>
        private static readonly (string Type, string Method)[] Failures =
        {
            ("BellumCivile.UI.VanillaTabs.Kingdoms.Hierarchy.HierarchyTitleNodeVM", "ShowActionFailure"),
            ("BellumCivile.UI.VanillaTabs.Kingdoms.Hierarchy.HierarchyTitleNodeVM", "ShowFormationSelectionFailure"),
        };

        public const string Sent = "Sent to the server, which carries it out for you.";

        private static readonly Dictionary<string, MethodInfo> ByKey = new Dictionary<string, MethodInfo>();
        private static readonly Dictionary<MethodBase, string> KeyOf = new Dictionary<MethodBase, string>();
        private static int _sent, _done;

        /// <summary>What the server last carried out for a player, for tests: "key result".</summary>
        public static readonly List<string> Carried = new List<string>();

        public static string Summary() => _done > 0 ? "; Bellum actions carried out for players " + _done : _sent > 0 ? "; Bellum actions sent to the server " + _sent : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            foreach (var (typeName, name) in Targets.Concat(Later))
            {
                var type = AccessTools.TypeByName(typeName);
                var methods = type?.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Where(m => m.Name == name && !m.IsAbstract && !m.IsGenericMethodDefinition).ToList() ?? new List<MethodInfo>();
                // Overloads: the fullest one (Bellum's shorter overloads call it, so the call is caught there).
                var method = methods.OrderByDescending(m => m.GetParameters().Length).FirstOrDefault();
                if (method == null && Later.Contains((typeName, name)))
                    continue;
                if (method == null || method.GetParameters().Any(p => !p.IsOut && !Encodable(p.ParameterType)))
                {
                    missing.Add(Short(typeName) + "." + name);
                    continue;
                }
                var key = Short(typeName) + "." + name;
                ByKey[key] = method;
                KeyOf[method] = key;
                var prefix = method.ReturnType == typeof(bool) ? nameof(SendBool) : method.ReturnType == typeof(void) ? nameof(SendVoid) : null;
                if (prefix == null) { missing.Add(key + " (returns " + method.ReturnType.Name + ")"); continue; }
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(RemoteCalls), prefix) { priority = Priority.First });
            }
            foreach (var (typeName, name) in Failures)
            {
                var method = AccessTools.TypeByName(typeName) is Type screen ? AccessTools.DeclaredMethod(screen, name) : null;
                if (method == null) missing.Add(Short(typeName) + "." + name);
                else harmony.Patch(method, prefix: new HarmonyMethod(typeof(RemoteCalls), nameof(FailurePrefix)) { priority = Priority.First });
            }
            foreach (var personal in AccessTools.TypeByName("BellumCivile.BellumCivileNotifications") is Type notes
                         ? AccessTools.GetDeclaredMethods(notes).Where(m => m.Name == "ShowPersonal") : Enumerable.Empty<MethodInfo>())
                harmony.Patch(personal, prefix: new HarmonyMethod(typeof(RemoteCalls), nameof(PersonalPrefix)));
            Agency.Handle("call", OnCall);
            SubModule.Log("Bellum actions: a player's titles, lordships, feud petitions, succession law and council dismissals are carried out by the server ("
                + ByKey.Count + " of " + (Targets.Length + Later.Count(l => AccessTools.TypeByName(l.Type) is Type t && AccessTools.DeclaredMethod(t, l.Method) != null)) + ").");
            if (missing.Count > 0)
                SubModule.Log("Bellum actions: not found in this Bellum version: " + string.Join(", ", missing));
        }

        private static string Short(string typeName) => typeName.Substring(typeName.LastIndexOf('.') + 1);

        // ---- player's PC: the call goes to the server ----

        private static bool SendBool(MethodBase __originalMethod, object[] __args, ref bool __result)
        {
            if (!Coop.OnPlayerPc)
                return true;
            Send(__originalMethod, __args);
            __result = KeyOf.TryGetValue(__originalMethod, out var key) && Hopeful.Contains(key) && Agency.Channel != null;
            return false;
        }

        private static bool SendVoid(MethodBase __originalMethod, object[] __args)
        {
            if (!Coop.OnPlayerPc)
                return true;
            Send(__originalMethod, __args);
            return false;
        }

        private static DateTime _justSent;

        // The answer comes from the server, so nothing has failed yet.
        private static bool FailurePrefix() => !Coop.OnPlayerPc || DateTime.UtcNow > _justSent.AddMilliseconds(250);

        // "The petition could not be sent: Sent to the server, ...": already said (Send).
        private static bool PersonalPrefix(object __0) => !Coop.OnPlayerPc || __0?.ToString().Contains(Sent) != true;

        private static void Send(MethodBase method, object[] args)
        {
            var parameters = method.GetParameters();
            var sent = false;
            if (KeyOf.TryGetValue(method, out var key) && Agency.Channel != null)
            {
                var tokens = new List<string> { key };
                for (var i = 0; i < parameters.Length; i++)
                    tokens.Add(parameters[i].IsOut ? "~" : Encode(args[i]));
                sent = Agency.ToServer("call", tokens.ToArray());
            }
            if (sent) { _sent++; _justSent = DateTime.UtcNow; }
            var line = sent ? Sent : PlayerActions.Line;
            // Bellum shows the reason it gives back; say where the action went.
            for (var i = 0; i < parameters.Length; i++)
            {
                if (!parameters[i].IsOut) continue;
                var type = parameters[i].ParameterType.GetElementType();
                if (type == typeof(string)) args[i] = line;
                else if (type == typeof(TextObject)) args[i] = new TextObject("{=!}" + line);
            }
            SubModule.Tell(line);
        }

        // ---- arguments by id ----

        private static bool Encodable(Type type) =>
            typeof(Delegate).IsAssignableFrom(type) || type == typeof(CampaignTime?) || type.Name == "CrownAccessionRecord" || type == typeof(Clan) || type == typeof(Hero) || type == typeof(Kingdom) || type == typeof(Settlement) || type == typeof(string)
            || type == typeof(bool) || type == typeof(bool?) || type == typeof(int) || type == typeof(float) || type == typeof(double) || type.IsEnum || type.Name == "FeudalTitleRecord" || type.Name == "FactionObject"
            || type.Name == "PlayerMotion" || type.Name == "CourtAgendaRecord" || type.Name == "FeudalTitleFormationCandidate" || type.Name == "ReleaseOffer" || type == typeof(PolicyObject);

        internal static string Encode(object value)
        {
            switch (value)
            {
                case null:
                case Delegate _: return "~";   // a screen's callback stays on this PC
                case CampaignTime _: return "y:";   // the end of a realm's court term: the server reads its own
                case Clan clan: return ReferenceEquals(clan, Clan.PlayerClan) ? "@clan" : "c:" + clan.StringId + "|" + Names.Plain(clan.Leader);
                case Hero hero: return ReferenceEquals(hero, Hero.MainHero) ? "@hero" : "h:" + hero.StringId + "|" + Names.Plain(hero);
                case Kingdom kingdom: return "k:" + kingdom.StringId + "|" + kingdom.Name;
                case PolicyObject policy: return "o:" + policy.StringId;
                case Settlement settlement: return "s:" + settlement.StringId;
                case string text: return "x:" + text;
                case bool flag: return "v:" + (flag ? "1" : "0");
                case int number: return "v:" + number.ToString(CultureInfo.InvariantCulture);
                case float number: return "v:" + number.ToString("R", CultureInfo.InvariantCulture);
                case double number: return "v:" + number.ToString("R", CultureInfo.InvariantCulture);
                case Enum e: return "e:" + e;
            }
            if (value.GetType().Name == "FactionObject")
            {
                // A Bellum faction has no id: its realm, type and leader.
                var realm = AccessTools.Property(value.GetType(), "ParentKingdom")?.GetValue(value, null) as Kingdom;
                var leader = AccessTools.Property(value.GetType(), "Leader")?.GetValue(value, null) as Clan;
                return "f:" + realm?.StringId + "|" + AccessTools.Property(value.GetType(), "Type")?.GetValue(value, null) + "|" + Encode(leader);
            }
            if (value.GetType().Name == "PlayerMotion")
            {
                // A court motion: its kind and its candidate's identity, and the filing cost the player saw.
                var candidate = Member(value, "Candidate");
                return "m:" + Member(value, "Kind") + "|" + Member(candidate, "TargetId") + "|" + Member(candidate, "ActionId") + "|" + Member(candidate, "BeneficiaryId") + "|" + Member(value, "FilingCost");
            }
            if (value.GetType().Name == "ReleaseOffer")
            {
                // A client kingdom's release: the client's ruler the player spoke to; the server makes the offer again.
                return Member(value, "Recipient") is Hero recipient ? "r:" + Encode(recipient) : "~";
            }
            if (value.GetType().Name == "CrownAccessionRecord")
            {
                // An abdication as the player confirmed it: the realm and the heir. The server works it out again.
                return "b:" + (Member(value, "Realm") as Kingdom)?.StringId + "|" + Encode(Member(value, "Heir"));
            }
            if (value.GetType().Name == "FeudalTitleFormationCandidate")
            {
                var children = Member(value, "ChildTitleIds") as System.Collections.IEnumerable;
                return "q:" + Member(value, "TargetType") + "|" + Member(value, "SeedTitleId") + "|"
                       + string.Join(",", children?.Cast<object>().Select(c => c?.ToString()) ?? Enumerable.Empty<string>()) + "|" + Member(value, "Name");
            }
            if (value.GetType().Name == "CourtAgendaRecord")
            {
                // The player's term mandate in a realm (FileMandateMotion's only record).
                return Member(value, "Realm") is Kingdom realm ? "a:" + realm.StringId : "~";
            }
            var title = AccessTools.Property(value.GetType(), "TitleId")?.GetValue(value, null) as string;
            return title != null ? "t:" + title : "~";
        }

        private static object Member(object o, string name)
        {
            if (o == null) return null;
            var field = AccessTools.Field(o.GetType(), name);
            if (field != null) return field.GetValue(o);
            return AccessTools.Property(o.GetType(), name)?.GetValue(o, null);
        }

        // Decoded inside the player's scope: a mandate and a motion are what Bellum offers that player now. A motion is found
        // among those offered for the record or realm decoded before it.
        internal static object Decode(string token, Type type, Hero sender, object[] earlier = null)
        {
            if (token == "~") return null;
            if (token == "@clan") return sender.Clan;
            if (token == "@hero") return sender;
            var body = token.Length > 2 ? token.Substring(2) : "";
            string Id() => body.Split('|')[0];
            string Name() => body.IndexOf('|') >= 0 ? body.Substring(body.IndexOf('|') + 1) : "";
            switch (token[0])
            {
                case 'c': return Clan.All.FirstOrDefault(c => c?.StringId == Id()) ?? Clan.All.FirstOrDefault(c => Name().Length > 0 && Names.Plain(c?.Leader) == Name());
                case 'h': return Hero.FindFirst(h => h.StringId == Id()) ?? Hero.AllAliveHeroes.FirstOrDefault(h => Name().Length > 0 && Names.Plain(h) == Name());
                case 'k': return Kingdom.All.FirstOrDefault(k => k?.StringId == Id()) ?? Kingdom.All.FirstOrDefault(k => Name().Length > 0 && k.Name?.ToString() == Name());
                case 's': return Settlement.Find(body);
                case 'x': return body;
                case 'v':
                    if (type == typeof(bool) || type == typeof(bool?)) return body == "1";
                    if (type == typeof(int)) return int.Parse(body, CultureInfo.InvariantCulture);
                    if (type == typeof(float)) return float.Parse(body, CultureInfo.InvariantCulture);
                    if (type == typeof(double)) return double.Parse(body, CultureInfo.InvariantCulture);
                    return null;
                case 'e': return Enum.Parse(type, body);
                case 'f':
                {
                    var parts = body.Split(new[] { '|' }, 3);
                    if (parts.Length < 3) return null;
                    var realm = Kingdom.All.FirstOrDefault(k => k?.StringId == parts[0]);
                    var leader = Decode(parts[2], typeof(Clan), sender) as Clan;
                    var manager = Behaviour("BellumCivile.Behaviors.FactionManagerBehavior");
                    var factions = realm == null || manager == null ? null
                        : AccessTools.Method(manager.GetType(), "GetFactionsInKingdom")?.Invoke(manager, new object[] { realm }) as System.Collections.IEnumerable;
                    return factions?.Cast<object>().FirstOrDefault(f =>
                        AccessTools.Property(f.GetType(), "Type")?.GetValue(f, null)?.ToString() == parts[1]
                        && ReferenceEquals(AccessTools.Property(f.GetType(), "Leader")?.GetValue(f, null), leader));
                }
                case 'a':
                {
                    var realm = Kingdom.All.FirstOrDefault(k => k?.StringId == body);
                    var court = Behaviour("BellumCivile.Behaviors.CourtAgendaBehavior");
                    return realm == null || court == null ? null : AccessTools.Method(court.GetType(), "GetPlayerTermAgenda")?.Invoke(court, new object[] { realm });
                }
                case 'm':
                {
                    var parts = body.Split('|');
                    if (parts.Length < 5) return null;
                    var court = Behaviour("BellumCivile.Behaviors.CourtAgendaBehavior");
                    if (court == null) return null;
                    var agenda = earlier?.FirstOrDefault(v => v != null && v.GetType().Name == "CourtAgendaRecord");
                    if (agenda == null && earlier?.OfType<Kingdom>().FirstOrDefault() is Kingdom realm)
                        agenda = AccessTools.Method(court.GetType(), "NewPlayerCrownBusiness")?.Invoke(court, new object[] { realm });
                    if (agenda == null) return null;
                    var offered = AccessTools.Method(court.GetType(), "AvailablePlayerMotions")?.Invoke(court, new[] { agenda, parts[0] }) as System.Collections.IEnumerable;
                    string Str(object o) => o?.ToString() ?? "";
                    return offered?.Cast<object>().FirstOrDefault(m =>
                    {
                        var c = Member(m, "Candidate");
                        return Str(Member(c, "TargetId")) == parts[1] && Str(Member(c, "ActionId")) == parts[2] && Str(Member(c, "BeneficiaryId")) == parts[3]
                               && Str(Member(m, "FilingCost")) == parts[4];
                    });
                }
                case 'y':
                {
                    var court = Behaviour("BellumCivile.Behaviors.CourtAgendaBehavior");
                    return court == null ? null : AccessTools.Method(court.GetType(), "GetCrownFavorExpiry")?.Invoke(court, new object[] { earlier?.OfType<Kingdom>().FirstOrDefault() });
                }
                case 'b':
                {
                    var parts = body.Split(new[] { '|' }, 2);
                    var realm = Kingdom.All.FirstOrDefault(k => k?.StringId == parts[0]);
                    var crowns = Behaviour("BellumCivile.Behaviors.CrownAccessionBehavior");
                    if (realm == null || crowns == null || parts.Length < 2) return null;
                    var preview = new object[] { realm, null, null };
                    if (!(AccessTools.Method(crowns.GetType(), "TryPreviewAbdication")?.Invoke(crowns, preview) is true)) return null;
                    return ReferenceEquals(Member(preview[1], "Heir"), Decode(parts[1], typeof(Hero), sender)) ? preview[1] : null;
                }
                case 'o': return MBObjectManager.Instance?.GetObject<PolicyObject>(body);
                case 'r':
                {
                    var recipient = Decode(body, typeof(Hero), sender) as Hero;
                    var clients = Behaviour("BellumCivile.Behaviors.ClientKingdomBehavior");
                    return recipient == null || clients == null ? null
                        : AccessTools.Method(clients.GetType(), "CreateReleaseOffer")?.Invoke(clients, new object[] { sender, recipient });
                }
                case 'q':
                {
                    var parts = body.Split(new[] { '|' }, 4);
                    if (parts.Length < 4) return null;
                    var titleBehavior = Behaviour("BellumCivile.Behaviors.FeudalTitleBehavior");
                    var build = titleBehavior == null ? null : AccessTools.Method(titleBehavior.GetType(), "TryBuildFormationCandidateWithDetails");
                    var typeOfTitle = AccessTools.TypeByName("BellumCivile.FeudalTitleType");
                    if (build == null || typeOfTitle == null) return null;
                    var buildArgs = new object[build.GetParameters().Length];
                    buildArgs[0] = sender.Clan;
                    buildArgs[1] = Enum.Parse(typeOfTitle, parts[0]);
                    buildArgs[2] = parts[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                    buildArgs[3] = parts[1].Length == 0 ? null : parts[1];
                    buildArgs[4] = parts[3];
                    buildArgs[5] = true;
                    return build.Invoke(titleBehavior, buildArgs) is true ? buildArgs[6] : null;
                }
                case 't':
                    var titles = Behaviour("BellumCivile.Behaviors.FeudalTitleBehavior");
                    return titles == null ? null : AccessTools.Method(titles.GetType(), "GetTitle", new[] { typeof(string) })?.Invoke(titles, new object[] { body });
            }
            return null;
        }

        internal static object Behaviour(string typeName)
        {
            var type = AccessTools.TypeByName(typeName);
            if (type == null || Campaign.Current == null) return null;
            try
            {
                return typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))?.MakeGenericMethod(type).Invoke(Campaign.Current, null)
                       ?? AccessTools.Property(type, "Instance")?.GetValue(null, null);
            }
            catch { return null; }
        }

        // ---- server: the same call, as that player ----

        private static void OnCall(Hero sender, string[] args)
        {
            if (args.Length < 1 || !ByKey.TryGetValue(args[0], out var method))
                return;
            var parameters = method.GetParameters();
            if (args.Length != parameters.Length + 1)
            {
                SubModule.Log("Bellum actions: " + args[0] + " from " + sender.StringId + " came with the wrong arguments; ignored.");
                return;
            }
            var values = new object[parameters.Length];
            var instance = method.IsStatic ? null : Behaviour(method.DeclaringType.FullName);
            if (!method.IsStatic && instance == null)
                return;
            object result = null;
            string gone = null, refused = null;
            var ok = Prompts.RunAsking(sender, "Bellum's " + args[0], () =>
            {
                for (var i = 0; i < parameters.Length; i++)
                {
                    if (parameters[i].IsOut) continue;
                    try { values[i] = Decode(args[i + 1], parameters[i].ParameterType, sender, values); }
                    catch { values[i] = null; }
                    if (values[i] == null && args[i + 1] != "~") { gone = args[i + 1]; return; }
                }
                refused = Checks.TryGetValue(args[0], out var check) ? check(sender, values) : null;
                result = refused == null ? method.Invoke(instance, values) : false;
            });
            if (gone != null)
            {
                Agency.ToPlayer(sender, "notice", "That is no longer there.");
                SubModule.Log("Bellum actions: " + args[0] + " from " + sender.StringId + ": " + gone + " is no longer there; ignored.");
                StateMirror.SendTo(sender);
                return;
            }
            var reason = string.Join(" ", parameters.Select((p, i) => p.IsOut ? values[i] : null).OfType<object>()
                .Where(v => v is string || v is TextObject).Select(v => v.ToString()).Where(s => s.Length > 0));
            if (refused != null) reason = refused;
            var outcome = !ok ? "not carried out" : result is bool b ? (b ? "done" : "refused") : "done";
            if (ok) _done++;
            lock (Carried) { Carried.Add(args[0] + " " + outcome); if (Carried.Count > 50) Carried.RemoveAt(0); }
            SubModule.Log("Carried out " + args[0] + " for " + sender.StringId + ": " + outcome + (reason.Length > 0 ? " (" + reason + ")" : "") + ".");
            if (outcome == "refused" && reason.Length > 0)
                Agency.ToPlayer(sender, "notice", reason);
            StateMirror.SendTo(sender);
        }
    }
}
