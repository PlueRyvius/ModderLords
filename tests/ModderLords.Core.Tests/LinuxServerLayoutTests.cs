using System.Text.Json.Nodes;
using ModderLords.Coop.Linux;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>
/// The Linux server overlay (<see cref="LinuxServerLayout"/>): from the Windows Coop package, the files to lay over
/// TaleWorlds' stock Linux server and the deps.json that makes the Linux starter load Coop's extra libraries.
/// </summary>
public class LinuxServerLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-linux-" + Guid.NewGuid().ToString("N"));
    private string Engine => Path.Combine(_root, "engine");
    private string Bin => Path.Combine(Engine, "bin", "Win64_Shipping_Server");

    public LinuxServerLayoutTests() => Directory.CreateDirectory(Bin);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // The shape of Coop 0.1.9's TaleWorlds.Starter.DotNetCore.deps.json, cut down.
    private const string CoopDeps = """
        {
          "runtimeTarget": { "name": ".NETCoreApp,Version=v8.0", "signature": "" },
          "compilationOptions": {},
          "targets": {
            ".NETCoreApp,Version=v8.0": {
              "TaleWorlds.Starter.DotNetCore/1.0.0": {
                "runtime": {
                  "DedicatedServer.Core.dll": {},
                  "System.Text.Json.dll": {},
                  "jose-jwt.dll": {},
                  "nunit.framework.dll": {},
                  "TaleWorlds.Core.dll": {},
                  "TaleWorlds.Starter.DotNetCore.dll": {},
                  "TaleWorlds.Starter.Library.dll": {}
                }
              }
            }
          },
          "libraries": {
            "TaleWorlds.Starter.DotNetCore/1.0.0": { "type": "project", "serviceable": false, "sha512": "" }
          }
        }
        """;

    private static readonly HashSet<string> Package = new(StringComparer.OrdinalIgnoreCase)
        { "DedicatedServer.Core.dll", "System.Text.Json.dll", "jose-jwt.dll", "TaleWorlds.Core.dll" };

    [Fact]
    public void The_target_is_renamed_to_the_linux_starter()
    {
        var result = LinuxServerLayout.RewriteDeps(CoopDeps, Package.Contains);

        var root = JsonNode.Parse(result.Json)!;
        var target = root["targets"]![".NETCoreApp,Version=v8.0"]!.AsObject();
        Assert.False(target.ContainsKey("TaleWorlds.Starter.DotNetCore/1.0.0"));
        Assert.True(target.ContainsKey("TaleWorlds.Starter.DotNetCore.Linux/1.0.0"));
        Assert.True(root["libraries"]!.AsObject().ContainsKey("TaleWorlds.Starter.DotNetCore.Linux/1.0.0"));
        Assert.Empty(result.Problems);
    }

    [Fact]
    public void Coops_libraries_stay_listed_and_are_copied()
    {
        var result = LinuxServerLayout.RewriteDeps(CoopDeps, Package.Contains);

        var runtime = Runtime(result.Json);
        foreach (var name in Package) Assert.True(runtime.ContainsKey(name), name);
        Assert.Equal(Package.OrderBy(n => n), result.FromPackage.OrderBy(n => n));
    }

    [Fact]
    public void The_windows_starter_goes_and_the_linux_starter_is_listed_without_being_copied()
    {
        var result = LinuxServerLayout.RewriteDeps(CoopDeps, Package.Contains);

        var runtime = Runtime(result.Json);
        Assert.False(runtime.ContainsKey("TaleWorlds.Starter.DotNetCore.dll"));
        Assert.True(runtime.ContainsKey(LinuxServerLayout.StarterDll));
        // From the stock server, not the package.
        Assert.True(runtime.ContainsKey("TaleWorlds.Starter.Library.dll"));
        Assert.DoesNotContain(result.FromPackage, n => n.StartsWith("TaleWorlds.Starter.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_listed_file_the_package_lacks_is_dropped_so_the_host_still_starts()
    {
        var result = LinuxServerLayout.RewriteDeps(CoopDeps, Package.Contains);

        Assert.False(Runtime(result.Json).ContainsKey("nunit.framework.dll"));
    }

    [Fact]
    public void A_package_laid_out_differently_is_reported()
    {
        var result = LinuxServerLayout.RewriteDeps("""{ "targets": { "x": { "Other/1.0.0": {} } } }""", _ => true);

        Assert.NotEmpty(result.Problems);
    }

    [Fact]
    public void The_plan_puts_bin_files_in_the_windows_named_bin_and_copies_the_stock_modules()
    {
        File.WriteAllText(Path.Combine(Bin, "TaleWorlds.Starter.DotNetCore.deps.json"), CoopDeps);
        foreach (var name in Package) File.WriteAllText(Path.Combine(Bin, name), "x");
        File.WriteAllText(Path.Combine(Bin, "default_new_game.sav"), "x");
        File.WriteAllText(Path.Combine(Bin, "steam_appid.txt"), "261550");
        File.WriteAllText(Path.Combine(Bin, "steam_api64.dll"), "native, Windows only");
        var coopBin = Path.Combine(Engine, "Modules", "Coop", "bin", "Win64_Shipping_Server");
        Directory.CreateDirectory(coopBin);
        File.WriteAllText(Path.Combine(Engine, "Modules", "Coop", "SubModule.xml"), "<Module/>");
        File.WriteAllText(Path.Combine(coopBin, "Coop.Core.dll"), "x");

        var plan = LinuxServerLayout.Plan(Engine);

        var targets = plan.Files.Select(f => f.Target).ToList();
        Assert.Contains("bin/Win64_Shipping_Server/System.Text.Json.dll", targets);
        Assert.Contains("bin/Win64_Shipping_Server/default_new_game.sav", targets);
        Assert.Contains("bin/Win64_Shipping_Server/steam_appid.txt", targets);
        Assert.Contains("Modules/Coop/bin/Win64_Shipping_Server/Coop.Core.dll", targets);
        Assert.DoesNotContain("bin/Win64_Shipping_Server/steam_api64.dll", targets);
        Assert.Equal(["Coop"], plan.ModuleNames);
        Assert.Empty(plan.Problems);
    }

    [Fact]
    public void A_package_without_coop_is_reported()
    {
        File.WriteAllText(Path.Combine(Bin, "TaleWorlds.Starter.DotNetCore.deps.json"), CoopDeps);
        Directory.CreateDirectory(Path.Combine(Engine, "Modules", "Native"));

        Assert.Contains(LinuxServerLayout.Plan(Engine).Problems, p => p.Contains("no Coop module"));
    }

    [Fact]
    public void A_folder_that_is_not_a_coop_package_is_reported() =>
        Assert.NotEmpty(LinuxServerLayout.Plan(Path.Combine(_root, "nothing-here")).Problems);

    private static JsonObject Runtime(string json) =>
        JsonNode.Parse(json)!["targets"]![".NETCoreApp,Version=v8.0"]!["TaleWorlds.Starter.DotNetCore.Linux/1.0.0"]!["runtime"]!.AsObject();
}
