using System;
using System.Collections.Generic;
using HarmonyLib;
using TaleWorlds.CampaignSystem.CampaignBehaviors;
using TaleWorlds.CampaignSystem.Party.PartyComponents;
using TaleWorlds.CampaignSystem.Settlements;

namespace ModderLords.Compat;

/// <summary>
/// Stops the game throwing when a bandit party that never had a hideout enters one (issue #647).
///
/// <para>Looter and deserter parties belong to a town or village (<c>_relatedSettlement</c>) and have no hideout. When
/// one enters a hideout, <c>Hideout.OnPartyEntered</c> makes that its home and
/// <c>BanditSpawnCampaignBehavior.OnHomeHideoutChanged</c> reads the old hideout's settlement without a null check.</para>
///
/// <para>The game counts a party at its <c>HomeSettlement</c> when it is created and takes it off its
/// <c>HomeSettlement</c> when it is destroyed. For these parties the first is the related settlement and the second is
/// the new hideout, so the guard moves the count from one to the other, as the game does between two hideouts.</para>
///
/// <para>Only the server registers this behavior's events in Coop, so the guard belongs with the server guards.</para>
/// </summary>
internal static class HideoutCountGuard
{
    private static readonly HideoutCountPolicy Policy = new HideoutCountPolicy();
    private static AccessTools.FieldRef<BanditSpawnCampaignBehavior, Dictionary<Settlement, int>>? _counts;
    private static AccessTools.FieldRef<BanditPartyComponent, Settlement>? _relatedSettlement;

    internal static string Install(Harmony harmony)
    {
        var target = AccessTools.Method(typeof(BanditSpawnCampaignBehavior), "OnHomeHideoutChanged",
            new[] { typeof(BanditPartyComponent), typeof(Hideout) });
        if (target == null
            || AccessTools.Field(typeof(BanditSpawnCampaignBehavior), "_banditCountsPerHideout")?.FieldType != typeof(Dictionary<Settlement, int>)
            || AccessTools.Field(typeof(BanditPartyComponent), "_relatedSettlement")?.FieldType != typeof(Settlement))
            return "not installed: the bandit count method or its fields are not in this game";
        _counts = AccessTools.FieldRefAccess<BanditSpawnCampaignBehavior, Dictionary<Settlement, int>>("_banditCountsPerHideout");
        _relatedSettlement = AccessTools.FieldRefAccess<BanditPartyComponent, Settlement>("_relatedSettlement");
        // Last, so a mod that skips the count for its own parties (Bellum Civile's highwaymen) has decided before us.
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(HideoutCountGuard), nameof(Prefix)) { priority = Priority.Last });
        return "installed";
    }

    private static bool Prefix(BanditSpawnCampaignBehavior __instance, BanditPartyComponent? __0, Hideout? __1, bool __runOriginal)
    {
        if (!HideoutCountPolicy.ShouldHandle(__runOriginal, __1)) return __runOriginal;
        try
        {
            if (__0 == null) return false;
            var from = _relatedSettlement!(__0);
            var to = __0.HomeSettlement;
            var party = __0.MobileParty;
            var id = party?.StringId ?? "(no party)";
            if (Policy.ShouldLog(id))
                Log.Info($"hideout count: party {id} (clan {party?.ActualClan?.StringId ?? "none"}) had no hideout, only " +
                         $"{from?.StringId ?? "no settlement"}, and entered {to?.StringId ?? "none"}; counted there");
            if (_counts!(__instance) is { } counts) HideoutCountPolicy.Move(counts, from, to);
        }
        catch (Exception ex)
        {
            if (Policy.ShouldLog("failed: " + ex.GetType().Name))
                Log.Warn("hideout count: could not count a party: " + ex.GetBaseException().Message);
        }
        return false;   // the original would throw on the missing old hideout
    }
}
