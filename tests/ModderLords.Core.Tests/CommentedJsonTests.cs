using System.Text.Json;
using ModderLords.Core.Config;
using ModderLords.Coop.Config;
using Xunit;

namespace ModderLords.Core.Tests;

public class CommentedJsonTests
{
    private const string Sample = """
        {
          // Campaign difficulty
          "difficulty": {
            "playerReceivedDamage": "VeryEasy", // VeryEasy: -75%
            "birthAndDeath": false,
          },
          /* options */
          "modOptions": {
            "battleSize": 1000,
            "looterPartySizeMultiplier": 1.0,
            "goldFoodInfluenceChangeInBattles": "OneDayMax", // "Disabled" | "Enabled"
            "note": "has } and : inside",
          }
        }
        """;

    [Fact]
    public void Leaves_lists_every_scalar_with_dotted_paths()
    {
        var leaves = CommentedJson.Leaves(Sample);
        Assert.Contains(leaves, l => l.Path == "difficulty.playerReceivedDamage" && l.Kind == JsonValueKind.String);
        Assert.Contains(leaves, l => l.Path == "modOptions.battleSize" && l.RawValue == "1000");
        Assert.Equal(6, leaves.Count);
    }

    [Fact]
    public void SetScalar_replaces_only_the_value_and_keeps_comments()
    {
        var t = CommentedJson.SetScalar(Sample, "difficulty.playerReceivedDamage", "\"Realistic\"");
        t = CommentedJson.SetScalar(t, "modOptions.battleSize", "500");
        t = CommentedJson.SetScalar(t, "difficulty.birthAndDeath", "true");
        Assert.Contains("\"playerReceivedDamage\": \"Realistic\", // VeryEasy: -75%", t);
        Assert.Contains("\"battleSize\": 500,", t);
        Assert.Contains("\"birthAndDeath\": true,", t);
        Assert.Contains("/* options */", t);
        Assert.Contains("has } and : inside", t);
        Assert.Equal(Sample.Length - "VeryEasy".Length + "Realistic".Length - 4 + 3 - "false".Length + "true".Length, t.Length);
        // Still valid JSON-with-comments
        var leaves = CommentedJson.Leaves(t);
        Assert.Equal("500", leaves.First(l => l.Path == "modOptions.battleSize").RawValue);
    }

    [Fact]
    public void SetScalar_is_not_fooled_by_braces_or_colons_inside_strings()
    {
        var t = CommentedJson.SetScalar(Sample, "modOptions.note", "\"x\"");
        Assert.Contains("\"note\": \"x\"", t);
        Assert.DoesNotContain("has } and : inside", t);
    }

    [Fact]
    public void Missing_path_throws()
    {
        Assert.Throws<KeyNotFoundException>(() => CommentedJson.SetScalar(Sample, "modOptions.nope", "1"));
    }

    [Fact]
    public void Encode_validates_by_kind()
    {
        Assert.Equal("true", ModConfig.Encode(JsonValueKind.False, "True"));
        Assert.Equal("0.5", ModConfig.Encode(JsonValueKind.Number, "0.5"));
        Assert.Equal("\"Easy\"", ModConfig.Encode(JsonValueKind.String, "Easy"));
        Assert.Throws<FormatException>(() => ModConfig.Encode(JsonValueKind.Number, "abc"));
    }

    [Fact]
    public void AddScalar_appends_to_the_parent_object_and_keeps_the_rest()
    {
        var updated = CommentedJson.AddScalar(Sample, "modOptions.warSails", "false")!;
        var leaves = CommentedJson.Leaves(updated);
        Assert.Contains(leaves, l => l.Path == "modOptions.warSails" && l.RawValue == "false");
        Assert.Contains(leaves, l => l.Path == "modOptions.note");
        Assert.Contains("    \"warSails\": false", updated); // indented like the entry before it
        Assert.StartsWith(Sample[..Sample.IndexOf("\"note\"")], updated);
        Assert.Null(CommentedJson.AddScalar(Sample, "missing.warSails", "false"));
        Assert.Contains(CommentedJson.Leaves(CommentedJson.AddScalar(Sample, "top", "1")!), l => l.Path == "top");
    }

    [Fact]
    public void AddMissing_fills_settings_an_older_saved_copy_lacks()
    {
        var root = Path.Combine(Path.GetTempPath(), "ml-addmissing-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new ModderLords.Coop.Launch.ServerPaths(root, Path.Combine(root, "data"), Path.Combine(root, "coopdata"));
            var coop = Path.Combine(paths.StockModulesRoot, "Coop");
            Directory.CreateDirectory(coop);
            File.WriteAllText(Path.Combine(coop, "mod-config.default.json"),
                "{ \"modOptions\": { \"battleSize\": 1000, \"warSails\": false }, \"newSection\": { \"x\": 1, \"y\": true } }");
            Directory.CreateDirectory(paths.CoopDataDir);
            File.WriteAllText(paths.ModConfigPath, "{\n  \"modOptions\": {\n    // mine\n    \"battleSize\": 500\n  }\n}");

            Assert.Equal(3, ModConfig.AddMissing(paths));
            var leaves = CommentedJson.Leaves(File.ReadAllText(paths.ModConfigPath));
            Assert.Contains(leaves, l => l.Path == "modOptions.battleSize" && l.RawValue == "500");
            Assert.Contains(leaves, l => l.Path == "modOptions.warSails" && l.RawValue == "false");
            Assert.Contains(leaves, l => l.Path == "newSection.x" && l.RawValue == "1");
            Assert.Contains(leaves, l => l.Path == "newSection.y" && l.RawValue == "true");
            Assert.EndsWith("  \"newSection\": {\n    \"x\": 1,\n    \"y\": true\n  }\n}", File.ReadAllText(paths.ModConfigPath));
            Assert.Contains("// mine", File.ReadAllText(paths.ModConfigPath));
            Assert.Equal(0, ModConfig.AddMissing(paths));

            // Turning War Sails on now works on the old copy.
            Assert.Equal(1, ModConfig.Apply(paths, [("modOptions.warSails", "true")]));
            Assert.True(ModderLords.Coop.Launch.LaunchSession.WarSailsOn(paths));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
