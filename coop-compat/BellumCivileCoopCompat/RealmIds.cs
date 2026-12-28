using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Bellum tells the realms it founds by their ids: "vlandia_rebels_..." is a civil war's temporary realm, "bc_feud_..." a
    // claim feud's, "vlandia_indep_..." and "vlandia_restored" lasting successors. Coop gives every new kingdom an id of its
    // own ("Created_9"), so in co-op Bellum took a rebel or feud realm for an ordinary one (courts, treaties, pacts, title
    // drift and conspiracies inside it, court blocs lost for joining it) and a successor for a stranger (its laws not inherited).
    //
    // The id Coop gives stays. The server keeps the id Bellum asked for beside it, and Bellum's tests of an id's text read
    // that one too. The list is saved with Bellum's factions, and reaches players' PCs with their state (StateMirror).
    //
    // The same goes for the houses Bellum founds for heirs ("bc_partition_..."). Where Bellum wrote an id down before it made
    // the realm or house (an abdication to an heir does) the id Coop gave is put in its place,
    // or Bellum finds that the house it made is not the one it planned.
    public static class RealmIds
    {
        private const string Behaviors = "BellumCivile.Behaviors.", Key = "BCCC_RealmIds";
        private const string Factions = Behaviors + "FactionManagerBehavior", Wars = Behaviors + "ClaimFeudWarBehavior", Resolution = Behaviors + "CivilWarResolutionBehavior";
        private const string Helper = "BellumCivile.BellumKingdomVisibilityHelper";

        // Methods (their lambdas included) that test an id's text themselves instead of asking the helper.
        private static readonly (string Type, string Method)[] Tests =
        {
            (Helper, "IsBellumGeneratedKingdomId"), (Helper, "IsCivilWarShell"), (Helper, "IsTemporaryFeudKingdom"), (Helper, "HasBellumSuccessor"),
            ("BellumCivile.ArmySummonsEligibilityHelper", "IsTemporaryWarRealm"),
            ("BellumCivile.FactionObject", "StartOpenRebellion"),
            (Resolution, "FindExistingRestoredSuccessor"), (Resolution, "FindLiveTemporarySuccessorForEliminatedParent"),
            (Resolution, "CreateIndependentKingdomForGroup"), (Resolution, "PrepareRestoredRealm"), (Resolution, "IsOrphanedRestoredRealm"),
            (Behaviors + "ClaimFeudBehavior", "IsTemporaryRealmForFeud"),
            (Behaviors + "CompanionSubinfeudationService", "IsPermanentKingdom"),
            (Factions, "IsCivilWarRebelKingdom"), (Factions, "IsPlayerCourtReturnRealm"),
            (Behaviors + "FeudalTitleBehavior", "DeactivateTemporaryFeudKingdomTitles"),
            (Behaviors + "WarPeaceRevampBehavior", "IsTemporaryWarKingdom"),
            (Behaviors + "WarPeaceYearlySummaryBehavior", "GetPermanentRealmClans"),
            (Behaviors + "WarScoreBehavior", "IsValidPermanentKingdom"),
            (Behaviors + "RealmLawBehavior", "GetOrInitialize"),
            (Behaviors + "SuccessionLawBehavior", "IsGeneratedPermanentRealm"),
            (Behaviors + "BundledHeraldryBehavior", "RepairLegacyRealmBanners"),
            ("BellumCivile.Patches.BlockWhitePeacePatch", "Postfix"),
            ("BellumCivile.Patches.CivilWarMakePeacePatch", "IsOrdinaryPermanentKingdom"),
        };

        // The same for a house's id.
        private static readonly (string Type, string Method)[] HouseTests =
        {
            (Behaviors + "PartitionSuccessionBehavior", "RepairPartitionCadetParties"),
            (Behaviors + "FeudalTitleBehavior", "OnSettlementOwnerChanged"),
            ("BellumCivile.Patches.DiplomacyCadetFiefCompatibilityPatch", "ProtectLastFief"),
        };

        // The behaviours whose records hold such ids.
        private static readonly string[] Journals =
            { Behaviors + "PartitionSuccessionBehavior", Behaviors + "CrownAccessionBehavior", Behaviors + "SuccessionChallengeBehavior", Resolution };

        private static readonly Dictionary<MethodInfo, MethodInfo> HouseReplacements = new Dictionary<MethodInfo, MethodInfo>
        {
            [AccessTools.Method(typeof(string), "StartsWith", new[] { typeof(string), typeof(StringComparison) })] = AccessTools.Method(typeof(RealmIds), nameof(HouseStartsAs)),
        };

        private static readonly Dictionary<MethodInfo, MethodInfo> Replacements = new Dictionary<MethodInfo, MethodInfo>
        {
            [AccessTools.Method(typeof(string), "StartsWith", new[] { typeof(string) })] = AccessTools.Method(typeof(RealmIds), nameof(Starts)),
            [AccessTools.Method(typeof(string), "StartsWith", new[] { typeof(string), typeof(StringComparison) })] = AccessTools.Method(typeof(RealmIds), nameof(StartsAs)),
            [AccessTools.Method(typeof(string), "Contains", new[] { typeof(string) })] = AccessTools.Method(typeof(RealmIds), nameof(Has)),
            [AccessTools.Method(typeof(string), "IndexOf", new[] { typeof(string), typeof(StringComparison) })] = AccessTools.Method(typeof(RealmIds), nameof(Index)),
            [AccessTools.Method(typeof(string), "op_Equality", new[] { typeof(string), typeof(string) })] = AccessTools.Method(typeof(RealmIds), nameof(Same)),
        };

        // Coop's id -> the id Bellum asked for. Read from Coop's parallel party tick too.
        private static readonly ConcurrentDictionary<string, string> Asked = new ConcurrentDictionary<string, string>();
        private static WeakReference _campaign;
        private static Dictionary<MethodInfo, MethodInfo> _replacements;
        private static int _count;
        private static bool _learned;

        public static string Summary() => Asked.Count > 0 ? "; realms known by Bellum's own ids " + Asked.Count : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var maker = AccessTools.TypeByName(ClientKingdoms.Maker);
            var make = maker == null ? null : AccessTools.DeclaredMethod(maker, ClientKingdoms.MakerMethod);
            if (make == null || make.ReturnType != typeof(Kingdom)) missing.Add(ClientKingdoms.MakerMethod);
            else harmony.Patch(make, postfix: new HarmonyMethod(typeof(RealmIds), nameof(Made)));

            var house = AccessTools.Method(typeof(Clan), nameof(Clan.CreateClan), new[] { typeof(string) });
            if (house == null) missing.Add("Clan.CreateClan");
            else harmony.Patch(house, postfix: new HarmonyMethod(typeof(RealmIds), nameof(MadeHouse)));

            var factions = AccessTools.TypeByName(Factions);
            var sync = factions == null ? null : AccessTools.DeclaredMethod(factions, "SyncData");
            if (sync == null) missing.Add("FactionManagerBehavior.SyncData");
            else harmony.Patch(sync, postfix: new HarmonyMethod(typeof(RealmIds), nameof(Synced)));

            var tests = 0;
            foreach (var (typeName, name) in Tests.Concat(HouseTests))
            {
                _replacements = HouseTests.Contains((typeName, name)) ? HouseReplacements : Replacements;
                _count = 0;
                var type = AccessTools.TypeByName(typeName);
                if (type != null)
                    foreach (var method in WithLambdas(type, name))
                        harmony.Patch(method, transpiler: new HarmonyMethod(typeof(RealmIds), nameof(Transpiler)));
                if (_count == 0) missing.Add(typeName.Substring(typeName.LastIndexOf('.') + 1) + "." + name);
                tests += _count;
            }
            SubModule.Log("Realm ids: rebel, feud and successor realms are known by the ids Bellum gave them (" + tests + " tests).");
            if (missing.Count > 0) SubModule.Log("Realm ids: not found in this Bellum version: " + string.Join(", ", missing));
        }

        /// <summary>The id Bellum asked for when it founded the realm with this id, or the id itself.</summary>
        public static string Of(string id)
        {
            if (string.IsNullOrEmpty(id) || Asked.IsEmpty) return id;
            Current();
            return Asked.TryGetValue(id, out var asked) ? asked : id;
        }

        // A list belongs to one campaign; Coop counts its ids from the start in the next.
        private static void Current()
        {
            var campaign = Campaign.Current;
            if (campaign == null || ReferenceEquals(_campaign?.Target, campaign)) return;
            Asked.Clear();
            _campaign = new WeakReference(campaign);
            _learned = false;
        }

        private static IEnumerable<MethodInfo> WithLambdas(Type type, string name)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            return type.GetMethods(all).Where(m => m.Name == name)
                .Concat(new[] { type }.Concat(type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)).SelectMany(t => t.GetMethods(all)).Where(m => m.Name.StartsWith("<" + name + ">")))
                .Where(m => !m.IsGenericMethodDefinition && m.GetMethodBody() != null && !m.DeclaringType.ContainsGenericParameters)
                .Distinct().ToList();
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (var code in instructions)
            {
                if (code.operand is MethodInfo called && _replacements.TryGetValue(called, out var ours))
                {
                    _count++;
                    code.opcode = OpCodes.Call;
                    code.operand = ours;
                }
                yield return code;
            }
        }

        // Each answers as the string method does, or for the id Bellum asked for.
        public static bool Starts(string id, string text) => id.StartsWith(text) || Other(id, out var asked) && asked.StartsWith(text);
        public static bool StartsAs(string id, string text, StringComparison how) => id.StartsWith(text, how) || Other(id, out var asked) && asked.StartsWith(text, how);
        public static bool Has(string id, string text) => id.Contains(text) || Other(id, out var asked) && asked.Contains(text);
        public static bool Same(string a, string b) => a == b || Other(a, out var first) && first == b || Other(b, out var second) && second == a;

        public static int Index(string id, string text, StringComparison how)
        {
            var at = id.IndexOf(text, how);
            return at < 0 && Other(id, out var asked) ? asked.IndexOf(text, how) : at;
        }

        private static bool Other(string id, out string asked)
        {
            asked = Of(id);
            return !ReferenceEquals(asked, id);
        }

        private static void Made(string __0, Kingdom __result)
        {
            if (!Coop.OnServer || __result == null || string.IsNullOrEmpty(__0) || string.IsNullOrEmpty(__result.StringId) || __result.StringId == __0) return;
            Remember(__result.StringId, __0);
            Rename(__0, __result.StringId);
        }

        private const string House = "house:";   // a house and a realm can have the same id from Coop

        private static void MadeHouse(string __0, Clan __result)
        {
            if (!Coop.OnServer || __result == null || __0?.StartsWith("bc_") != true || string.IsNullOrEmpty(__result.StringId) || __result.StringId == __0) return;
            Remember(House + __result.StringId, __0);
            Rename(__0, __result.StringId);
        }

        public static bool HouseStartsAs(string id, string text, StringComparison how) => id.StartsWith(text, how) || Of(House + id).StartsWith(text, how);

        // Puts an id in the place of another in the records of Bellum's successions, wherever it stands.
        private static void Rename(string from, string to)
        {
            try
            {
                var seen = new HashSet<object>(ReferenceComparer.Instance);
                foreach (var name in Journals)
                {
                    var type = AccessTools.TypeByName(name);
                    var behaviour = Behaviour(name);
                    if (behaviour == null) continue;
                    foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.FieldType.IsValueType))
                        Replace(field.GetValue(behaviour), from, to, seen);
                }
            }
            catch (Exception ex) { SubModule.Log("Realm ids: could not put " + to + " in the place of " + from + ": " + ex.GetBaseException().Message); }
        }

        private static object Replace(object value, string from, string to, HashSet<object> seen)
        {
            if (value is string text) return text == from ? to : value;
            if (value == null || value.GetType().IsValueType || value is TaleWorlds.ObjectSystem.MBObjectBase || value is CampaignBehaviorBase || value is Delegate || !seen.Add(value)) return value;
            if (value is IDictionary map)
            {
                foreach (var key in map.Keys.Cast<object>().ToList())
                {
                    var newKey = Replace(key, from, to, seen);
                    var old = map[key];
                    var item = Replace(old, from, to, seen);
                    if (!Equals(newKey, key)) map.Remove(key);
                    if (!Equals(newKey, key) || old is string && !Equals(item, old)) map[newKey] = item;
                }
            }
            else if (value is ISet<string> set)
            {
                if (set.Remove(from)) set.Add(to);
            }
            else if (value is IList list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    var item = Replace(list[i], from, to, seen);
                    if (item is string && !Equals(item, list[i])) list[i] = item;
                }
            }
            else if (value.GetType().Assembly.GetName().Name == "BellumCivile")
            {
                for (var type = value.GetType(); type != null && type != typeof(object); type = type.BaseType)
                    foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => !f.FieldType.IsValueType))
                    {
                        var old = field.GetValue(value);
                        var item = Replace(old, from, to, seen);
                        if (old is string && !Equals(item, old)) field.SetValue(value, item);
                    }
            }
            return value;
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            bool IEqualityComparer<object>.Equals(object a, object b) => ReferenceEquals(a, b);
            int IEqualityComparer<object>.GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        private static void Remember(string id, string asked)
        {
            Current();
            Asked[id] = asked;
            SubModule.Log("Realm ids: " + id + " is Bellum's " + asked + ".");
        }

        private static void Synced(IDataStore __0)
        {
            try
            {
                Current();
                var text = string.Join("\n", Asked.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Key + "\t" + kv.Value));
                __0.SyncData(Key, ref text);
                if (__0.IsSaving) return;
                Asked.Clear();
                foreach (var pair in (text ?? "").Split('\n').Select(l => l.Split('\t')).Where(p => p.Length == 2)) Asked[pair[0]] = pair[1];
            }
            catch (Exception ex) { SubModule.Log("Realm ids: could not keep the list: " + ex.GetBaseException().Message); }
        }

        /// <summary>Server: once per campaign, the civil wars and feuds of a save made before this list was kept.</summary>
        public static void Tick()
        {
            if (!Coop.OnServer || Campaign.Current?.GameStarted != true) return;
            Current();
            if (_learned) return;
            _learned = true;
            foreach (var faction in Items(Factions, "_activeFactions"))
                if (News.Get(faction, "TrackedRebelKingdomId") is string id && News.Get(faction, "ParentKingdom") is Kingdom parent && News.Get(faction, "Leader") is Clan leader)
                    Learn(id, parent.StringId + "_rebels_" + leader.StringId);
            foreach (var war in Items(Wars, "_wars").Where(w => News.Get(w, "IsActive") is true))
            {
                Learn(News.Get(war, "ClaimantKingdomId") as string, "bc_feud_" + News.Get(war, "FeudRecordId") + "_claimant");
                Learn(News.Get(war, "HolderKingdomId") as string, "bc_feud_" + News.Get(war, "FeudRecordId") + "_holder");
            }
        }

        private static void Learn(string id, string asked)
        {
            if (id != null && id.StartsWith("Created_") && !Asked.ContainsKey(id)) Remember(id, asked);
        }

        private static object Behaviour(string name)
        {
            var type = AccessTools.TypeByName(name);
            return type == null || Campaign.Current == null ? null : typeof(Campaign).GetMethod(nameof(Campaign.GetCampaignBehavior))?.MakeGenericMethod(type).Invoke(Campaign.Current, null);
        }

        private static List<object> Items(string behaviour, string field)
        {
            var owner = Behaviour(behaviour);
            return owner != null && AccessTools.Field(owner.GetType(), field)?.GetValue(owner) is IEnumerable list ? list.Cast<object>().Where(o => o != null).ToList() : new List<object>();
        }
    }
}
