using System.IO.Compression;
using System.Text;
using ModderLords.Core.Drops;
using ModderLords.Core.Modules;
using ModderLords.Core.Profiles;
using Xunit;

namespace ModderLords.Core.Tests;

/// <summary>Dropping files on the window: reading archives, telling what a drop is, and installing mods into the store.</summary>
[Collection("DownloadedMods root")]
public sealed class DropTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ml-drop-" + Guid.NewGuid().ToString("N"));

    public DropTests()
    {
        Directory.CreateDirectory(_root);
        DownloadedMods.RootOverride = Path.Combine(_root, "store");
        ModPackageInstaller.ReplacedModulesDirOverride = Path.Combine(_root, "replaced");
        ModPackageInstaller.BannerlordRunningOverride = () => false;
    }

    public void Dispose()
    {
        DownloadedMods.RootOverride = null;
        ModPackageInstaller.ReplacedModulesDirOverride = null;
        ModPackageInstaller.BannerlordRunningOverride = null;
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static string Manifest(string id, string version, params string[] needs) =>
        $"<Module><Name value='{id}'/><Id value='{id}'/><Version value='{version}'/>" +
        (needs.Length == 0 ? "" : "<DependedModules>" + string.Concat(needs.Select(n => $"<DependedModule Id='{n}'/>")) + "</DependedModules>") +
        "<SubModules/></Module>";

    private string Zip(string name, params (string Path, string Text)[] files)
    {
        var path = Path.Combine(_root, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in files)
            using (var w = new StreamWriter(zip.CreateEntry(entry).Open())) w.Write(text);
        return path;
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    // ---- reading archives -----------------------------------------------------------------------------------------

    [Fact]
    public void Zip_7z_rar_and_folders_list_the_same_way()
    {
        var zip = Zip("a.zip", ("Wrap/ModA/SubModule.xml", Manifest("ModA", "v1.0.0")));
        var rar = Rar4.Write(Path.Combine(_root, "a.rar"), ("Wrap\\ModA\\SubModule.xml", Manifest("ModA", "v1.0.0")));
        var folder = Directory.CreateDirectory(Path.Combine(_root, "folder", "Wrap", "ModA")).FullName;
        File.WriteAllText(Path.Combine(folder, "SubModule.xml"), Manifest("ModA", "v1.0.0"));

        foreach (var path in new[] { zip, rar, Path.Combine(_root, "folder") })
        {
            using var archive = ArchiveReader.Open(path);
            var entry = Assert.Single(archive.Entries);
            Assert.Equal("Wrap\\ModA\\SubModule.xml", entry.Path);
            Assert.Contains("ModA", Encoding.UTF8.GetString(archive.Read(entry.Path)!));
        }
        using var sevenZip = ArchiveReader.Open(Fixture("mod-pack.7z"));
        Assert.Contains(sevenZip.Entries, e => e.Path == "Pack\\Modules\\ModA\\bin\\Win64_Shipping_Client\\ModA.dll");
    }

    [Fact]
    public void An_entry_that_climbs_out_of_the_folder_is_refused_and_nothing_is_written()
    {
        var zip = Zip("evil.zip", ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0")), ("../../escaped.txt", "x"));
        var rar = Rar4.Write(Path.Combine(_root, "evil.rar"), ("ModA\\SubModule.xml", Manifest("ModA", "v1.0.0")), ("..\\..\\escaped.txt", "x"));
        foreach (var path in new[] { zip, rar })
        {
            var into = Path.Combine(_root, "out-" + Path.GetExtension(path).TrimStart('.'));
            using var archive = ArchiveReader.Open(path);
            Assert.Throws<InvalidDataException>(() => archive.Extract(into));
            Assert.False(File.Exists(Path.Combine(_root, "escaped.txt")));
            Assert.False(Directory.Exists(Path.Combine(into, "ModA")));
        }
    }

    [Fact]
    public void Junk_is_not_an_archive()
    {
        var junk = Path.Combine(_root, "junk.zip");
        File.WriteAllText(junk, "this is not a zip");
        var item = DropClassifier.Classify(junk);
        Assert.Equal(DropKind.Unknown, item.Kind);
        Assert.Contains("not an archive", item.Problem);
    }

    // ---- what a drop is -------------------------------------------------------------------------------------------

    [Fact]
    public void Mods_are_found_at_any_depth_and_files_inside_a_module_are_not_mods()
    {
        var zip = Zip("pack.zip",
            ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0")),
            ("ModA/ModuleData/old/SubModule.xml", Manifest("Stale", "v0.1.0")),
            ("Wrapper/Modules/ModB/SubModule.xml", Manifest("ModB", "v2.0.0")),
            ("readme.txt", "hi"));
        var item = DropClassifier.Classify(zip);
        Assert.Equal(DropKind.Mods, item.Kind);
        Assert.Equal(["ModA", "ModB"], item.Modules.Select(m => m.Id).Order());
        Assert.Equal("Wrapper\\Modules\\ModB", item.Modules.Single(m => m.Id == "ModB").EntryFolder);
    }

    [Fact]
    public void Each_kind_is_told_apart()
    {
        var coop = Zip("coop.zip", ("Coop/SubModule.xml", Manifest("Coop", "v0.1.8")));
        var nightly = Zip("nightly.zip", ("CoopNightly/SubModule.xml", Manifest("CoopNightly", "v0.1.9")));
        var server = Zip("server.zip", ("BannerlordCoopServer/BannerlordCoopServer.exe", "MZ"), ("BannerlordCoopServer/engine/Modules/Native/SubModule.xml", Manifest("Native", "v1.5.7")));
        var server019 = Zip("server019.zip", ("Server/ServerTUI.exe", "MZ"), ("Server/engine/Modules/Native/SubModule.xml", Manifest("Native", "v1.5.7")));
        var logs = Zip("logs.zip", ("crashes/2026-12-03/rgl_log_123.txt", "x"), ("crashes/2026-12-03/crash_tags.txt", "y"));
        var list = Path.Combine(_root, "modlist-a.json");
        File.WriteAllText(list, """{ "FormatVersion": 2, "ExportedBy": "ModderLords", "Mods": [ { "Id": "ModA", "Version": "v1.0.0" } ] }""");
        var notList = Path.Combine(_root, "package.json");
        File.WriteAllText(notList, """{ "name": "x" }""");
        var character = Path.Combine(_root, "Hero.mlchar");
        var save = Path.Combine(_root, "World.sav");
        File.WriteAllText(character, "{}");
        File.WriteAllText(save, "x");
        var mixed = Zip("mixed.zip", ("Coop/SubModule.xml", Manifest("Coop", "v0.1.8")), ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0")));

        Assert.Equal(DropKind.CoopClient, DropClassifier.Classify(coop).Kind);
        Assert.Equal(DropKind.CoopClient, DropClassifier.Classify(nightly).Kind);
        Assert.Equal(DropKind.CoopServer, DropClassifier.Classify(server).Kind);
        Assert.Equal(DropKind.CoopServer, DropClassifier.Classify(server019).Kind);
        Assert.Equal(DropKind.Logs, DropClassifier.Classify(logs).Kind);
        Assert.Equal("ModA", DropClassifier.Classify(list).ModList!.Mods.Single().Id);
        Assert.Equal(DropKind.Unknown, DropClassifier.Classify(notList).Kind);
        Assert.Equal(DropKind.Character, DropClassifier.Classify(character).Kind);
        Assert.Equal(DropKind.Save, DropClassifier.Classify(save).Kind);
        var m = DropClassifier.Classify(mixed);
        Assert.Equal(DropKind.Mods, m.Kind);
        Assert.Equal("ModA", Assert.Single(m.Modules).Id);
        Assert.Contains(m.Notes, n => n.Contains("Coop"));
    }

    // ---- installing -----------------------------------------------------------------------------------------------

    [Fact]
    public void Plan_compares_with_what_is_installed_and_names_missing_requirements()
    {
        var item = DropClassifier.Classify(Fixture("mod-pack.7z"));
        Assert.Equal(DropKind.Mods, item.Kind);
        var installedA = new DiscoveredModule("ModA", "v1.3.0", @"C:\Game\Modules\ModA", ModuleSourceKind.GameModules,
            new Bannerlord.ModuleManager.ModuleInfoExtended { Id = "ModA", Name = "ModA" });

        var plans = ModPackageInstaller.Plan(item, [installedA], hostMode: true);

        var a = plans.Single(p => p.Id == "ModA");
        Assert.Equal(DropModuleStatus.Older, a.Status);
        Assert.False(a.InstallByDefault);
        Assert.Contains(a.Warnings, w => w.Contains("no server build"));
        var b = plans.Single(p => p.Id == "ModB");
        Assert.Equal(DropModuleStatus.New, b.Status);
        Assert.Equal(["Bannerlord.ButterLib"], b.MissingDependencies);   // Native is the game's; ModA is installed and in the drop
    }

    [Fact]
    public void Install_puts_each_mod_in_its_version_folder_and_a_second_drop_is_the_same()
    {
        var item = DropClassifier.Classify(Fixture("mod-pack.7z"));
        var plans = ModPackageInstaller.Plan(item, [], hostMode: false);

        var done = ModPackageInstaller.Install(item, plans, new DropInstallOptions(HostMode: false));

        var a = done.Single(d => d.Id == "ModA");
        Assert.Equal(DownloadedMods.FolderFor("ModA", "v1.2.0"), a.Folder);
        Assert.True(File.Exists(Path.Combine(a.Folder, "bin", "Win64_Shipping_Client", "ModA.dll")));
        Assert.True(DownloadedMods.IsDownloaded(a.Folder));
        Assert.Equal("v1.2.0", Assert.Single(DownloadedMods.Copies("ModA")).Version);
        Assert.Empty(Directory.EnumerateDirectories(DownloadedMods.Root, ".*"));   // no staging left behind

        Assert.All(ModPackageInstaller.Plan(item, [], hostMode: false), p => Assert.Equal(DropModuleStatus.Same, p.Status));
    }

    [Fact]
    public void A_rebuild_at_the_same_version_is_told_apart_and_replaced_only_when_asked()
    {
        var first = DropClassifier.Classify(Zip("v1.zip", ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0")), ("ModA/a.txt", "one")));
        ModPackageInstaller.Install(first, ModPackageInstaller.Plan(first, [], false), new DropInstallOptions(false));
        var rebuild = DropClassifier.Classify(Zip("v1b.zip", ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0")), ("ModA/a.txt", "one, fixed")));

        var plan = Assert.Single(ModPackageInstaller.Plan(rebuild, [], false));
        Assert.Equal(DropModuleStatus.DifferentBuild, plan.Status);
        var folder = DownloadedMods.FolderFor("ModA", "v1.0.0");

        ModPackageInstaller.Install(rebuild, [plan], new DropInstallOptions(false));
        Assert.Equal("one", File.ReadAllText(Path.Combine(folder, "a.txt")));

        ModPackageInstaller.Install(rebuild, [plan], new DropInstallOptions(false, ReplaceDifferentBuild: new HashSet<string> { "ModA" }));
        Assert.Equal("one, fixed", File.ReadAllText(Path.Combine(folder, "a.txt")));
    }

    [Fact]
    public void Copying_to_Modules_moves_the_old_copy_aside_instead_of_deleting_it()
    {
        var modules = Directory.CreateDirectory(Path.Combine(_root, "Game", "Modules")).FullName;
        Directory.CreateDirectory(Path.Combine(modules, "ModA"));
        File.WriteAllText(Path.Combine(modules, "ModA", "SubModule.xml"), Manifest("ModA", "v0.9.0"));
        var item = DropClassifier.Classify(Zip("a.zip", ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0"))));

        var done = Assert.Single(ModPackageInstaller.Install(item, ModPackageInstaller.Plan(item, [], false), new DropInstallOptions(false, modules)));

        Assert.Equal(Path.Combine(modules, "ModA"), done.ModulesCopy);
        Assert.Equal("v1.0.0", ModuleCatalog.TryParse(done.ModulesCopy!, ModuleSourceKind.GameModules, out _)!.Version);
        Assert.Equal("v0.9.0", ModuleCatalog.TryParse(done.MovedAside!, ModuleSourceKind.Custom, out _)!.Version);
        Assert.Equal(DownloadedMods.FolderFor("ModA", "v1.0.0"), done.Folder);   // the store copy is still the one pinned
    }

    [Fact]
    public void Modules_is_not_written_while_Bannerlord_runs()
    {
        ModPackageInstaller.BannerlordRunningOverride = () => true;
        var modules = Directory.CreateDirectory(Path.Combine(_root, "Modules")).FullName;
        var item = DropClassifier.Classify(Zip("a.zip", ("ModA/SubModule.xml", Manifest("ModA", "v1.0.0"))));
        Assert.Throws<IOException>(() => ModPackageInstaller.Install(item, ModPackageInstaller.Plan(item, [], false), new DropInstallOptions(false, modules)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(modules));
    }

    [Fact]
    public void A_package_with_client_and_server_copies_keeps_both_and_pins_the_side_for_the_mode()
    {
        var item = DropClassifier.Classify(Zip("sides.zip",
            ("ModS/Client/ModS/SubModule.xml", Manifest("ModS", "v1.0.0")), ("ModS/Client/ModS/bin/Win64_Shipping_Client/c.dll", "c"),
            ("ModS/Server/ModS/SubModule.xml", Manifest("ModS", "v1.0.0")), ("ModS/Server/ModS/bin/Win64_Shipping_Server/s.dll", "s")));
        var plan = Assert.Single(ModPackageInstaller.Plan(item, [], hostMode: true));
        Assert.Equal(2, plan.Sides.Count);
        Assert.Empty(plan.Warnings);

        var done = Assert.Single(ModPackageInstaller.Install(item, [plan], new DropInstallOptions(HostMode: true)));

        Assert.Equal(DownloadedMods.FolderFor("ModS", "v1.0.0", "Server"), done.Folder);
        Assert.Equal(2, DownloadedMods.Copies("ModS").Count());
    }

    [Fact]
    public void The_store_sits_beside_the_exe_unless_that_folder_is_read_only_or_synced()
    {
        var app = Directory.CreateDirectory(Path.Combine(_root, "App")).FullName;
        var fallback = Path.Combine(_root, "AppData", "mods");
        Assert.Equal(Path.Combine(app, "Mods"), DownloadedMods.ChooseRoot(app, fallback, [null, Path.Combine(_root, "OneDrive")]));
        Assert.Equal(fallback, DownloadedMods.ChooseRoot(app, fallback, [_root]));                       // inside OneDrive
        Assert.Equal(fallback, DownloadedMods.ChooseRoot(Path.Combine(_root, "missing"), fallback, []));   // cannot be written
    }

    /// <summary>
    /// Writes a RAR 4 archive with stored (uncompressed) files, enough to test reading: SharpCompress reads RAR but
    /// cannot write it. Layout from the RAR 4 technical note: marker, main header, a file header per file, end block.
    /// </summary>
    private static class Rar4
    {
        public static string Write(string path, params (string Name, string Text)[] files)
        {
            using var output = File.Create(path);
            output.Write([0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]);
            Block(output, 0x73, 0x0000, new byte[6]);
            foreach (var (name, text) in files)
            {
                var data = Encoding.UTF8.GetBytes(text);
                var nameBytes = Encoding.ASCII.GetBytes(name);
                using var body = new MemoryStream();
                using (var w = new BinaryWriter(body, Encoding.ASCII, leaveOpen: true))
                {
                    w.Write((uint)data.Length);          // packed size
                    w.Write((uint)data.Length);          // unpacked size
                    w.Write((byte)2);                    // host OS: Windows
                    w.Write(Crc32(data));   // file CRC
                    w.Write(0x5A210000u);                // DOS time
                    w.Write((byte)29);                   // version needed
                    w.Write((byte)0x30);                 // method: store
                    w.Write((ushort)nameBytes.Length);
                    w.Write(0x20u);                      // attributes: archive
                    w.Write(nameBytes);
                }
                Block(output, 0x74, 0x8000, body.ToArray());
                output.Write(data);
            }
            Block(output, 0x7B, 0x4000, []);
            return path;
        }

        private static uint Crc32(byte[] data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
            {
                crc ^= b;
                for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
            return ~crc;
        }

        private static void Block(Stream output, byte type, ushort flags, byte[] body)
        {
            using var header = new MemoryStream();
            using (var w = new BinaryWriter(header, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(type);
                w.Write(flags);
                w.Write((ushort)(7 + body.Length));
                w.Write(body);
            }
            var bytes = header.ToArray();
            output.Write(BitConverter.GetBytes((ushort)(Crc32(bytes) & 0xFFFF)));
            output.Write(bytes);
        }
    }
}
