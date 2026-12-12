using ModderLords.Core.Compat.Authority;
using ModderLords.Core.Modules;
using ModderLords.Core.Reports;

namespace ModderLords.Core.Compat;

/// <summary>
/// What the launcher can say on its own about a mod that has no curated compat record, and why. Only ever shown where
/// there is no record: a record is somebody's tested result and always wins (<see cref="CompatBadge.WithAuto"/>).
/// </summary>
/// <param name="LikelyWorks">True only when every signal checked was clean; false is "Unknown", never "Broken".</param>
/// <param name="Reasons">One line per signal, the deciding ones first. Shown in the Compat cell's tooltip.</param>
public sealed record AutoCompatResult(bool LikelyWorks, IReadOnlyList<string> Reasons);

/// <summary>
/// The signals that decide an <see cref="AutoCompatResult"/>, gathered by whoever has them. Null means "not known yet"
/// (still scanning) or "could not be found out", and is treated as a reason to stay Unknown.
/// </summary>
/// <param name="Scan">The IL-metadata scan (<see cref="AssemblyScan"/>).</param>
/// <param name="MissingServerClasses">Server submodule classes the manifest names and the DLLs lack (<see cref="Overlay.OverlayPlanner.MissingServerSubmoduleClasses"/>).</param>
/// <param name="Authority">The authority classifier's report, or null when it was not run or Coop was not found.</param>
/// <param name="Crash">The public crash counts for this mod at this version; null when there is nothing to say.</param>
public sealed record AutoCompatSignals(
    ScanResult? Scan,
    IReadOnlyList<string>? MissingServerClasses,
    AuthorityReport? Authority,
    CrashModNote? Crash);

/// <summary>
/// Combines signals the launcher already computes into a conservative verdict for a mod nobody has recorded.
///
/// Deliberately narrow. Two kinds of mod can be "Likely works":
/// <list type="bullet">
/// <item>Data-only mods: XML content, no code. The server loads the data, nothing runs, and Coop's join check makes
/// every player have the same version.</item>
/// <item>Code mods the scan finds server-safe, whose manifest does not mark them client-only, whose server submodule
/// classes all exist, and whose entry points the authority classifier finds nothing to gate, relay, sync or review
/// in.</item>
/// </list>
/// Anything else, including a mod whose code could not be classified because Coop's GameInterface.dll was not found,
/// stays Unknown with the reason. A crash note for this version always keeps a mod Unknown.
/// </summary>
public static class AutoCompat
{
    /// <summary>True when the authority classifier is worth running for this mod: every cheaper check already passed.</summary>
    public static bool NeedsAuthority(DiscoveredModule mod, AutoCompatSignals signals) =>
        mod.HasCode && Blockers(mod, signals with { Authority = null }, includeAuthority: false).Count == 0;

    public static AutoCompatResult Judge(DiscoveredModule mod, AutoCompatSignals signals)
    {
        var blockers = Blockers(mod, signals, includeAuthority: true);
        if (blockers.Count > 0) return new AutoCompatResult(false, blockers);

        return mod.HasCode
            ? new AutoCompatResult(true,
            [
                "Server-safe: its code references nothing the dedicated server lacks.",
                signals.Authority!.Roots.Count == 0
                    ? "No entry points that change the world were found."
                    : $"Its {signals.Authority.Roots.Count} entry point(s) are local, run the same on every peer, or are already handled by Coop: nothing to gate or relay.",
                "No crashes reported for this version.",
            ])
            : new AutoCompatResult(true,
            [
                "Data only: XML content and assets, no code to run on the server.",
                "No crashes reported for this version.",
            ]);
    }

    private static List<string> Blockers(DiscoveredModule mod, AutoCompatSignals s, bool includeAuthority)
    {
        var reasons = new List<string>();
        if (s.Crash is { } crash)
            reasons.Add($"Crashed in {crash.ModSets} mod sets this week" + (crash.Where is { } w ? $", mostly in {w}." : "."));
        if (!mod.HasCode) return reasons;

        if (mod.HasHeadlessExclusions)
            reasons.Add("Its manifest marks it client-only; running it on the server overrides that.");
        if (s.MissingServerClasses is { Count: > 0 } missing)
            reasons.Add("Its manifest names server classes its DLLs lack (" + string.Join(", ", missing) + "); the server would load it as Client only.");

        switch (s.Scan)
        {
            case null:
                reasons.Add("Not scanned yet.");
                break;
            case { Verdict: ServerVerdict.ServerSafe }:
                break;
            case { Verdict: ServerVerdict.Guarded } scan:
                reasons.Add("Guarded: it uses UI entry points the server guards handle (" + string.Join(", ", scan.GuardedCalls.Take(3)) + ").");
                break;
            case { Verdict: ServerVerdict.NeedsReview } scan:
                reasons.Add("Needs review: its code references " + string.Join(", ", scan.Blockers.Take(3)) + ", which a dedicated server lacks.");
                break;
            default:
                reasons.Add("Its code could not be scanned" + (s.Scan.Notes.Count > 0 ? ": " + s.Scan.Notes[0] : "") + ".");
                break;
        }

        if (!includeAuthority || reasons.Count > 0) return reasons;

        switch (s.Authority)
        {
            case null:
                reasons.Add("Its entry points were not classified (Coop's GameInterface.dll was not found).");
                break;
            case { NotAnalysable: true } a:
                reasons.Add("Its entry points could not be classified" + (a.Notes.Count > 0 ? ": " + a.Notes[0] : "") + ".");
                break;
            default:
                var needed = s.Authority.ActionNeeded.GroupBy(r => r.Verdict).Select(g => $"{g.Key} {g.Count()}").ToList();
                if (needed.Count > 0)
                    reasons.Add("Entry points that need Coop work: " + string.Join(", ", needed) + ". Open Authority… for the list.");
                break;
        }
        return reasons;
    }
}
