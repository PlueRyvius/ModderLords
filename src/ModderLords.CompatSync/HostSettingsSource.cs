using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace ModderLords.CompatSync;

/// <summary>
/// Settings a mod offers its host through a public static class named <c>HostSettings</c> in a community module's
/// assembly (Retinues 2.0's <c>Retinues.Settings.HostSettings</c>), for mods whose settings are neither MCM nor plain
/// settable properties:
/// <list type="bullet">
/// <item><c>public static string[] Keys { get; }</c></item>
/// <item><c>public static string[] Describe(string key)</c>: section, name, description, kind ("bool", "int", "float",
/// "choice", "text"), min, max, choices ('|'-separated) and "restart" when a restart is needed.</item>
/// <item><c>public static string Get(string key)</c> and <c>public static string Set(string key, string value)</c>
/// (null when set, else the reason), values as invariant-culture text.</item>
/// </list>
/// The mod saves its own settings and sends them to its players itself, so these objects are shown and edited on the
/// host's Mod settings tab but never sent to players by Settings sync. Found by reflection, never referenced.
/// SettingsId = "hostsettings:&lt;AssemblyName&gt;:&lt;Type.FullName&gt;".
/// </summary>
public sealed class HostSettingsSource : ISettingsSource
{
    public const string Prefix = "hostsettings:";
    public const string TypeName = "HostSettings";

    private sealed class Entry
    {
        public string Id = "";
        public string ModuleId = "";
        public PropertyInfo Keys = null!;
        public MethodInfo Describe = null!;
        public MethodInfo Get = null!;
        public MethodInfo Set = null!;
    }

    private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private readonly HashSet<string> _seenAssemblies = new HashSet<string>(StringComparer.Ordinal);

    public string Name => "HostSettings";
    public bool Present => _entries.Count > 0;
    public bool Owns(string settingsId) => _entries.ContainsKey(settingsId);

    /// <summary>The module an object belongs to, or null when this source does not own it.</summary>
    public string? ModuleIdFor(string settingsId) => _entries.TryGetValue(settingsId, out var e) ? e.ModuleId : null;

