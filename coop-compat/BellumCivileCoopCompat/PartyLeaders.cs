using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.ViewModelCollection.ClanManagement.Categories;
using TaleWorlds.Library;

namespace BellumCivileCoopCompat
{
    // A player's PC: a companion Bellum would relieve of command is not given a party in the first place.
    //
    // Bellum lets a retainer (anyone in the clan who is no kin of its head) lead a party only with an estate or an active
    // indenture, and checks it as the clan screen makes the party. Coop's own patch answers there first, sends the request to
    // the server and skips the rest, Bellum's check included. The server made the party, and Bellum disbanded it within the
    // hour and left the companion a fugitive, without a word to the player.
    //
    // The check runs here ahead of Coop's, for a new party and for a new leader of one, and says what the companion needs.
    internal static class PartyLeaders
    {
        private static MethodInfo _isRetainer, _hasSupport, _reason;
        private static bool _installed;
        private static int _refused;

        public static string Summary() => _refused > 0 ? "; companions kept from a party Bellum would disband " + _refused : "";

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            var membership = AccessTools.TypeByName("BellumCivile.HouseholdMembership");
            var lordships = AccessTools.TypeByName("BellumCivile.Behaviors.LordshipBehavior");
            var eligibility = AccessTools.TypeByName("BellumCivile.LordshipEligibility");
            _isRetainer = membership == null ? null : AccessTools.DeclaredMethod(membership, "IsRetainer", new[] { typeof(Hero) });
            _hasSupport = lordships == null ? null : AccessTools.DeclaredMethod(lordships, "HasServiceSupport", new[] { typeof(Hero) });
            _reason = eligibility == null ? null : AccessTools.DeclaredMethod(eligibility, "Reason", new[] { typeof(bool) });
            if (_isRetainer == null) missing.Add("HouseholdMembership.IsRetainer");
            if (_hasSupport == null) missing.Add("LordshipBehavior.HasServiceSupport");
            if (_reason == null) missing.Add("LordshipEligibility.Reason");
            SubModule.Log(missing.Count == 0
                ? "Party leaders: a companion without an estate or indenture is not given a party."
                : "Party leaders: not found in this Bellum version: " + string.Join(", ", missing));
        }

        /// <summary>A player's PC, in a campaign: the clan screen's own code is patched only now, as its texts exist from here on.</summary>
        public static void Tick()
        {
            if (_installed || _isRetainer == null || _hasSupport == null) return;
            _installed = true;
            var harmony = new Harmony(SubModule.HarmonyId);
            var missing = new List<string>();
            foreach (var (name, prefix) in new[] { ("CreateNewClanParty", nameof(NewPartyPrefix)), ("OnPartyLeaderChanged", nameof(NewLeaderPrefix)) })
            {
                var method = AccessTools.DeclaredMethod(typeof(ClanPartiesVM), name);
                if (method == null) missing.Add(name);
                else harmony.Patch(method, prefix: new HarmonyMethod(typeof(PartyLeaders), prefix) { priority = Priority.First });
            }
            if (missing.Count > 0) SubModule.Log("Party leaders: not found in this game version: ClanPartiesVM." + string.Join(", ", missing));
        }

        private static bool NewPartyPrefix(Hero __0) => Allowed(__0);

        // Caravans, convoys and the like need no estate. A party waiting for a leader has no party yet, and does.
        private static bool NewLeaderPrefix(ClanPartiesVM __instance, Hero __0)
        {
            var party = __instance.CurrentSelectedParty?.Party?.MobileParty;
            return party != null && !party.IsLordParty || Allowed(__0);
        }

        private static bool Allowed(Hero hero)
        {
            if (!Coop.OnPlayerPc || !NeedsBacking(hero)) return true;
            _refused++;
            InformationManager.DisplayMessage(new InformationMessage(Reason(hero), Colors.Red));
            return false;
        }

        /// <summary>Whether Bellum would relieve this hero of a party: a retainer with neither an estate nor an indenture.</summary>
        internal static bool NeedsBacking(Hero hero)
        {
            if (hero == null) return false;
            try
            {
                var lordships = RemoteCalls.Behaviour("BellumCivile.Behaviors.LordshipBehavior");
                return lordships != null && _isRetainer.Invoke(null, new object[] { hero }) is true
                    && _hasSupport.Invoke(lordships, new object[] { hero }) is false;
            }
            catch (Exception ex)
            {
                SubModule.Log("Party leaders: could not check " + hero.StringId + ": " + ex.GetBaseException().Message);
                return false;
            }
        }

        private static string Reason(Hero hero)
        {
            var bellums = _reason?.Invoke(null, new object[] { false })?.ToString();
            return Names.Plain(hero) + ": " + (string.IsNullOrEmpty(bellums) ? "Bellum lets a companion lead a party only with an estate or an indenture." : bellums)
                + " Talk to them to agree one.";
        }
    }
}
