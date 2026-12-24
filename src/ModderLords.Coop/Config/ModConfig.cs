using System.Text;
using System.Text.Json;

using ModderLords.Core.Compat;
using ModderLords.Core.Config;
using ModderLords.Core.Export;
using ModderLords.Core.Launch;
using ModderLords.Core.Logs;
using ModderLords.Core.Modules;
using ModderLords.Core.Overlay;
using ModderLords.Core.Perf;
using ModderLords.Core.Profiles;
using ModderLords.Core.Support;
using ModderLords.Core.Saves;
using ModderLords.Coop.Compat;
using ModderLords.Coop.Config;
using ModderLords.Coop.Launch;
using ModderLords.Coop.Live;
using ModderLords.Coop.Saves;

namespace ModderLords.Coop.Config;

/// <summary>
/// CoopData\mod-config.json: gameplay settings owned by the Coop mod (difficulty, fast forward, cheats, ...).
/// Edited value-by-value in place so the mod's own comments survive; seeded from the package's
/// engine\Modules\Coop\mod-config.default.json when it does not exist yet.
/// </summary>
public static class ModConfig
{
    public sealed record Setting(string Path, JsonValueKind Kind, string RawValue)
    {
        public string Display => Kind == JsonValueKind.String ? JsonSerializer.Deserialize<string>(RawValue) ?? "" : RawValue;
    }

