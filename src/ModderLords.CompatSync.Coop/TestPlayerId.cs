using System;
using GameInterface.Services.Entity;
using HarmonyLib;
using ModderLords.CompatSync;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Test runs only: a second (third, ...) player's game on the same PC joins Coop as a player of its own. Coop keys
/// players by controller id, and a player's game takes its platform (Steam) id as that id, so two games on one account
/// would be one player: the server refuses the second, or hands it the first one's hero. Here client:N (N ≥ 2) appends
/// "-N" to the id Coop sets, after Coop sets it. Installed only when this game was started with the launcher's test
/// switch naming client:2 or later (ModderLords.Testing.TestHost); a game started any other way never patches anything.
/// Coop's own code is not copied: this calls its public ControllerIdProvider members.
/// </summary>
public static class TestPlayerId
{
    private static readonly Harmony Harmony = new Harmony("ModderLords.Compat.TestPlayerId");
    private static string? _suffix;

    /// <summary>Patches Coop's controller id for client slot <paramref name="slot"/>; a one-line report.</summary>
    public static string Install(int slot)
    {
        if (slot < 2) return "TEST MODE: client:1 keeps its own player id";
        if (_suffix != null) return "TEST MODE: the test player id is already installed";
        var target = AccessTools.Method(typeof(ControllerIdProvider), nameof(ControllerIdProvider.SetControllerAsPlatformId));
        if (target == null) return "TEST MODE: Coop has no ControllerIdProvider.SetControllerAsPlatformId; client:" + slot + " joins with the account's own id";
        _suffix = "-" + slot;
        Harmony.Patch(target, postfix: new HarmonyMethod(typeof(TestPlayerId), nameof(AfterPlatformId)));
        return $"TEST MODE: client:{slot} joins Coop as a player of its own (its player id ends in {_suffix})";
    }

    private static void AfterPlatformId(ControllerIdProvider __instance)
    {
        try
        {
            var id = __instance.ControllerId;
            if (_suffix == null || string.IsNullOrEmpty(id) || id.EndsWith(_suffix, StringComparison.Ordinal)) return;
            __instance.SetControllerId(id + _suffix);
            // The id itself is the account's Steam id: only its ending is logged.
            Log.Info($"TEST MODE: player id set for this test player (ends in {_suffix})");
        }
        catch (Exception ex) { Log.Warn("TEST MODE: could not set this test player's id: " + ex.GetBaseException().Message); }
    }
}