    public void Refresh()
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            string name;
            try { if (a.IsDynamic) continue; name = a.GetName().Name ?? ""; } catch { continue; }
            if (!_seenAssemblies.Add(a.FullName ?? name)) continue;
            var moduleId = StaticSettingsSource.ModuleIdOf(a);
            if (moduleId == null) continue;
            try { Scan(a, name, moduleId); }
            catch (Exception ex) { Log.Warn($"host settings: scan of {name} failed: {ex.GetBaseException().Message}"); }
        }
    }

    private void Scan(Assembly a, string asmName, string moduleId)
    {
        Type?[] types;
        try { types = a.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types; }
        const BindingFlags S = BindingFlags.Public | BindingFlags.Static;
        var one = new[] { typeof(string) };
        var two = new[] { typeof(string), typeof(string) };
        foreach (var t in types)
        {
            if (t == null || t.Name != TypeName || !t.IsClass || !t.IsPublic || !(t.IsAbstract && t.IsSealed)) continue;
            var keys = t.GetProperty("Keys", S);
            var describe = t.GetMethod("Describe", S, null, one, null);
            var get = t.GetMethod("Get", S, null, one, null);
            var set = t.GetMethod("Set", S, null, two, null);
            if (keys?.PropertyType != typeof(string[]) || keys.GetGetMethod() == null
                || describe?.ReturnType != typeof(string[]) || get?.ReturnType != typeof(string) || set?.ReturnType != typeof(string))
                continue;
            var id = Prefix + asmName + ":" + t.FullName;
            _entries[id] = new Entry { Id = id, ModuleId = moduleId, Keys = keys, Describe = describe, Get = get, Set = set };
            Log.Info($"host settings: {moduleId} offers {KeysOf(_entries[id]).Length} setting(s)");
        }
    }

    private static string[] KeysOf(Entry e)
    {
        try { return (string[]?)e.Keys.GetValue(null, null) ?? Array.Empty<string>(); }
        catch { return Array.Empty<string>(); }
    }

    private static string? GetValue(Entry e, string key)
    {
        try { return (string?)e.Get.Invoke(null, new object?[] { key }); }
        catch { return null; }
    }

    public List<SettingsSnapshot> Capture()
    {
        var result = new List<SettingsSnapshot>();
        foreach (var e in _entries.Values)
        {
            var lines = new List<string>();
            foreach (var key in KeysOf(e))
            {
                var v = GetValue(e, key);
                if (v != null) lines.Add(key + "\t" + v.Replace("\n", " "));
            }
            result.Add(new SettingsSnapshot { SettingsId = e.Id, Payload = string.Join("\n", lines) });
        }
        return result;
    }

    public int Apply(string settingsId, IDictionary<string, string> values, out string report)
    {
        if (!_entries.TryGetValue(settingsId, out var e)) { report = "settings '" + settingsId + "' not installed on this side"; return 0; }
        var known = new HashSet<string>(KeysOf(e), StringComparer.Ordinal);
        var changed = 0;
        var problems = new List<string>();
        foreach (var kv in values)
        {
            if (!known.Contains(kv.Key)) continue;
            var before = GetValue(e, kv.Key);
            if (string.Equals(before, kv.Value, StringComparison.Ordinal)) continue;
            string? reason;
            try { reason = (string?)e.Set.Invoke(null, new object?[] { kv.Key, kv.Value }); }
            catch (Exception ex) { reason = ex.GetBaseException().Message; }
            if (reason != null) { problems.Add(reason); continue; }
            if (!string.Equals(GetValue(e, kv.Key), before, StringComparison.Ordinal)) changed++;
        }
        report = changed + " changed" + (problems.Count > 0 ? "; " + string.Join("; ", problems) : "");
        return changed;
    }

    /// <summary>The mod saves its own settings when one is set.</summary>
    public string Save(string settingsId) => Owns(settingsId) ? "saved by the mod" : "not persisted: no such settings object";

    public List<object?> Describe()
    {
        var result = new List<object?>();
        foreach (var e in _entries.Values)
        {
            var groups = new List<object?>();
            var byName = new Dictionary<string, List<object?>>(StringComparer.Ordinal);
            foreach (var key in KeysOf(e))
            {
                string[]? d;
                try { d = (string[]?)e.Describe.Invoke(null, new object?[] { key }); }
                catch { d = null; }
                if (d == null || d.Length < 4) continue;
                string At(int i) => i < d.Length ? d[i] ?? "" : "";
                var kind = At(3) switch { "bool" => "bool", "int" => "int", "float" => "float", "choice" => "enum", _ => "string" };
                var p = new Dictionary<string, object?>
                {
                    ["Id"] = key,
                    ["DisplayName"] = string.IsNullOrEmpty(At(1)) ? key : At(1),
                    ["Hint"] = At(2),
                    ["Kind"] = kind,
                    ["Value"] = GetValue(e, key),
                    ["Editable"] = true,
                };
                if ((kind == "int" || kind == "float")
                    && double.TryParse(At(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var min)
                    && double.TryParse(At(5), NumberStyles.Float, CultureInfo.InvariantCulture, out var max)
                    && (min != 0 || max != 0))
                { p["Min"] = min; p["Max"] = max; }
                if (kind == "enum") p["Choices"] = At(6).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).Cast<object?>().ToList();
                if (At(7) == "restart") p["RequireRestart"] = true;
                var section = string.IsNullOrEmpty(At(0)) ? "General" : At(0);
                if (!byName.TryGetValue(section, out var props))
                {
                    byName[section] = props = new List<object?>();
                    groups.Add(new Dictionary<string, object?> { ["Name"] = section, ["Properties"] = props });
                }
                props.Add(p);
            }
            result.Add(new Dictionary<string, object?>
            {
                ["SettingsId"] = e.Id,
                ["DisplayName"] = e.ModuleId,
                ["Folder"] = e.ModuleId,
                ["Groups"] = groups,
            });
        }
        return result;
    }
}
