using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using TaleWorlds.Library;

namespace ModderLords.CompatSync;

/// <summary>
/// Client only. Coop refuses a join over the mods with an on-screen message and a pop-up ("Module validation failed!
/// Reason: ...") and writes the reason to no log the player's ModderLords can read. When the reason names a module
/// ModderLords installs (this one or a bundled co-op compat module), this leaves a note for ModderLords:
/// ModLogs\ModderLords.update-request-client.json, with this game's pid and each module's server and client version.
/// ModderLords, which started this game, then updates and restarts it (ClientUpdateRequest on its side). Listening
/// costs nothing: two public events of the game's own InformationManager, no patch.
/// </summary>
public static class JoinRefusalNotice
{
    /// <summary>Kept in step with JoinRefusalWatch.LauncherModules in ModderLords.Core.</summary>
    private static readonly string[] OwnModules = { "ModderLords.Compat", "BellumCivile.CoopCompat", "BetterEconomy.CoopCompat" };

    private static readonly Regex WrongVersion = new Regex(
        @"\((?<id>[^()]{1,200})\) detected\. Server uses '(?<s>[^']{0,80})', client uses '(?<c>[^']{0,80})'", RegexOptions.Compiled);
    private static readonly Regex Required = new Regex(
        @"\((?<id>[^()]{1,200})\) with version '(?<s>[^']{0,80})' is required", RegexOptions.Compiled);

    private static bool _armed;
    private static string? _lastWritten;

    public static void Arm()
    {
        if (_armed || Directory.GetCurrentDirectory().EndsWith("Win64_Shipping_Server", StringComparison.OrdinalIgnoreCase)) return;
        _armed = true;
        InformationManager.DisplayMessageInternal += m => Safe(m?.Information);
        InformationManager.OnShowInquiry += (d, _, _) => Safe(d?.TitleText + "\n" + d?.Text);
    }

    private static void Safe(string? text)
    {
        try { Check(text); }
        catch (Exception ex) { Log.Warn("join refusal note failed: " + ex.GetBaseException().Message); }
    }

    /// <summary>The (id, server, client) entries for our own modules in a refusal text; empty for anything else.</summary>
    public static List<(string Id, string Server, string? Client)> Parse(string? text)
    {
        var found = new List<(string, string, string?)>();
        if (text is null || text.IndexOf("Module validation failed", StringComparison.OrdinalIgnoreCase) < 0) return found;
        foreach (Match m in WrongVersion.Matches(text)) Add(found, m.Groups["id"].Value, m.Groups["s"].Value, m.Groups["c"].Value);
        foreach (Match m in Required.Matches(text)) Add(found, m.Groups["id"].Value, m.Groups["s"].Value, null);
        return found;
    }

    private static void Add(List<(string, string, string?)> found, string id, string server, string? client)
    {
        foreach (var own in OwnModules)
            if (own.Equals(id, StringComparison.OrdinalIgnoreCase) && !found.Exists(f => f.Item1.Equals(own, StringComparison.OrdinalIgnoreCase)))
                found.Add((own, server, client));
    }

    private static void Check(string? text)
    {
        var found = Parse(text);
        if (found.Count == 0) return;
        var json = new StringBuilder();
        json.Append("{\"pid\":").Append(System.Diagnostics.Process.GetCurrentProcess().Id).Append(",\"modules\":[");
        for (var i = 0; i < found.Count; i++)
        {
            if (i > 0) json.Append(',');
            json.Append("{\"id\":").Append(Str(found[i].Id)).Append(",\"server\":").Append(Str(found[i].Server))
                .Append(",\"client\":").Append(found[i].Client is null ? "null" : Str(found[i].Client!)).Append('}');
        }
        json.Append("]}");
        var body = json.ToString();
        if (body == _lastWritten) return;   // the message and the pop-up carry the same reason
        _lastWritten = body;
        if (Log.SideFilePath("ModderLords.update-request-", ".json") is not { } path) return;
        File.WriteAllText(path, body);
        Log.Info("join refused over ModderLords' own module(s); asked ModderLords to update: " + body);
    }

    private static string Str(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