    /// <summary>Known enum-valued keys and their choices (from the shipped comments).</summary>
    public static readonly Dictionary<string, string[]> Choices = new(StringComparer.OrdinalIgnoreCase)
    {
        ["difficulty.playerReceivedDamage"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.playerTroopsReceivedDamage"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.combatAIDifficulty"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.recruitmentDifficulty"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.playerMapMovementSpeed"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.stealthAndDisguiseDifficulty"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.persuasionSuccessChance"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.clanMemberDeathChance"] = ["VeryEasy", "Easy", "Realistic"],
        ["difficulty.battleDeath"] = ["VeryEasy", "Easy", "Realistic"],
        ["modOptions.goldFoodInfluenceChangeInBattles"] = ["Disabled", "OneDayMax", "Enabled"],
        ["modOptions.lordDefectionRetries"] = ["Vanilla", "Disabled", "Reduced"],
    };

    public static string? TemplatePath(ServerPaths paths)
    {
        var p = Path.Combine(paths.StockModulesRoot, "Coop", "mod-config.default.json");
        if (File.Exists(p)) return p;
        p = Path.Combine(paths.DedicatedServerRoot, "server-data", "mod-config.json");
        return File.Exists(p) ? p : null;
    }

    /// <summary>
    /// The CoopData copy, made from the package's template when there is none. An existing copy is kept, and settings
    /// the template has and the copy lacks are added with the template's values (<see cref="AddMissing"/>).
    /// </summary>
    public static string EnsureExists(ServerPaths paths)
    {
        if (File.Exists(paths.ModConfigPath))
        {
            AddMissing(paths);
            return paths.ModConfigPath;
        }
        var template = TemplatePath(paths) ?? throw new FileNotFoundException("No mod-config template found in the server package.");
        Directory.CreateDirectory(paths.CoopDataDir);
        File.Copy(template, paths.ModConfigPath);
        return paths.ModConfigPath;
    }

    /// <summary>
    /// The CoopData copy is made once and kept across Coop updates, so a copy made by an older Coop lacks settings a
    /// newer package added, such as <c>modOptions.warSails</c> (Coop for v1.5.7). This adds each one the copy lacks with
    /// the template's value (Coop's default), leaving every value already there alone, with a backup first. Returns how
    /// many were added. A file that cannot be read or parsed is left as it is.
    /// </summary>
    public static int AddMissing(ServerPaths paths)
    {
        var template = TemplatePath(paths);
        if (template is null || !File.Exists(paths.ModConfigPath)) return 0;
        if (Path.GetFullPath(template).Equals(Path.GetFullPath(paths.ModConfigPath), StringComparison.OrdinalIgnoreCase)) return 0;
        try
        {
            var text = File.ReadAllText(paths.ModConfigPath);
            var have = CommentedJson.Leaves(text).Select(l => l.Path).ToHashSet(StringComparer.Ordinal);
            var added = new List<string>();
            foreach (var leaf in CommentedJson.Leaves(File.ReadAllText(template)))
            {
                if (have.Contains(leaf.Path)) continue;
                // A whole new section (Coop after 0.1.9: "advancedStart") is made first, so its settings can be seen and changed.
                if ((CommentedJson.AddScalar(text, leaf.Path, leaf.RawValue) ?? AddWithSection(text, leaf)) is not { } updated) continue;
                text = updated;
                added.Add($"{leaf.Path} = {leaf.RawValue}");
            }
            if (added.Count == 0) return 0;
            CommentedJson.Leaves(text); // still parses
            Write(paths, paths.ModConfigPath, text);
            DecisionRecord.Record("server.gameplaySettings.added", "changed",
                $"The server's gameplay settings were made by an older Coop and lacked {added.Count} setting(s) this Coop has; they were added with Coop's defaults and the old file backed up in config-backups.",
                added.Select((a, i) => ($"{i + 1:D2}", (object?)a)).Append(("template", template)).ToArray());
            return added.Count;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            DecisionRecord.Record("server.gameplaySettings.added", "failed",
                "The server's gameplay settings could not be checked against this Coop's: " + e.Message, ("file", paths.ModConfigPath));
            return 0;
        }
    }

    // The setting in a new top-level section of its own; null when the section is deeper or something else has its name.
    private static string? AddWithSection(string text, CommentedJson.Leaf leaf)
    {
        var parts = leaf.Path.Split('.');
        if (parts.Length != 2) return null;
        using (var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            if (doc.RootElement.TryGetProperty(parts[0], out _)) return null;
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return CommentedJson.AddScalar(text, parts[0], $"{{{newline}    {JsonSerializer.Serialize(parts[1])}: {leaf.RawValue}{newline}  }}");
    }

    private static void Write(ServerPaths paths, string file, string text)
    {
        var backupDir = Path.Combine(paths.DataDir, "config-backups", DateTime.Now.ToString("yyyyMMdd-HHmmssfff"));
        Directory.CreateDirectory(backupDir);
        File.Copy(file, Path.Combine(backupDir, "mod-config.json"), overwrite: true);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        File.Move(tmp, file, overwrite: true);
    }

    public static IReadOnlyList<Setting> Read(ServerPaths paths)
    {
        var text = File.ReadAllText(EnsureExists(paths));
        return CommentedJson.Leaves(text).Select(l => new Setting(l.Path, l.Kind, l.RawValue)).ToList();
    }

    /// <summary>Applies the given path -> raw JSON value changes in place, with a backup beside the server's config backups.</summary>
    public static int Apply(ServerPaths paths, IEnumerable<(string path, string rawValue)> changes)
    {
        var file = EnsureExists(paths);
        var text = File.ReadAllText(file);
        var n = 0;
        foreach (var (path, raw) in changes)
        {
            var updated = CommentedJson.SetScalar(text, path, raw);
            if (updated != text) { text = updated; n++; }
        }
        if (n == 0) return 0;
        Write(paths, file, text);
        return n;
    }

    /// <summary>Encodes a user-typed value for the leaf's kind.</summary>
    public static string Encode(JsonValueKind kind, string input)
    {
        input = input.Trim();
        return kind switch
        {
            JsonValueKind.True or JsonValueKind.False => bool.TryParse(input, out var b) ? (b ? "true" : "false") : throw new FormatException("expected true or false"),
            JsonValueKind.Number => double.TryParse(input, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? input : throw new FormatException("expected a number"),
            _ => JsonSerializer.Serialize(input),
        };
    }
}
