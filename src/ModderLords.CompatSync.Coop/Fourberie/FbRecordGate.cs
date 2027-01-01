using System;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;

namespace ModderLords.CompatSync.Coop.Fourberie;

/// <summary>
/// Whether a world change on a player's game is one to record for the server (fourb-effects): it must come from the
/// mod's code (a mod frame on the stack), not from code the server already runs for the player (a fanned-out handler,
/// flagged by <see cref="ServerRunPrefix"/>: recording it would apply the change twice), and not from inside another
/// recorded call (the server's replay of the outer call makes the inner change itself). Relayed methods never run on a
/// player's game, so they need no flag.
///
/// Free of game and Coop types so the tests can drive it with real Harmony and a stand-in mod.
/// </summary>
public static class FbRecordGate
{
    [ThreadStatic] private static int _depth;
    [ThreadStatic] private static int _serverRun;

    /// <summary>The mod's assembly; null = never record.</summary>
    public static Assembly? Mod { get; set; }

    /// <summary>True on a player's game in a co-op session; null = never record.</summary>
    public static Func<bool>? IsCoopClient { get; set; }

    /// <summary>
    /// Prefix/finalizer pair for every mod method the server runs itself (fanned-out handlers): while one runs on this
    /// thread nothing is recorded. A flag, tested before the stack is walked: these handlers are the mod's own code too,
    /// so the stack alone would say to record.
    /// </summary>
    public static void ServerRunPrefix() => _serverRun++;

    public static void ServerRunFinalizer()
    {
        if (_serverRun > 0) _serverRun--;
    }

    /// <summary>On a player's game in a co-op session: inside a handler the server also runs for this player.</summary>
    public static bool InServerRun => _serverRun > 0 && IsCoopClient?.Invoke() == true;

    public static bool Recording => _depth > 0;

    /// <summary>
    /// Call from a prefix. True: record this call, and call <see cref="Leave"/> when it ends (a finalizer). False: do not
    /// record, and do not call Leave.
    /// </summary>
    public static bool TryEnter()
    {
        if (_depth > 0 || _serverRun > 0 || Mod == null || IsCoopClient?.Invoke() != true || !FromMod()) return false;
        _depth++;
        return true;
    }

    public static void Leave()
    {
        if (_depth > 0) _depth--;
    }

    /// <summary>A frame of the mod's own code is on the stack.</summary>
    private static bool FromMod() => FirstFrameOf(Mod!, new StackTrace(2, false).GetFrames()) != null;

    /// <summary>
    /// The innermost of these frames that is the mod's own code. A mod method with a Harmony patch on it (every Leave
    /// option, FbLeave) runs as a replacement that belongs to no type, so such a frame is taken back to its original.
    /// </summary>
    internal static MethodBase? FirstFrameOf(Assembly mod, StackFrame[]? frames)
    {
        if (frames == null) return null;
        foreach (var frame in frames)
        {
            var method = frame.GetMethod();
            if (method?.DeclaringType == null) method = Harmony.GetMethodFromStackframe(frame);
            if (method?.DeclaringType?.Assembly == mod) return method;
        }
        return null;
    }
}
