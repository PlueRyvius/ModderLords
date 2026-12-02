using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ModderLords.CompatSync;

namespace ModderLords.Testing;

/// <summary>
/// The host's live channel (<see cref="LiveSettings"/>): the directory the launcher names in MODDERLORDS_LIVE_DIR when
/// the profile syncs mod settings. The App's Host tab reads <c>settings.json</c> there and drops <c>apply-*.json</c>
/// requests; these steps do the same, so a suite checks what the Host tab's buttons do on the server.
/// </summary>
internal static class LiveSteps
{
    private static readonly TimeSpan Ack = TimeSpan.FromSeconds(20);

    internal static void Register()
    {
        InGameTests.Register("live.preset", StepSide.Server, Preset);
    }

    /// <summary>
    /// Server: applies a mod's settings preset as the Host tab's preset button does. Waits for <c>settings.json</c> to
    /// list the presets of the mod <c>mod</c> (its module id, the list's DisplayName), checks <c>name</c> is among them,
    /// writes the request and waits for the module's ack. Reports <c>names</c> (the presets listed), <c>ok</c> and the
    /// mod's own one-line result as <c>value</c>. With <c>expectOk</c> "false" a refused request passes.
    /// </summary>
    private static IEnumerable<StepWait?> Preset(StepContext ctx)
    {
        var dir = LiveSettings.Dir ?? throw new StepFailedException("no live settings directory (does the profile sync mod settings?)");
        var mod = ctx.Arg("mod");
        var name = ctx.Arg("name");
        var settingsFile = Path.Combine(dir, LiveSettings.SettingsFileName);
        Dictionary<string, object?>? entry = null;
        string? problem = null;
        yield return ctx.Until(() => (entry = FindPresets(settingsFile, mod, out problem)) != null,
            $"{LiveSettings.SettingsFileName} to list {mod}'s presets ({problem})", TimeSpan.FromSeconds(30));
        var id = MiniJson.GetString(entry!, "Id") ?? "";
        var names = (MiniJson.GetArray(entry!, "Names") ?? new List<object?>()).Select(n => n as string ?? "").ToList();
        ctx.Log($"{mod}'s presets ({id}): {string.Join(", ", names)}");
        ctx.Report("names", string.Join(",", names));
        ctx.Assert(names.Contains(name, StringComparer.OrdinalIgnoreCase), $"{mod} lists no preset '{name}' (it lists {string.Join(", ", names)})");

        var token = "harness-" + Guid.NewGuid().ToString("N");
        var request = new Dictionary<string, object?>
        {
            ["SettingsId"] = id,
            ["Values"] = new Dictionary<string, object?>(),
            ["Preset"] = new Dictionary<string, object?> { ["Id"] = id, ["Name"] = name },
        };
        var requestFile = Path.Combine(dir, LiveSettings.RequestPrefix + token + ".json");
        File.WriteAllText(requestFile + ".tmp", MiniJson.Serialize(request));
        File.Move(requestFile + ".tmp", requestFile);
        var ackFile = Path.Combine(dir, LiveSettings.AckPrefix + token + ".json");
        yield return ctx.Until(() => File.Exists(ackFile), $"the module's ack for the {name} preset", Ack);
        var ack = MiniJson.ParseObject(File.ReadAllText(ackFile));
        try { File.Delete(ackFile); } catch { }
        var ok = MiniJson.GetString(ack, "Ok") == "true";
        var report = MiniJson.GetString(ack, "Report") ?? "";
        ctx.Log($"ack: ok {ok}, report '{report}'");
        ctx.Report("ok", ok ? "true" : "false");
        ctx.Report("value", report);
        var expectOk = ctx.Arg("expectOk", "true") == "true";
        ctx.Assert(ok == expectOk, ok ? $"the {name} preset was applied, expected a refusal: {report}" : $"the {name} preset was refused: {report}");
    }

    private static Dictionary<string, object?>? FindPresets(string settingsFile, string mod, out string problem)
    {
        if (!File.Exists(settingsFile)) { problem = "no file yet"; return null; }
        try
        {
            var doc = MiniJson.ParseObject(File.ReadAllText(settingsFile));
            var presets = MiniJson.GetArray(doc, "Presets");
            if (presets == null) { problem = "no Presets in it"; return null; }
            var found = presets.OfType<Dictionary<string, object?>>()
                .FirstOrDefault(p => string.Equals(MiniJson.GetString(p, "DisplayName"), mod, StringComparison.OrdinalIgnoreCase));
            problem = found == null ? "Presets lists " + string.Join(", ", presets.OfType<Dictionary<string, object?>>().Select(p => MiniJson.GetString(p, "DisplayName"))) : "";
            return found;
        }
        catch (Exception ex)
        {
            // Written atomically, but a read can still meet a replace in progress.
            problem = ex.GetBaseException().Message;
            return null;
        }
    }
}
