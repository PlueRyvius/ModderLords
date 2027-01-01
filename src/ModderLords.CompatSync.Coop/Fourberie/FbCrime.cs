using HarmonyLib;
using ModderLords.CompatSync;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>
/// fourb-crime (docs/FOURBERIE-LAYER-PLAN.md, phase 6b). Coop keeps each player's crime ratings itself and credits a
/// change to whoever stands in as the player, which a player's run (FbBooks.Enter) already sets, and it asks for and
/// applies the daily change once per player. So nothing is stored here. Older saves' books may hold an "ml_crime"
/// section from when this layer kept the ratings; it is ignored and gone at the next save.
///
/// What is left is a player's game: Coop sends every crime its code raises to the server. Inside a handler the server
/// runs for this player too, the server's own run raises it, so this game's copy is not sent.
/// </summary>
internal static class FbCrime
{
    /// <summary>Prefix on ChangeCrimeRatingAction.ApplyInternal, above Coop's, which would send the change.</summary>
    internal static bool ClientPrefix() => !FbRecordGate.InServerRun;
}

internal sealed class FbCrimeComponent : IFbComponent
{
    private const string Owner = "ModderLords.Fourberie.Crime";

    public string Id => "crime";

    public string? SkipReason(FbContext context)
    {
        if (context.IsServer) return "server (Coop keeps each player's crime)";
        return AccessTools.Method(typeof(ChangeCrimeRatingAction), "ApplyInternal") == null ? "ChangeCrimeRatingAction.ApplyInternal not found" : null;
    }

    public string Install(FbContext context)
    {
        new Harmony(Owner).Patch(AccessTools.Method(typeof(ChangeCrimeRatingAction), "ApplyInternal"),
            prefix: new HarmonyMethod(typeof(FbCrime), nameof(FbCrime.ClientPrefix)) { priority = Priority.First + 300 });
        return "crimes in handlers the server runs for this player are left to the server";
    }
}
