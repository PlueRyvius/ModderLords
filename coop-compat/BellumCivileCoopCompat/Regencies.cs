using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.ViewModelCollection.Map.HeirSelectionPopup;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace BellumCivileCoopCompat
{
    // A player's death when their heir is a child (audit row 6).
    //
    // In Bellum the player then picks a regent to go on as, until the child comes of age and takes over. Bellum prepares
    // that in the game's own death step, for "the player"; Coop has its own (the server lists the heirs, the player picks
    // one), so there was no regency: with only a child to follow, the player's game was over.
    //
    // Now Coop's list of heirs comes from Bellum, asked as the dying player: the regents to choose from, or the lawful
    // heirs. The player's PC is told whom the choice is for, so Bellum's own window says so. Their pick opens the regency
    // on the server. Bellum's upkeep of it runs as the player whose house it is, and when the heir comes of age the server
    // asks the player, and changes their character through Coop.
    //
    // Bellum's window also insists on the first lawful heir. Where Coop does not offer that one, its button did nothing:
    // there the game's own choice stands.
    internal static class Regencies
    {
        private const string Regency = "BellumCivile.Behaviors.RegencyBehavior";
        private const string HeirsType = "GameInterface.Services.Heroes.HeirSelection.Interfaces.HeirSelectionCampaignBehaviorInterface";
        private const string ApplyType = "GameInterface.Services.Heroes.HeirSelection.Interfaces.ApplyHeirSelectionActionInterface";
        private const string ApplyService = "GameInterface.Services.Heroes.HeirSelection.Interfaces.IApplyHeirSelectionActionInterface";

        private static readonly List<string> Missing = new List<string>();
        private static Harmony _harmony;
        private static bool _hooked, _toldMissing;
        private static Type _pendingType;
        private static FieldInfo _pending, _approved, _regencies, _regentDeaths;
        private static MethodInfo _prepare, _inject, _approve, _commit, _lawful, _enforced, _majority, _adulthood, _install, _validatePlayer, _discard;
        private static MethodInfo _apply;

        /// <summary>Server: what Bellum prepared for each dead player who has not chosen yet, and what their PC was told.</summary>
        private static readonly Dictionary<Hero, object> Prepared = new Dictionary<Hero, object>();
        private static readonly Dictionary<Hero, string> Told = new Dictionary<Hero, string>();
        /// <summary>Player's PC: the heirs Coop's window offers.</summary>
        private static List<Hero> _offered = new List<Hero>();
        private static int _opened, _ended;

        private static readonly Prompts.Site Handover = new Prompts.Site("", "", (i, a) => null, Prompts.Fallback.Nothing, "the end of a regency");

        public static string Summary() => (_opened > 0 ? "; regencies opened by players " + _opened : "") + (_ended > 0 ? "; regencies handed over " + _ended : "");

        public static void Install(Harmony harmony)
        {
            _harmony = harmony;
            var type = AccessTools.TypeByName(Regency);
            _pendingType = type == null ? null : AccessTools.Inner(type, "PendingPlayerSuccession");
            _pending = Field(type, "_pendingPlayerSuccession");
            _approved = Field(type, "_approvedPlayerSuccessorId");
            _regencies = Field(type, "_regencies");
            _regentDeaths = Field(type, "_regentDeathsInProgress");
            _prepare = Method(type, "TryPreparePlayerSuccession", 1);
            _inject = Method(type, "TryInjectPlayerSuccessionCandidates", 2);
            _approve = Method(type, "TryApprovePreparedPlayerSuccessor", 1);
            _commit = Method(type, "TryCommitApprovedPlayerSuccession", 1);
            _adulthood = Method(type, "EnsureWardAdulthood", 3);
            _install = Method(type, "TryInstallClanLeader", 3);
            _validatePlayer = Method(type, "ValidatePlayerRegency", 3);
            _discard = Method(type, "DiscardUnusedGeneratedRegent", 2);
            var laws = AccessTools.TypeByName("BellumCivile.SuccessionLawHelper");
            _lawful = Method(laws, "GetPlayablePlayerHeirs", 2);
            _majority = Method(laws, "GetAgeOfMajority", 0);
            _enforced = AccessTools.PropertyGetter(AccessTools.TypeByName("BellumCivile.BellumCivileOptions"), "EnforcePlayerSuccessionLaw");
            if (_enforced == null) Missing.Add("BellumCivileOptions.EnforcePlayerSuccessionLaw");
            if (_pendingType == null) Missing.Add("RegencyBehavior.PendingPlayerSuccession");

            // Upkeep, as the player whose house it is.
            As(harmony, Method(type, "OnBeforeHeroKilled", 4), nameof(KilledPrefix));
            As(harmony, Method(type, "ReplaceDyingWard", 3), nameof(ClanPrefix));
            As(harmony, Method(type, "EndRegencyWithoutReplacement", 2), nameof(ClanPrefix));
            As(harmony, _validatePlayer, nameof(ValidatePrefix));

            // The player's PC.
            if (_commit != null) harmony.Patch(_commit, prefix: new HarmonyMethod(typeof(Regencies), nameof(CommitPrefix)));
            var popup = AccessTools.Constructor(typeof(HeirSelectionPopupVM), new[] { typeof(Dictionary<Hero, int>) });
            if (popup == null) Missing.Add("HeirSelectionPopupVM");
            else harmony.Patch(popup, prefix: new HarmonyMethod(typeof(Regencies), nameof(PopupPrefix)));
            if (Method(AccessTools.TypeByName("BellumCivile.Patches.HeirSelectionPopupLegalHeirConfirmationPatch"), "Prefix", 1) is MethodInfo confirm)
                harmony.Patch(confirm, prefix: new HarmonyMethod(typeof(Regencies), nameof(ConfirmPrefix)));
            if (Method(AccessTools.TypeByName("BellumCivile.Patches.PlayerHeirSelectionLawPatch"), "Prefix", 1) is MethodInfo law)
                harmony.Patch(law, prefix: new HarmonyMethod(typeof(Regencies), nameof(LawPrefix)));
            Agency.Listen("regent", OnTold);

            SubModule.Log("Regencies: a player whose heir is a child chooses a regent to go on as.");
            if (Missing.Count > 0) SubModule.Log("Regencies: not found in this Bellum version: " + string.Join(", ", Missing));
            TryHookCoop();
        }

        private static FieldInfo Field(Type type, string name)
        {
            var field = type == null ? null : AccessTools.Field(type, name);
            if (field == null) Missing.Add("RegencyBehavior." + name);
            return field;
        }

        private static MethodInfo Method(Type type, string name, int count)
        {
            var method = type == null ? null : AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
            if (method == null) Missing.Add((type?.Name ?? "?") + "." + name);
            return method;
        }

        private static void As(Harmony harmony, MethodInfo method, string prefix)
        {
            if (method != null) harmony.Patch(method, prefix: new HarmonyMethod(typeof(Regencies), prefix), finalizer: new HarmonyMethod(typeof(Regencies), nameof(LeaveFinalizer)));
        }

        private static void TryHookCoop()
        {
            if (_hooked || _harmony == null || Missing.Count > 0) return;
            var heirs = AccessTools.TypeByName(HeirsType);
            var apply = AccessTools.TypeByName(ApplyType);
            if (heirs == null || apply == null) return;
            var list = AccessTools.DeclaredMethod(heirs, "GetHeirs", new[] { typeof(Hero) });
            _apply = AccessTools.DeclaredMethod(apply, "ApplyByDeath", new[] { typeof(Hero), typeof(Hero), typeof(MobileParty) });
            if (list == null || list.ReturnType != typeof(Dictionary<Hero, int>) || _apply == null)
            {
                if (!_toldMissing) SubModule.Log("Regencies: Coop's choice of an heir has changed shape; players get no regents.");
                _toldMissing = true;
                return;
            }
            _harmony.Patch(list, postfix: new HarmonyMethod(typeof(Regencies), nameof(HeirsPostfix)));
            _harmony.Patch(_apply, prefix: new HarmonyMethod(typeof(Regencies), nameof(ApplyPrefix)));
            _hooked = true;
            SubModule.Log("Regencies: on the server, Coop's list of a dead player's heirs follows Bellum's law.");
        }

        private static object Behavior() => RemoteCalls.Behaviour(Regency);

        private static object Record(Clan clan) => clan == null || Behavior() == null ? null
            : ((IEnumerable)_regencies.GetValue(Behavior()))?.Cast<object>().FirstOrDefault(r => r != null && News.Get(r, "ClanId") as string == clan.StringId);

        private static Hero Hero_(object id) => id is string text && text.Length > 0 ? Hero.FindFirst(h => h.StringId == text) : null;

        // ---- server: upkeep as the player whose house it is ----

        private static IDisposable Enter(Clan clan)
        {
            var leader = clan?.Leader;
            return Coop.OnServer && News.OnMain && AsPlayer.Current != leader && Coop.IsPlayerHero(leader) ? Prompts.Enter(leader, "a regency in their house") : null;
        }

        private static void ClanPrefix(Clan __0, out IDisposable __state) => __state = Enter(__0);

        private static void LeaveFinalizer(IDisposable __state) => __state?.Dispose();

        // Bellum passes "the player's" regency on only when it found the player's house: here any player's (PlayerHouses).
        private static bool ValidatePrefix(object __0, out IDisposable __state)
        {
            __state = null;
            if (!Coop.OnServer) return true;
            var clan = Clan.All.FirstOrDefault(c => c?.StringId == News.Get(__0, "ClanId") as string);
            __state = Enter(clan);
            return AsPlayer.Current != null && AsPlayer.Current.Clan == clan;
        }

        private static void KilledPrefix(object __instance, Hero __0, out IDisposable __state)
        {
            __state = null;
            var clan = __0?.Clan;
            if (!Coop.OnServer || clan == null || !PlayerHouses.IsHouse(clan)) return;
            __state = Enter(clan);
            if (clan.Leader != __0 || AsPlayer.Current != __0) return;
            // In single player the choice is made before the death; here Coop asks after it. Bellum prepares it now, while
            // the family is whole, and is told a regent dies, so nothing passes to the regent's own heirs.
            var record = Record(clan);
            if (record != null && News.Get(record, "RegentHeroId") as string == __0.StringId)
            {
                (_regentDeaths.GetValue(__instance) as HashSet<string>)?.Add(__0.StringId);
                if (News.Get(record, "RegentWasGenerated") is true) Claims(__0, Hero_(News.Get(record, "WardHeroId")));
            }
            Prepare(__0);
        }

        private static void Claims(Hero from, Hero to)
        {
            var titles = RemoteCalls.Behaviour("BellumCivile.Behaviors.FeudalTitleBehavior");
            if (titles != null && to != null) AccessTools.Method(titles.GetType(), "ReassignClaimsForRegencyTransition")?.Invoke(titles, new object[] { from, to, "a player's regent died" });
        }

        // ---- server: whom a dead player may go on as ----

        /// <summary>Bellum's regents (or the grown heir of a regency) for this player's death; null when there are none.</summary>
        private static Dictionary<Hero, int> Prepare(Hero hero)
        {
            var behavior = Behavior();
            if (behavior == null || Missing.Count > 0) return null;
            Dictionary<Hero, int> found = null;
            var before = _pending.GetValue(behavior);
            try
            {
                Prepared.TryGetValue(hero, out var kept);
                AsPlayer.Run(hero, () =>
                {
                    // Twice at most: those prepared at the death may have died or been taken since.
                    for (var i = 0; i < 2 && found == null; i++)
                    {
                        _pending.SetValue(behavior, i == 0 ? kept : null);
                        if (i > 0 && kept == null) break;
                        if (!(_prepare.Invoke(behavior, new object[] { hero }) is true)) break;
                        var args = new object[] { hero.Clan, null };
                        if (!(_inject.Invoke(behavior, args) is true)) continue;
                        found = ((Dictionary<Hero, int>)args[1]).Where(p => !Coop.IsPlayerHero(p.Key)).ToDictionary(p => p.Key, p => p.Value);
                        if (found.Count == 0) found = null;
                        break;
                    }
                });
                if (found == null) Prepared.Remove(hero);
                else Prepared[hero] = _pending.GetValue(behavior);
            }
            catch (Exception ex)
            {
                found = null;
                Prepared.Remove(hero);
                SubModule.Log("Regencies: Bellum could not prepare " + hero.StringId + "'s succession: " + ex.GetBaseException().Message);
            }
            finally { _pending.SetValue(behavior, before); }
            return found;
        }

        private static void HeirsPostfix(Hero __0, ref Dictionary<Hero, int> __result)
        {
            if (!Coop.OnServer || !News.OnMain || __0?.Clan == null || __0.Clan.Leader != __0 || !Coop.IsPlayerHero(__0)) return;
            var found = Prepare(__0);
            Tell(__0, found == null ? null : Prepared[__0]);
            if (found != null) { __result = found; return; }
            if (!(_enforced.Invoke(null, null) is true)) return;
            List<Hero> lawful = null;
            var hero = __0;
            AsPlayer.Run(hero, () => lawful = _lawful.Invoke(null, new object[] { hero.Clan, hero }) as List<Hero>);
            lawful = lawful?.Where(h => !Coop.IsPlayerHero(h)).ToList();
            // No lawful heir: Coop's own list, so the player's game goes on.
            if (lawful == null || lawful.Count == 0) return;
            __result = new Dictionary<Hero, int>();
            foreach (var heir in lawful) __result[heir] = 1000000 - __result.Count;
        }

        private static void ApplyPrefix(Hero __0, Hero __1)
        {
            if (!Coop.OnServer || __0 == null || __1 == null || !Prepared.TryGetValue(__0, out var prepared)) return;
            Prepared.Remove(__0);
            Told.Remove(__0);
            var behavior = Behavior();
            var before = _pending.GetValue(behavior);
            try
            {
                using (Prompts.Enter(__0, "a regency in their house"))
                {
                    _pending.SetValue(behavior, prepared);
                    if (_approve.Invoke(behavior, new object[] { __1 }) is true && _commit.Invoke(behavior, new object[] { __1 }) is true)
                    {
                        _opened++;
                        Owed.Add(__1);
                        SubModule.Log("Regencies: " + __0.StringId + " goes on as " + __1.StringId + (Record(__0.Clan) is object record ? ", regent for " + News.Get(record, "WardHeroId") : "") + ".");
                    }
                    else SubModule.Log("Regencies: Bellum did not take " + __1.StringId + " as regent after " + __0.StringId + ".");
                }
                // The regent Bellum made up for this death, and another was chosen.
                var made = Hero_(News.Get(prepared, "GeneratedCandidateHeroId"));
                if (made != null && made != __1) _discard.Invoke(null, new object[] { made, true });
            }
            catch (Exception ex) { SubModule.Log("Regencies: Bellum could not open the regency after " + __0.StringId + ": " + ex.GetBaseException().Message); }
            finally
            {
                _pending.SetValue(behavior, before);
                _approved.SetValue(behavior, null);
            }
        }

        // ---- the choice on the player's PC ----

        private static void Tell(Hero hero, object pending)
        {
            var args = pending == null ? new[] { hero.StringId } : new[]
            {
                hero.StringId, (string)News.Get(pending, "WardHeroId"), Convert.ToInt32(News.Get(pending, "Mode")).ToString(),
                (string)News.Get(pending, "GeneratedCandidateHeroId") ?? "", News.Get(pending, "UsedHouseContinuityFallback") is true ? "1" : "0",
                string.Join(",", (List<string>)News.Get(pending, "CandidateHeroIds")),
            };
            var text = string.Join("|", args);
            if (Told.TryGetValue(hero, out var told) ? told == text && Coop.IsConnectedPlayer(hero) : pending == null) return;
            if (Agency.ToPlayer(hero, "regent", args)) Told[hero] = text;
            else Told.Remove(hero);   // told again when they are back
        }

        private static void OnTold(string[] args)
        {
            var behavior = Behavior();
            if (behavior == null || Missing.Count > 0 || args.Length == 0 || args[0] != Hero.MainHero?.StringId) return;
            if (args.Length < 6) { _pending.SetValue(behavior, null); return; }
            var pending = Activator.CreateInstance(_pendingType, true);
            void Set(string name, object value) => AccessTools.Field(_pendingType, name).SetValue(pending, value);
            Set("DyingHeroId", args[0]);
            Set("WardHeroId", args[1]);
            Set("Mode", Enum.ToObject(AccessTools.Field(_pendingType, "Mode").FieldType, int.Parse(args[2])));
            Set("GeneratedCandidateHeroId", args[3]);
            Set("UsedHouseContinuityFallback", args[4] == "1");
            Set("CandidateHeroIds", args[5].Split(',').ToList());
            Set("IntroductionShown", true);
            _pending.SetValue(behavior, pending);
        }

        // Chosen on this PC: the server opens the regency (ApplyPrefix), and its state arrives like any other.
        private static bool CommitPrefix(object __instance, Hero __0, ref bool __result)
        {
            if (!Coop.OnPlayerPc) return true;
            __result = __0 != null && _approved.GetValue(__instance) as string == __0.StringId;
            _approved.SetValue(__instance, null);
            if (__result) _pending.SetValue(__instance, null);
            return false;
        }

        private static void PopupPrefix(Dictionary<Hero, int> __0) => _offered = __0?.Keys.ToList() ?? new List<Hero>();

        /// <summary>This PC: whether Bellum's window may insist on its lawful heir, which must be one the server offers.</summary>
        private static bool Insists()
        {
            if (!Coop.OnPlayerPc || _lawful == null || Behavior() == null || _pending?.GetValue(Behavior()) != null) return true;
            if (!(_enforced?.Invoke(null, null) is true) || Clan.PlayerClan == null || Hero.MainHero == null) return true;
            var first = (_lawful.Invoke(null, new object[] { Clan.PlayerClan, Hero.MainHero }) as List<Hero>)?.FirstOrDefault();
            return first != null && _offered.Contains(first);
        }

        private static bool ConfirmPrefix(ref bool __result)
        {
            if (Insists()) return true;
            __result = true;
            return false;
        }

        private static bool LawPrefix() => !Coop.OnPlayerPc || _approved?.GetValue(Behavior()) != null || Insists();

        // ---- server: the heir comes of age ----

        /// <summary>Players' new heroes whose PC is still to be sent the state.</summary>
        private static readonly HashSet<Hero> Owed = new HashSet<Hero>();

        /// <summary>Every few seconds, on both sides (a player's PC only hooks nothing: Coop's types may load late).</summary>
        public static void Tick()
        {
            TryHookCoop();
            if (!Coop.OnServer || !_hooked || Behavior() == null) return;
            foreach (var hero in Prepared.Keys.Where(h => !Coop.IsPlayerHero(h) || h.IsAlive && h.DeathMark == KillCharacterAction.KillCharacterActionDetail.None).ToList())
            {
                Prepared.Remove(hero);
                Told.Remove(hero);
            }
            // Whom a player has just gone on as: their PC gets Bellum's state now, not with the next game day's.
            foreach (var hero in Owed.Where(h => Coop.IsConnectedPlayer(h)).ToList())
            {
                Owed.Remove(hero);
                StateMirror.SendTo(hero);
            }
            Owed.RemoveWhere(h => !h.IsAlive);
            foreach (var hero in News.Everyone().ToList())
            {
                var record = Record(hero.Clan);
                if (record == null || !Ready(record, hero, out var ward) || Prompts.IsAsked(hero, Handover)) continue;
                Prompts.InFrame(hero, Handover, () => InformationManager.ShowInquiry(new InquiryData("The regency ends",
                    ward.Name + " is of age and takes over as head of " + hero.Clan.Name + ". Your regency as " + hero.Name + " is over.\n\nYou go on as " + ward.Name + ".",
                    true, false, "Go on as " + ward.Name, "", () => Prompts.Later(() => HandOver(hero)), null), true));
            }
        }

        private static bool Free(MobileParty party) => party == null || party.MapEvent == null && party.SiegeEvent == null && party.Army == null;

        private static bool Ready(object record, Hero regent, out Hero ward)
        {
            ward = Hero_(News.Get(record, "WardHeroId"));
            var why = Waits(record, regent, ward);
            if (why != null && ward != null && !ward.IsChild && (!Waiting.TryGetValue(regent, out var told) || told != why))
            {
                Waiting[regent] = why;
                SubModule.Log("Regencies: " + regent.StringId + "'s regency for " + ward.StringId + " goes on for now: " + why + ".");
            }
            return why == null;
        }

        /// <summary>What each player regent's handover was last seen waiting for (logged once per change).</summary>
        private static readonly Dictionary<Hero, string> Waiting = new Dictionary<Hero, string>();

        /// <summary>Why the heir can't take over yet, or null when they can.</summary>
        private static string Waits(object record, Hero regent, Hero ward)
        {
            if (ward == null || !ward.IsAlive || ward.Clan != regent.Clan) return "the heir is not in the house";
            if (ward.Age < Convert.ToSingle(_majority.Invoke(null, null))) return "the heir is not of age";
            if (ward.IsDisabled || ward.IsPrisoner || ward.IsTraveling) return "the heir is away (" + ward.HeroState + ")";
            if (!Free(ward.PartyBelongedTo)) return "the heir's party is busy";
            if (Coop.IsPlayerHero(ward)) return "the heir is played already";
            if (!regent.IsAlive || regent.IsPrisoner) return "the regent is not free";
            if (regent.Clan.Leader != regent) return "the house is led by " + regent.Clan.Leader?.StringId;
            if (News.Get(record, "RegentHeroId") as string != regent.StringId) return "the regent on record is " + News.Get(record, "RegentHeroId");
            if (regent.PartyBelongedTo == null || regent.PartyBelongedTo.LeaderHero != regent) return "the regent leads no party";
            return Free(regent.PartyBelongedTo) ? null : "the regent's party is busy";
        }

        /// <summary>Server: the regent's player goes on as the heir who came of age. For tests: what came of it.</summary>
        public static string HandOver(Hero regent)
        {
            string Done(string what)
            {
                SubModule.Log("Regencies: " + regent?.StringId + "'s regency: " + what + ".");
                return what;
            }
            var record = Record(regent?.Clan);
            if (record == null || !_hooked) return Done("there is none");
            if (!Ready(record, regent, out var ward)) return Done("not now");
            var behavior = Behavior();
            var party = regent.PartyBelongedTo;
            var led = false;
            AsPlayer.Run(regent, () =>
            {
                if (!(_adulthood.Invoke(behavior, new[] { regent.Clan, record, (object)ward }) is true)) return;
                if (ward.IsNotSpawned) ward.ChangeState(Hero.CharacterStates.Active);
                if (ward.PartyBelongedTo == null) AddHeroToPartyAction.Apply(ward, party, false);
                led = _install.Invoke(null, new object[] { regent.Clan, ward, "a player's regency ends" }) is true;
            });
            if (!led) return Done("the heir could not take over");
            // Coop's own change of a player's character. The heir leads the house already, so no crown is passed on by it.
            _apply.Invoke(Coop.Service(ApplyService), new object[] { regent, ward, party });
            if (!Coop.IsPlayerHero(ward)) return Done("Coop did not change the player's character");
            // Bellum closes a regency whose heir plays and leads: claims, notice and record.
            using (Prompts.Enter(ward, "the end of a regency"))
                _validatePlayer.Invoke(behavior, new[] { record, ward, (object)regent });
            _ended++;
            Owed.Add(ward);
            return Done(Record(ward.Clan) == null ? "ended" : "the record stayed");
        }
    }
}
