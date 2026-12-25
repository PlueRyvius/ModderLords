using Mono.Cecil;
using ModderLords.Coop.Config;
using ModderLords.Core.Compat.Authority;
using ModderLords.Core.Launch;

namespace ModderLords.Core.Tests;

/// <summary>
/// The Gameplay tab's dropdowns against the installed Coop. Coop skips a value it does not know and uses its default,
/// with only a line in its own log, so a wrong name here looks like a setting that does nothing.
/// </summary>
public class ModConfigChoicesTests
{
    [Fact]
    public void Every_dropdown_offers_exactly_the_values_Coop_accepts()
    {
        var gameInterface = CoopSinks.FindGameInterface(GamePaths.SteamLibraries());
        if (gameInterface is null) return; // no Coop install on this machine (CI)

        using var module = ModuleDefinition.ReadModule(gameInterface);
        var accepted = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (section, type) in new[] { ("difficulty", "DifficultyConfigData"), ("modOptions", "ModOptionsData") })
            foreach (var property in module.GetType("GameInterface.Configuration." + type).Properties)
                if (property.PropertyType is GenericInstanceType { Name: "Nullable`1" } nullable
                    && module.GetType(nullable.GenericArguments[0].FullName) is { IsEnum: true } values)
                    accepted[section + "." + property.Name] = string.Join(", ", values.Fields.Where(f => f.IsStatic).Select(f => f.Name).Order(StringComparer.Ordinal));

        Assert.NotEmpty(accepted);
        var offered = ModConfig.Choices.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
            .Select(c => $"{c.Key}: {string.Join(", ", c.Value.Order(StringComparer.Ordinal))}");
        Assert.Equal(accepted.Select(a => $"{a.Key}: {a.Value}"), offered, StringComparer.OrdinalIgnoreCase);
    }
}
