using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ModderLords.Core.Compat;

namespace ModderLords.Core.Tests;

/// <summary>
/// "Saves its own data" in the Notes column: a call to the data store's SyncData, or a type deriving from
/// SaveableTypeDefiner. An empty SyncData override, which every campaign behaviour must have, is not one.
/// The fixtures compile a stand-in engine, then mods against it.
/// </summary>
public sealed class SaveDataScanTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ml-save-data-" + Guid.NewGuid().ToString("N"));
    private readonly MetadataReference _engine;

    public SaveDataScanTests()
    {
        Directory.CreateDirectory(_dir);
        _engine = Compile("TaleWorlds.CampaignSystem", """
            namespace TaleWorlds.CampaignSystem
            {
                public interface IDataStore { bool SyncData<T>(string key, ref T data); }
                public abstract class CampaignBehaviorBase
                {
                    public abstract void RegisterEvents();
                    public abstract void SyncData(IDataStore dataStore);
                }
            }
            namespace TaleWorlds.SaveSystem
            {
                public abstract class SaveableTypeDefiner { protected SaveableTypeDefiner(int id) { } }
            }
            """);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

    private MetadataReference Compile(string name, string source, params MetadataReference[] refs)
    {
        var path = Path.Combine(_dir, name + ".dll");
        var compilation = CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
             MetadataReference.CreateFromFile(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "System.Runtime.dll")), .. refs],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = compilation.Emit(path);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        return MetadataReference.CreateFromFile(path);
    }

    private ScanResult Scan(string source)
    {
        var mod = (PortableExecutableReference)Compile("Mod" + Guid.NewGuid().ToString("N")[..8], source, _engine);
        return AssemblyScan.ScanDlls("Mod", [mod.FilePath!]);
    }

    [Fact]
    public void An_empty_SyncData_override_saves_nothing()
    {
        var r = Scan("""
            public class Quiet : TaleWorlds.CampaignSystem.CampaignBehaviorBase
            {
                public override void RegisterEvents() { }
                public override void SyncData(TaleWorlds.CampaignSystem.IDataStore dataStore) { }
            }
            """);
        Assert.False(r.SavesOwnData);
    }

    [Fact]
    public void A_call_to_the_data_store_is_saved_data()
    {
        var r = Scan("""
            public class Ledger : TaleWorlds.CampaignSystem.CampaignBehaviorBase
            {
                private int _debt;
                public override void RegisterEvents() { }
                public override void SyncData(TaleWorlds.CampaignSystem.IDataStore dataStore) => dataStore.SyncData("debt", ref _debt);
            }
            """);
        Assert.True(r.SavesOwnData);
        Assert.Equal(["stores values with IDataStore.SyncData"], r.SaveData);
    }

    [Fact]
    public void A_save_type_definer_is_named()
    {
        var r = Scan("""
            namespace Mod { public class Types : TaleWorlds.SaveSystem.SaveableTypeDefiner { public Types() : base(4_100_000) { } } }
            """);
        Assert.Equal(["defines its own save types (Mod.Types)"], r.SaveData);
    }
}
