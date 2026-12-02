using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace ModderLords.CompatSync;

/// <summary>
/// Settings presets a mod offers its host: a public static class named <c>HostPresets</c> in a community module's
/// assembly, with <c>public static string[] Names { get; }</c> and <c>public static string Apply(string name)</c>
/// (Retinues 2.0's <c>Retinues.Settings.HostPresets</c>). The mod applies and saves the preset itself; the host's
/// Host tab lists the names and asks for one through the live directory. Found by reflection, never referenced.
/// </summary>
public static class HostPresets
{
    public const string TypeName = "HostPresets";

    private sealed class Entry
    {
        public string Id = "";
        public string DisplayName = "";
        public PropertyInfo Names = null!;
        public MethodInfo Apply = null!;
    }

    private static readonly Dictionary<string, Entry> Entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private static readonly HashSet<string> SeenAssemblies = new HashSet<string>(StringComparer.Ordinal);

    public static bool Any => Entries.Count > 0;

    /// <summary>Looks at assemblies not seen before (cheap once every assembly has been seen).</summary>
    public static void Refresh()
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            string name;
            try { if (a.IsDynamic) continue; name = a.GetName().Name ?? ""; } catch { continue; }
            if (!SeenAssemblies.Add(a.FullName ?? name)) continue;
            var moduleId = StaticSettingsSource.ModuleIdOf(a);
            if (moduleId == null) continue;
            try { Scan(a, name, moduleId); }
            catch (Exception ex) { Log.Warn($"host presets: scan of {name} failed: {ex.GetBaseException().Message}"); }
        }
    }

    private static void Scan(Assembly a, string asmName, string moduleId)
    {
        Type?[] types;
        try { types = a.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types; }
        foreach (var t in types)
        {
            if (t == null || t.Name != TypeName || !t.IsClass || !t.IsPublic || !(t.IsAbstract && t.IsSealed)) continue;
            var names = t.GetProperty("Names", BindingFlags.Public | BindingFlags.Static);
            var apply = t.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (names?.PropertyType != typeof(string[]) || names.GetGetMethod() == null || apply?.ReturnType != typeof(string)) continue;
            var id = asmName + ":" + t.FullName;
            Entries[id] = new Entry { Id = id, DisplayName = moduleId, Names = names, Apply = apply };
            Log.Info($"host presets: {moduleId} offers {string.Join(", ", NamesOf(Entries[id]))}");
        }
    }

    private static string[] NamesOf(Entry e)
    {
        try { return (string[]?)e.Names.GetValue(null, null) ?? Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>For settings.json: [{Id, DisplayName, Names[]}].</summary>
    public static List<object?> Describe() =>
        Entries.Values.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(e => (object?)new Dictionary<string, object?>
            {
                ["Id"] = e.Id,
                ["DisplayName"] = e.DisplayName,
                ["Names"] = NamesOf(e).Cast<object?>().ToList(),
            })
            .ToList();

    /// <summary>Applies a preset on the game's main thread; returns whether it ran and the mod's one-line result.</summary>
    public static bool Apply(string id, string name, out string report)
    {
        if (!Entries.TryGetValue(id ?? "", out var e)) { report = "no presets '" + id + "' on this side"; return false; }
        if (!NamesOf(e).Contains(name ?? "", StringComparer.OrdinalIgnoreCase)) { report = $"{e.DisplayName} has no preset '{name}'"; return false; }
        try
        {
            report = (string?)e.Apply.Invoke(null, new object?[] { name }) ?? "applied";
            return true;
        }
        catch (Exception ex)
        {
            report = $"{e.DisplayName}: applying '{name}' failed: {ex.GetBaseException().Message}";
            return false;
        }
    }
}
