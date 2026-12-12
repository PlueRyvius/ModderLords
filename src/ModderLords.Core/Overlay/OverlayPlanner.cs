using ModderLords.Core.Compat;
using ModderLords.Core.Modules;

namespace ModderLords.Core.Overlay;

/// <summary>One community module the user wants on the server, with the source folder chosen for it.</summary>
public sealed record ModSelection(DiscoveredModule Module, ServerRole Role);

public enum OverlayKind
{
    /// <summary>engine\Modules\Id -> mod folder directly (mod already ships a server bin and needs no manifest changes).</summary>
    DirectJunction,
    /// <summary>engine\Modules\Id -> shadow folder (rewritten SubModule.xml + junctions into the mod folder).</summary>
    Shadow,
}

public sealed record OverlayEntry(
    ModSelection Selection,
    OverlayKind Kind,
    string EngineModulePath,
    string? ShadowPath,
    string BinTarget,
    IReadOnlyList<string> Notes,
    string? HeadlessAssetPath = null,
    string? HeadlessMapPath = null,
    // Top-level folders of the mod the shadow leaves out, as they are named on disk. Null or empty = none.
    IReadOnlyList<string>? ExcludedFolders = null);

public sealed record OverlayPlan(string OverlayRoot, string EngineModulesRoot, IReadOnlyList<OverlayEntry> Entries);

/// <summary>
/// Decides, per selected mod, how the engine gets to see it. Reads directory listings, plus - only for a Run mod that
/// declares itself client-only - the IL metadata of its own submodule DLLs, to say whether overriding that declaration
/// is likely to survive - and the names of each mod's top-level folders (to find folders to leave out on the
/// server, and unpacked editor Assets). Tests inject <paramref name="scan"/> and <paramref name="topLevelFolders"/> to keep the planner off disk
/// entirely.
/// </summary>
public static class OverlayPlanner
{
    public static OverlayPlan Plan(string overlayRoot, string engineModulesRoot, IEnumerable<ModSelection> selections,
        Func<DiscoveredModule, ScanResult>? scan = null, Func<string, CompatRecord?>? record = null,
        IReadOnlyDictionary<string, string>? headlessAssetPaths = null,
        IReadOnlyDictionary<string, string>? headlessMapPaths = null,
        Func<DiscoveredModule, HashSet<string>>? typeNames = null,
        Func<string, IReadOnlyList<string>?>? profileExcludedFolders = null,
        Func<DiscoveredModule, IEnumerable<string>>? topLevelFolders = null)
    {
        scan ??= AssemblyScan.Scan;
        record ??= CompatDb.Current.Find;
        typeNames ??= AssemblyScan.ModuleTypeNames;
        topLevelFolders ??= TopLevelFolders;
        var entries = new List<OverlayEntry>();
        foreach (var original in selections)
        {
            var mod = original.Module;
            var notes = new List<string>();

            // The role is settled HERE, before anything reads it. A downgrade decided further down would be silently
            // wrong: manifestNeedsRewrite and kind below are both derived from the role, so a role that changed after
            // them would build an overlay for the role we had just rejected.
            var sel = ResolveRole(original, scan, record, typeNames, notes);

            var enginePath = Path.Combine(engineModulesRoot, mod.Id);

            var binTarget = mod.HasServerBin ? mod.ServerBin : mod.ClientBin;
            if (!mod.HasServerBin && mod.HasClientBin) notes.Add("no Win64_Shipping_Server bin; exposing Win64_Shipping_Client as the server bin");
            if (!mod.HasServerBin && !mod.HasClientBin) notes.Add("no managed bin at all (data-only module)");

            bool manifestNeedsRewrite = sel.Role switch
            {
                ServerRole.Run => mod.HasHeadlessExclusions,
                ServerRole.DependencyOnly => mod.HasCode,
                _ => false,
            };
            if (sel.Role == ServerRole.DependencyOnly) notes.Add($"dependency-only {RoleLabels.OnModsTab(ServerRole.DependencyOnly)}: kept in the module list for the handshake, no code loaded");

            string? headlessAssetPath = null;
            string? headlessMapPath = null;
            headlessAssetPaths?.TryGetValue(mod.Id, out headlessAssetPath);
            headlessMapPaths?.TryGetValue(mod.Id, out headlessMapPath);
            if (headlessAssetPath is not null) notes.Add("server simulation assets prepared in the private launch overlay");
            if (headlessMapPath is not null) notes.Add("server map projection prepared in the private launch overlay");
            var (requested, auto) = RequestedExclusions(mod, profileExcludedFolders?.Invoke(mod.Id), record(mod.Id), topLevelFolders);
            var excluded = ResolveExcludedFolders(mod, requested, headlessMapPath is not null, topLevelFolders, notes, auto);

            // A direct junction is the whole mod folder or nothing, so leaving a folder out forces a shadow - but only
            // when there is something to leave out. A name that matches no folder must not cost the mod its direct
            // junction: a record that lists RuntimeDataCache would otherwise shadow every copy that never had one.
            // The same goes for unpacked editor Assets: the server crashes on them, and only a shadow leaves them out
            // (ServerFolderExclusions.NeverShownToServer). AssetPackages alone does not force a shadow: packed mods
            // have always been junctioned whole, and the server copes with a client pack it is shown that way.
            var editorAssets = EditorAssetFolders(mod, topLevelFolders, excluded);
            if (editorAssets.Count > 0) notes.Add(LeftOutNote + string.Join(", ", editorAssets) + " (unpacked editor assets)");

            var kind = (!manifestNeedsRewrite && headlessAssetPath is null && headlessMapPath is null && excluded.Count == 0 &&
                        editorAssets.Count == 0 && (mod.HasServerBin || !mod.HasClientBin)) ? OverlayKind.DirectJunction : OverlayKind.Shadow;
            var shadow = kind == OverlayKind.Shadow ? Path.Combine(overlayRoot, mod.Id) : null;
            entries.Add(new OverlayEntry(sel, kind, enginePath, shadow, binTarget, notes, headlessAssetPath, headlessMapPath, excluded));
        }
        return new OverlayPlan(overlayRoot, engineModulesRoot, entries);
    }

