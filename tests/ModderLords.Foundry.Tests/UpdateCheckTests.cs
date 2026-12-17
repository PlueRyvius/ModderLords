using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace ModderLords.Foundry.Tests;

public sealed class UpdateCheckTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("foundry").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private const string Old = """
        namespace Coop.Api {
          public class Base { public void Inherited() { } }
          public class Broker : Base {
            private int _active = 1;
            public int Count(int x) { return x + 1; }
            public T Get<T>(System.Collections.Generic.List<T> l) => l[0];
            public void Gone() { }
            public System.Func<int> Lazy() => () => 1;
            public int Use() => _active;
          }
          public class Secret { private static void Hidden(string s) { System.Console.WriteLine(s); } }
        }
        """;

    private const string Mod = """
        public class M {
          public int A(Coop.Api.Broker b) { b.Inherited(); b.Gone(); b.Lazy(); return b.Count(1) + b.Get(new System.Collections.Generic.List<int>()); }
          public string[] Names() => new[] { "Coop.Api.Secret, GameInterface", "Hidden", "NotThere" };
        }
        """;

    private string Compile(string folder, string name, string code, params string[] references)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, folder)).FullName, name + ".dll");
        var platform = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var result = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)], platform.Concat(references).Select(r => MetadataReference.CreateFromFile(r)),
            new(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release)).Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return path;
    }

    private UpdateCheck Check(string next)
    {
        var before = Compile("old", "GameInterface", Old);
        var after = Compile("new", "GameInterface", next);
        var mod = Compile("mod", "Mod", Mod, before);
        var from = Surface.Read("coop", "1", [before]);
        var to = Surface.Read("coop", "2", [after]);
        return UpdateCheck.Compare(DependencyReader.Read([mod], Installs.CoopAssemblies, [], from, to), from, to);
    }

    [Fact]
    public void Same_code_has_no_changes()
    {
        var check = Check(Old);
        Assert.Empty(check.Missing);
        Assert.Empty(check.Changed);
        Assert.Equal(0, check.Unresolved);
        Assert.Contains(check.Items, i => i.Dependency.Member == "Hidden" && i.Dependency.Kind == UseKind.ByName);
        Assert.Contains(check.Items, i => i.Dependency.Member.StartsWith("Get("));
        Assert.Contains(check.Items, i => i.Dependency.Member == "Inherited()");
        Assert.DoesNotContain(check.Items, i => i.Dependency.Member == "NotThere");
    }

    [Fact]
    public void A_removed_member_the_mod_calls_will_break_it()
    {
        var check = Check(Old.Replace("public void Gone() { }", ""));
        Assert.True(check.WillBreak);
        Assert.Equal("Gone()", Assert.Single(check.Missing).Dependency.Member);
    }

    [Fact]
    public void A_removed_member_found_by_name_is_reported_but_may_be_handled()
    {
        var check = Check(Old.Replace("Hidden", "Renamed"));
        Assert.False(check.WillBreak);
        Assert.Equal("Hidden", Assert.Single(check.Missing).Dependency.Member);
    }

    [Fact]
    public void A_changed_signature_is_missing_and_a_changed_body_is_changed()
    {
        Assert.True(Check(Old.Replace("public int Count(int x)", "public long Count(long x)")).WillBreak);
        Assert.Equal("Count(System.Int32)", Assert.Single(Check(Old.Replace("x + 1", "x + 2")).Changed).Dependency.Member);
    }

    [Fact]
    public void A_change_inside_a_lambda_counts_as_a_change_to_its_method() =>
        Assert.Equal("Lazy()", Assert.Single(Check(Old.Replace("() => 1", "() => 2")).Changed).Dependency.Member);

    [Fact]
    public void Adding_unrelated_code_before_a_lambda_is_not_a_change() =>
        Assert.Empty(Check(Old.Replace("private int _active = 1;", "private int _active = 1; public System.Func<int> Earlier() => () => 9;")).Changed);

    [Fact]
    public void A_snapshot_reads_back_the_same()
    {
        var surface = Surface.Read("coop", "1", [Compile("old", "GameInterface", Old)]);
        var path = Path.Combine(_dir, "s.json.gz");
        surface.Save(path);
        Assert.Equal(surface.Members, Surface.Load(path)!.Members);
    }

    private const string Game = """
        namespace TaleWorlds.Core {
          public abstract class Model<T> { public abstract int Size(T party); public virtual void Optional() { } }
          public abstract class SizeModel : Model<string> { public abstract int Limit(int party); }
          public class Agent { public void Spawn(int a) { } public void Stay() { } }
        }
        """;

    private const string GameMod = """
        public class MySize : TaleWorlds.Core.SizeModel { public override int Size(string p) => 1; public override int Limit(int p) => 2; }
        public class Uses { public void Go(TaleWorlds.Core.Agent a) { a.Spawn(1); a.Stay(); } }
        """;

    [Fact]
    public void A_mod_that_matches_the_game_has_no_problems()
    {
        var game = Compile("game", "TaleWorlds.Core", Game);
        Assert.Empty(GameCheck.Problems([Compile("gamemod", "GameMod", GameMod, game)], [Path.GetDirectoryName(game)!]));
    }

    [Fact]
    public void A_changed_method_and_an_unfilled_class_are_reported()
    {
        var mod = Compile("gamemod", "GameMod", GameMod, Compile("game", "TaleWorlds.Core", Game));
        var now = Compile("gamenow", "TaleWorlds.Core", Game.Replace("Limit(int party)", "Limit(int party, bool atSea)").Replace("Spawn(int a)", "Spawn(int a, int b)"));
        var problems = GameCheck.Problems([mod], [Path.GetDirectoryName(now)!]);
        Assert.Contains(problems, p => p.Contains("Agent.Spawn"));
        Assert.Contains(problems, p => p.Contains("MySize") && p.Contains("SizeModel.Limit"));
        Assert.Equal(2, problems.Count);
    }

    [Fact]
    public void A_game_module_that_is_not_installed_is_not_reported()
    {
        var mod = Compile("gamemod", "GameMod", GameMod, Compile("game", "TaleWorlds.Core", Game));
        Assert.Empty(GameCheck.Problems([mod], []));
    }

    private const string Campaign = """
        using System;
        namespace HarmonyLib { [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] public class HarmonyPatch : Attribute { public HarmonyPatch() { } public HarmonyPatch(Type t) { } public HarmonyPatch(string m) { } public HarmonyPatch(Type t, string m) { } } }
        namespace TaleWorlds.Core {
          public class MBSubModuleBase { protected virtual void OnSubModuleLoad() { } protected virtual void OnApplicationTick(float dt) { } }
          public abstract class MBGameModel { } public abstract class WageModel : MBGameModel { }
          public class Event { public void AddNonSerializedListener(object o, Action a) { } }
          public static class CampaignEvents { public static Event DailyTickEvent => null; public static Event DailyTickTownEvent => null; public static Event WarDeclared => null; }
          public abstract class CampaignBehaviorBase { public abstract void RegisterEvents(); public abstract void SyncData(object store); }
          public abstract class MissionBehavior { } public abstract class MissionLogic : MissionBehavior { }
          public class Town { public void Tax() { } public void Feed() { } }
        }
        """;

    private const string Background = """
        using TaleWorlds.Core; using HarmonyLib;
        public class Sub : MBSubModuleBase { protected override void OnSubModuleLoad() { base.OnSubModuleLoad(); } protected override void OnApplicationTick(float dt) { System.Threading.Tasks.Task.Run(() => 1); } }
        public class Wages : WageModel { }
        public class Fight : MissionLogic { }
        public class Plain : System.Object { }
        public class Keeps : CampaignBehaviorBase {
          public override void RegisterEvents() { CampaignEvents.DailyTickEvent.AddNonSerializedListener(this, OnDay); CampaignEvents.DailyTickTownEvent.AddNonSerializedListener(this, () => { }); CampaignEvents.WarDeclared.AddNonSerializedListener(this, OnWar); }
          void OnDay() { } void OnWar() { }
          public override void SyncData(object store) { System.Console.WriteLine(store); } }
        public class Forgets : CampaignBehaviorBase { public override void RegisterEvents() { } public override void SyncData(object store) { } }
        [HarmonyPatch(typeof(Town))] public class TownPatch { [HarmonyPatch("Tax")] static void Prefix() { } [HarmonyPatch("Feed")] static void Postfix() { } }
        namespace Weight { [HarmonyPatch] public class Late { static void Prefix() { } } }
        """;

    [Fact]
    public void The_checklist_finds_what_runs_without_a_click()
    {
        var game = Compile("game", "TaleWorlds.Core", Campaign);
        var mod = Compile("mod", "Mod", Background, game);
        var coop = Compile("coop", "GameInterface", "[HarmonyLib.HarmonyPatch(typeof(TaleWorlds.Core.Town), \"Tax\")] public class C { static void Prefix() { } }", game);
        var root = Directory.CreateDirectory(Path.Combine(_dir, "module")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "SceneObj", "Main_map"));
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, "AssetPackages")).FullName, "pack.tpac"), "");
        var xml = Path.Combine(root, "SubModule.xml");
        File.WriteAllText(xml, "<Module><DependedModules><DependedModule Id=\"Native\"/><DependedModule Id=\"BannerFix\"/></DependedModules><Xmls><XmlNode><XmlName id=\"Items\" path=\"swords\"/></XmlNode></Xmls></Module>");

        var parts = Checklist.Read([mod], [Path.GetDirectoryName(game)!], xml, Checklist.PatchTargets([coop]));

        Assert.Equal(new[]
        {
            "Background thread|Uses Task|Sub::OnApplicationTick",
            "Battle code|Runs inside battles and scenes|Fight",
            "Data file|Loads Items|swords",
            "Every frame|Runs every frame|Sub::OnApplicationTick",
            "Game event|DailyTickEvent (also runs on players' games)|Keeps::OnDay",
            "Game event|WarDeclared|Keeps::OnWar",
            "Game event|DailyTickTownEvent (server only)|Keeps::RegisterEvents",
            "Game rule|Replaces WageModel|Wages",
            "Map or scene|Replaces the campaign map|SceneObj/Main_map",
            "Other mod|Requires BannerFix|SubModule.xml",
            "Patch on the game|Changes Town.Feed|TownPatch::Postfix",
            "Patch on the game|Changes Town.Tax, which Coop changes too|TownPatch::Prefix",
            "Patch on the game|Changes a method it picks while running|Late",
            "Saved data|Keeps its own data in the save|Keeps::SyncData",
            "Server files|Has assets a server can't load|AssetPackages",
        }, parts.Select(p => $"{p.Kind}|{p.What}|{p.Where}"));
        Assert.Equal("B15", parts[^1].Id);
        Assert.Equal("Weight", parts.Single(p => p.Where == "Late").Feature);
    }
}