    /// <summary>
    /// The mod's unpacked editor asset folders (Assets, and the AssetSources and RuntimeDataCache beside it) that the
    /// server's shadow will leave out whatever the lists say, named as they are on disk. Empty when the mod has no
    /// Assets folder or its folders cannot be read. Names already in <paramref name="excluded"/> are not repeated.
    /// </summary>
    private static IReadOnlyList<string> EditorAssetFolders(DiscoveredModule mod,
        Func<DiscoveredModule, IEnumerable<string>> topLevelFolders, IReadOnlyList<string> excluded)
    {
        List<string> onDisk;
        try { onDisk = topLevelFolders(mod).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        return onDisk.Where(n => !n.Equals("AssetPackages", StringComparison.OrdinalIgnoreCase)
                                 && ServerFolderExclusions.NeverShownToServer(n, onDisk) is not null
                                 && !excluded.Contains(n, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>Starts the note that says which folders the server is not shown. The launch log repeats notes that begin with it.</summary>
    public const string LeftOutNote = "left out on the server: ";

    /// <summary>Starts the note for names that were asked for and matched nothing, so a typing mistake is not silent.</summary>
    public const string NotLeftOutNote = "not left out on the server (this mod has no such folder): ";

    /// <summary>
    /// The list of folders to leave out, and whether it is the automatic one. The profile's own list wins (an empty one
    /// included), then the compat record's; only a data-only mod with neither gets
    /// <see cref="ServerFolderExclusions.AutoForDataOnly"/>. A record with an empty list is still a record: somebody
    /// tested the mod and the automatic list does not second-guess them.
    /// </summary>
    public static (IReadOnlyList<string>? Requested, bool Auto) RequestedExclusions(DiscoveredModule mod,
        IReadOnlyList<string>? profile, CompatRecord? record, Func<DiscoveredModule, IEnumerable<string>>? topLevelFolders = null)
    {
        if (profile is not null) return (profile, false);
        if (record is not null) return (record.ServerExcludedFolders, false);
        if (mod.HasCode) return (null, false);
        try
        {
            var auto = ServerFolderExclusions.AutoForDataOnly((topLevelFolders ?? TopLevelFolders)(mod));
            return auto.Count > 0 ? (auto, true) : (null, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (null, false); }
    }

    /// <summary>Ends the left-out note when the list is the automatic one, so the launch log says where it came from.</summary>
    public const string AutoNote = " (automatic: a data-only mod's render-only folders; choose Server + Client in Folders: server and client… to keep one)";

    /// <summary>
    /// The folders of this mod that will really be left out, named as they are on disk, plus notes for everything
    /// that was asked for and will not be. <paramref name="requested"/> is already the effective list: the profile's
    /// when it has one (an empty one included), otherwise the compat record's.
    /// </summary>
    private static IReadOnlyList<string> ResolveExcludedFolders(DiscoveredModule mod, IReadOnlyList<string>? requested,
        bool hasHeadlessMap, Func<DiscoveredModule, IEnumerable<string>> topLevelFolders, List<string> notes, bool auto = false)
    {
        if (requested is null || requested.Count == 0) return [];
        var (valid, rejected) = ServerFolderExclusions.Split(requested);
        if (rejected.Count > 0)
            notes.Add("WARNING: ignored " + string.Join(", ", rejected.Select(r => $"\"{r}\" ({ServerFolderExclusions.Problem(r)})"))
                      + " in the folders to leave out on the server. Only the name of a folder directly inside the mod can be left out.");
        if (valid.Count == 0) return [];

        List<string> onDisk;
        try { onDisk = topLevelFolders(mod).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { onDisk = []; }

        var excluded = new List<string>();
        var absent = new List<string>();
        foreach (var name in valid)
        {
            // The prepared headless map is built from this mod's own SceneObj, so the two requests contradict each
            // other. The map wins: without it a map mod's server has no map at all.
            if (hasHeadlessMap && name.Equals("SceneObj", StringComparison.OrdinalIgnoreCase))
            {
                notes.Add("WARNING: SceneObj cannot be left out on the server for this mod; the prepared server map is built from it.");
                continue;
            }
            var actual = onDisk.FirstOrDefault(d => d.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (actual is null) absent.Add(name); else excluded.Add(actual);
        }
        if (excluded.Count > 0) notes.Add(LeftOutNote + string.Join(", ", excluded) + (auto ? AutoNote : ""));
        if (absent.Count > 0) notes.Add(NotLeftOutNote + string.Join(", ", absent));
        return excluded;
    }

    /// <summary>Names of the folders directly inside the mod.</summary>
    private static IEnumerable<string> TopLevelFolders(DiscoveredModule mod) =>
        Directory.Exists(mod.FolderPath)
            ? Directory.EnumerateDirectories(mod.FolderPath).Select(d => Path.GetFileName(d)!).ToList()
            : [];

    /// <summary>
    /// The role this mod will actually launch under, plus any notes explaining a change. Extracted so the decision is
    /// made once, up front, and every later use reads a single value.
    /// </summary>
    private static ModSelection ResolveRole(ModSelection sel, Func<DiscoveredModule, ScanResult> scan,
        Func<string, CompatRecord?> record, Func<DiscoveredModule, HashSet<string>> typeNames, List<string> notes)
    {
        var mod = sel.Module;
        if (sel.Role != ServerRole.Run) return sel;

        // A curated record that says Run is a tested result and outranks every static guess below, so when we have
        // one there is nothing to scan for. Scanned once and shared: the desktop check and the view-assembly check
        // both want the same result.
        var vouched = VouchedForRunning(record, mod.Id);
        var scanned = vouched ? null : SafeScan(scan, mod);

        if (mod.HasHeadlessExclusions)
        {
            // The hard failure first. The submodule that survives a Run rewrite names a class, and when that class is
            // not in the mod's DLLs the engine dies on a missing SubModuleClassType - a native access violation with
            // no managed exception to read (FamilyAppearanceEditor, 2026-09-19).
            //
            // The fallback is DependencyOnly and NOT AsShipped. AsShipped leaves DedicatedServerType=custom in place,
            // so the engine loads that same missing class and dies exactly as before; it only looks safer.
            // DependencyOnly drops the submodules while keeping id and version for Coop's handshake, which is what
            // was observed to actually reach SERVING. Do not "simplify" this to AsShipped.
            var missing = MissingServerSubmoduleClasses(mod, typeNames);
            if (missing.Count > 0)
            {
                notes.Add("WARNING: its manifest names server submodule class(es) " + string.Join(", ", missing)
                          + $" which are not in this mod's DLLs; {RoleLabels.InLog(ServerRole.Run)} would crash the server on load. "
                          + $"Falling back to {RoleLabels.InLog(ServerRole.DependencyOnly)}: data and load-order entry kept, code not loaded.");
                return sel with { Role = ServerRole.DependencyOnly };
            }
        }

        // Desktop frameworks, deliberately NOT gated on HasHeadlessExclusions. A WinForms or WPF reference kills the
        // server whether or not the mod bothered to tag itself client-only, because the assembly is absent from the
        // server's runtime rather than merely unsafe to touch - so the method holding the call site cannot even be
        // compiled headless. Gating this on the manifest would miss every mod that forgot the tag.
        //
        // This downgrades rather than warns, for the same reason the missing-class check above does: the failure is
        // not a risk, it is a certainty, and the two cases deserve the same answer. Warning alone was tried and does
        // not work - on 2026-09-19 DismembermentPlus was warned about on line 3 of a 2,687-line log and then killed
        // the server anyway, 2,684 lines later. A guard nobody reads in time is not a guard.
        //
        // The certainty is per method, though, not per DLL: a missing assembly only fails the method that names it,
        // when that method is compiled. So the downgrade is for references the load path is sure to reach (see
        // DesktopSiteScan). One that sits only in a method body the server never enters is left to Run with a named
        // warning - RBM 4.5.2 keeps WinForms in its Custom Battle preset dialogs, and dropping it for that removed all
        // of its code from the server, settings included.
        var desktop = scanned?.DesktopAssemblies ?? [];
        var sites = scanned?.DesktopSites;
        if (desktop.Count > 0 && sites is { LoadSites.Count: 0 })
        {
            notes.Add("WARNING: its code references " + string.Join(", ", desktop)
                      + ", which the dedicated server's runtime does not ship, but only inside "
                      + string.Join(", ", sites.DeferredSites.Take(4)) + (sites.DeferredSites.Count > 4 ? ", ..." : "")
                      + " - code the server does not run while loading. Running it. If one of those methods is ever "
                      + "reached headless the server stops on the spot with no exception logged; set it to "
                      + RoleLabels.InLog(ServerRole.DependencyOnly) + " if that happens.");
        }
        else if (desktop.Count > 0)
        {
            notes.Add("WARNING: its code references " + string.Join(", ", desktop)
                      + ", which the dedicated server's runtime does not ship"
                      + (sites is { LoadSites.Count: > 0 } ? " (in " + string.Join(", ", sites.LoadSites.Take(3)) + (sites.LoadSites.Count > 3 ? ", ..." : "") + ")" : "")
                      + $" - {RoleLabels.InLog(ServerRole.Run)} would crash the server on load, "
                      + $"not only if the feature is used. Falling back to {RoleLabels.InLog(ServerRole.DependencyOnly)}: data and load-order entry "
                      + $"kept, code not loaded. Set it to {RoleLabels.InLog(ServerRole.AsShipped)} instead if you want the engine to decide.");
            return sel with { Role = ServerRole.DependencyOnly };
        }

        if (!mod.HasHeadlessExclusions) return sel;

        notes.Add("manifest tags mark it client-only; stripping them so the server loads it");
        // The mod said "not on a dedicated server" and Run overrides that. When its own code reaches for the
        // render stack there is nothing to override safely: the engine loads the DLL, the view assemblies get
        // pulled into a headless process and it dies without an exception. Say so before the launch, not after.
        //
        // Plenty of mods reference the view assemblies from code paths a headless server never enters, and the
        // bundled guards cover the common entry points - ImprovedGarrisons is the worked example.
        if (scanned is { Verdict: ServerVerdict.NeedsReview })
        {
            // Can be empty when the only finding was a desktop framework, which already has its own line above.
            var blockers = scanned.UiAssemblies.Concat(scanned.StoryModeAssemblies).Take(4).ToList();
            if (blockers.Count > 0)
            {
                notes.Add("WARNING: it declares itself client-only and its code references "
                          + string.Join(", ", blockers) + (scanned.UiAssemblies.Count + scanned.StoryModeAssemblies.Count > blockers.Count ? ", ..." : "")
                          + $" - {RoleLabels.InLog(ServerRole.Run)} may crash the server. Consider {RoleLabels.InLog(ServerRole.DependencyOnly)}, which keeps its data and load-order entry without loading its code.");
                foreach (var n in scanned.Notes) notes.Add("  " + n);
            }
        }
        return sel;
    }

    /// <summary>
    /// Server submodule classes the manifest promises but the DLLs do not define.
    ///
    /// Mirrors the "which submodule survives Run" rule in <see cref="ManifestRewriter"/> - deliberately, because the
    /// two read different representations (raw XML there, BUTR's parsed model here) and making one depend on the
    /// other would drag DiscoveredModule into what is otherwise a pure XML transform. Change the rule in one, change
    /// it in the other.
    /// </summary>
    public static IReadOnlyList<string> MissingServerSubmoduleClasses(DiscoveredModule mod, Func<DiscoveredModule, HashSet<string>> typeNames)
    {
        var subs = mod.Info.SubModules;
        var hasServerVariant = subs.Any(s => DedicatedServerType(s) is { } v && !IsNone(v));

        // Only a mod that actually split itself is at risk. With no server variant, Run strips tags and keeps the one
        // submodule the mod has always used on clients - nothing new to verify, and nothing to gain by opening DLLs.
        if (!hasServerVariant) return [];

        var surviving = subs
            .Where(s => DedicatedServerType(s) is not { } v || !IsNone(v))
            .Select(s => s.SubModuleClassType)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (surviving.Count == 0) return [];

        HashSet<string> defined;
        try { defined = typeNames(mod); }
        catch { return []; }               // unreadable DLLs: this is a guard, not a gate - never block a launch on it
        if (defined.Count == 0) return [];  // nothing readable to prove absence against, so prove nothing

        return surviving.Where(t => !defined.Contains(t)).ToList();

        static string? DedicatedServerType(Bannerlord.ModuleManager.SubModuleInfoExtended s) =>
            s.Tags.TryGetValue("DedicatedServerType", out var v) ? v.FirstOrDefault() : null;

        static bool IsNone(string v) => v.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when the compat database has seen this mod run on the server, which beats any static guess.</summary>
    private static bool VouchedForRunning(Func<string, CompatRecord?> record, string id)
    {
        var r = record(id);
        return r is { DefaultRole: ServerRole.Run } && r.Verdict is CompatVerdict.Works or CompatVerdict.NeedsRecipe;
    }

    /// <summary>A scan is a diagnostic; a mod with an unreadable DLL must still be able to launch.</summary>
    private static ScanResult? SafeScan(Func<DiscoveredModule, ScanResult> scan, DiscoveredModule mod)
    {
        try { return scan(mod); }
        catch { return null; }
    }
}
