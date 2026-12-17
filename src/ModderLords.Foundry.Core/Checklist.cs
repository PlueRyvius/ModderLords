using System.Xml;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ModderLords.Foundry;

/// <summary>One part of a mod that runs, or takes effect, without a player clicking anything. Feature is its namespace,
/// which often names what a class name doesn't.</summary>
public sealed record BackgroundPart(string Id, string Kind, string What, string Where, string Feature = "");

/// <summary>
/// Lists a mod's background parts from its DLLs and SubModule.xml, without Claude. The assessment has to account for
/// each one, so a part nobody looked at shows up before the decision. It proves a part was looked at, never that the
/// answer is right, and it can't see what a mod wires up by names it builds while running.
/// </summary>
public static class Checklist
{
    private const string Event = "Game event", Patch = "Patch on the game", Model = "Game rule", Battle = "Battle code", Saved = "Saved data",
        Type = "New kind of object", Start = "Start-up", Frame = "Every frame", Thread = "Background thread", Data = "Data file", World = "Map or scene", Server = "Server files", Needs = "Other mod";

    /// <summary>Base classes by name. Indirect ones are found only when the game's own DLLs can be read.</summary>
    private static readonly (string Base, string Kind, string What)[] Bases =
    [
        ("MissionBehavior", Battle, "Runs inside battles and scenes"),
        ("AgentComponent", Battle, "Attached to soldiers in battles"),
        ("MissionObject", Battle, "Placed in battle scenes"),
        ("SaveableTypeDefiner", Saved, "Defines its own save types"),
        ("PartyComponent", Type, "Its own kind of party"),
        ("KingdomDecision", Type, "Its own kingdom vote"),
        ("Barterable", Type, "Its own barter term"),
        ("QuestBase", Type, "Its own quest"),
        ("IssueBase", Type, "Its own issue"),
        ("LogEntry", Type, "Its own log entry"),
        ("InformationData", Type, "Its own map notice"),
        ("SettlementComponent", Type, "Its own kind of settlement"),
        ("MBObjectBase", Type, "Its own kind of game object"),
    ];

    private static readonly Dictionary<string, (string Kind, string What)> SubModuleHooks = new(StringComparer.Ordinal)
    {
        ["OnSubModuleLoad"] = (Start, "Runs when the game loads its modules"),
        ["OnBeforeInitialModuleScreenSetAsRoot"] = (Start, "Runs at the main menu, which a server never shows"),
        ["OnGameStart"] = (Start, "Runs when a campaign starts or loads"),
        ["InitializeGameStarter"] = (Start, "Runs when a campaign starts or loads"),
        ["BeginGameStart"] = (Start, "Runs when a campaign starts or loads"),
        ["RegisterSubModuleObjects"] = (Start, "Registers objects when a campaign starts or loads"),
        ["OnNewGameCreated"] = (Start, "Runs once, when a world is made"),
        ["OnCampaignStart"] = (Start, "Runs when a campaign starts"),
        ["OnGameLoaded"] = (Start, "Runs when a save is loaded"),
        ["OnGameInitializationFinished"] = (Start, "Runs when a campaign has started"),
        ["OnAfterGameInitializationFinished"] = (Start, "Runs when a campaign has started"),
        ["OnGameEnd"] = (Start, "Runs when a campaign ends"),
        ["OnApplicationTick"] = (Frame, "Runs every frame"),
        ["AfterAsyncTickTick"] = (Frame, "Runs every frame"),
        ["OnMissionBehaviorInitialize"] = (Battle, "Adds its code to each battle and scene"),
        ["OnBeforeMissionBehaviorInitialize"] = (Battle, "Adds its code to each battle and scene"),
    };

    public static IReadOnlyList<BackgroundPart> Read(IEnumerable<string> modDlls, IEnumerable<string> gameFolders, string? subModuleXml, IReadOnlySet<string>? coopPatches = null)
    {
        using var resolver = new DefaultAssemblyResolver();
        foreach (var folder in gameFolders) resolver.AddSearchDirectory(folder);
        modDlls = modDlls.ToList();
        foreach (var folder in modDlls.Select(d => Path.GetDirectoryName(d)!).Distinct()) resolver.AddSearchDirectory(folder);

        var parts = new HashSet<(string Kind, string What, string Where, string Feature)>();
        var found = new HashSet<(string Kind, string What, string Where)>();
        foreach (var dll in modDlls)
        {
            using var assembly = AssemblyDefinition.ReadAssembly(dll, new ReaderParameters { AssemblyResolver = resolver });
            foreach (var type in assembly.MainModule.GetTypes())
            {
                found.Clear();
                ReadType(type, found);
                var outer = type;
                while (outer.DeclaringType != null) outer = outer.DeclaringType;
                foreach (var (kind, what, where) in found) parts.Add((kind, what, where, outer.Namespace));
            }
        }
        found.Clear();
        if (subModuleXml != null) ReadFiles(subModuleXml, found);
        foreach (var (kind, what, where) in found) parts.Add((kind, what, where, ""));
        // Both changing the same method is where load order and clashes come from.
        foreach (var part in parts.Where(p => p.Kind == Patch && coopPatches?.Contains(p.What["Changes ".Length..]) == true).ToList())
        {
            parts.Remove(part);
            parts.Add(part with { What = part.What + ", which Coop changes too" });
        }
        return [.. parts.OrderBy(p => p.Kind, StringComparer.Ordinal).ThenBy(p => p.Feature, StringComparer.Ordinal).ThenBy(p => p.Where, StringComparer.Ordinal).ThenBy(p => p.What, StringComparer.Ordinal)
            .Select((p, i) => new BackgroundPart("B" + (i + 1), p.Kind, p.What, p.Where, p.Feature))];
    }

    /// <summary>The game methods a set of DLLs patches by name, as "Type.Method". Targets picked while running can't be seen.</summary>
    public static IReadOnlySet<string> PatchTargets(IEnumerable<string> dlls)
    {
        var parts = new HashSet<(string Kind, string What, string Where)>();
        foreach (var dll in dlls)
        {
            using var assembly = AssemblyDefinition.ReadAssembly(dll);
            foreach (var type in assembly.MainModule.GetTypes()) ReadPatches(type, parts);
        }
        return parts.Select(p => p.What["Changes ".Length..]).Where(t => t.Contains('.')).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The parts that no row covers and nobody has cleared.</summary>
    public static IReadOnlyList<BackgroundPart> Unaccounted(IEnumerable<BackgroundPart> parts, Assessment a)
    {
        var seen = a.Rows.SelectMany(r => r.Covers).Concat(Cleared(a)).SelectMany(Numbers).ToHashSet();
        return parts.Where(p => !seen.Contains(Number(p))).ToList();
    }

    /// <summary>
    /// Cleared parts for the second pass to read again: a quarter of them, at least 20 and at most 200, when there are that
    /// many. They are picked at random here, so that nobody can choose the easy ones.
    /// </summary>
    public static IReadOnlyList<BackgroundPart> Recheck(IEnumerable<BackgroundPart> parts, Assessment a, Random random)
    {
        var ids = Cleared(a).SelectMany(Numbers).ToHashSet();
        var cleared = parts.Where(p => ids.Contains(Number(p))).ToArray();
        random.Shuffle(cleared);
        return [.. cleared.Take(Math.Clamp(cleared.Length / 4, 20, 200)).OrderBy(Number)];
    }

    private static IEnumerable<string> Cleared(Assessment a) => a.Clear.Where(c => !string.IsNullOrWhiteSpace(c.Why)).SelectMany(c => c.Parts);
    private static int Number(BackgroundPart p) => int.Parse(p.Id.AsSpan(1));

    /// <summary>"B4" or "B4-B9". Anything else covers nothing, so the part stays on the list.</summary>
    private static IEnumerable<int> Numbers(string ids)
    {
        var ends = ids.Split('-').Select(s => int.TryParse(s.Trim().TrimStart('B', 'b'), out var n) ? n : -1).ToArray();
        return ends is [var one] ? [one] : ends is [> 0 and var from, var to] && to >= from && to - from < 10000 ? Enumerable.Range(from, to - from + 1) : [];
    }

    private static void ReadType(TypeDefinition type, HashSet<(string, string, string)> parts)
    {
        var bases = BaseNames(type).ToList();
        if (!type.IsAbstract)
        {
            if (Bases.FirstOrDefault(b => bases.Contains(b.Base)) is { Base: not null } known) parts.Add((known.Kind, known.What, Name(type)));
            else if (bases.Contains("MBGameModel") || bases.Any(b => b.EndsWith("Model", StringComparison.Ordinal)) && !bases.Contains("ViewModel"))
                parts.Add((Model, "Replaces " + (bases.FirstOrDefault(b => b != "MBGameModel" && b.EndsWith("Model", StringComparison.Ordinal)) ?? "a game rule"), Name(type)));
        }
        if (bases.Contains("MBSubModuleBase"))
            foreach (var method in type.Methods.Where(m => m.IsVirtual && m.HasBody))
                if (SubModuleHooks.TryGetValue(method.Name, out var hook) && !OnlyCallsBase(method)) parts.Add((hook.Kind, hook.What, Name(type) + "::" + method.Name));
        if (bases.Contains("CampaignBehaviorBase") && type.Methods.FirstOrDefault(m => m.Name == "SyncData" && m.HasBody) is { } sync && !OnlyCallsBase(sync))
            parts.Add((Saved, "Keeps its own data in the save", Name(type) + "::SyncData"));

        ReadPatches(type, parts);
        foreach (var method in type.Methods.Where(m => m.HasBody)) ReadBody(type, method, parts);
    }

    private static void ReadPatches(TypeDefinition type, HashSet<(string, string, string)> parts)
    {
        var target = HarmonyTarget(type);
        foreach (var method in type.Methods)
            if (HarmonyTarget(method) is { Length: > 0 } own) parts.Add((Patch, "Changes " + Join(target, own), Name(type) + "::" + method.Name));
        if (HasHarmony(type) && type.Methods.All(m => HarmonyTarget(m).Length == 0))
            parts.Add((Patch, target.Length > 0 ? "Changes " + target : "Changes a method it picks while running", Name(type)));
    }

    private static void ReadBody(TypeDefinition type, MethodDefinition method, HashSet<(string, string, string)> parts)
    {
        string? pending = null;
        MethodReference? handler = null;
        foreach (var i in method.Body.Instructions)
        {
            if (i.OpCode.Code is Code.Ldftn or Code.Ldvirtftn) handler = i.Operand as MethodReference;
            if (i.OpCode.Code is not (Code.Call or Code.Callvirt or Code.Newobj) || i.Operand is not MethodReference call) continue;
            var on = call.DeclaringType.GetElementType().Name;
            if (on is "CampaignEvents" or "NavalDLCEvents" && call.Name.StartsWith("get_", StringComparison.Ordinal)) pending = call.Name[4..];
            else if (pending != null && call.Name.StartsWith("AddNonSerializedListener", StringComparison.Ordinal))
            {
                parts.Add((Event, pending + When(pending), Handler(type, method, handler)));
                pending = null;
                handler = null;
            }
            else if (on == "Harmony" && call.Name == "Patch") parts.Add((Patch, "Changes methods it picks while running", Outer(type) + "::" + Plain(method.Name)));
            else if (on is "Thread" or "Timer" && call.Name == ".ctor" || on == "Task" && call.Name is "Run" or "StartNew" || on is "Parallel" or "TWParallel" or "ThreadPool")
                parts.Add((Thread, "Uses " + on, Outer(type) + "::" + Plain(method.Name)));
        }
    }

    /// <summary>Where Coop runs the event, so the list says what to check. Read from Coop 0.1.9.</summary>
    private static string When(string name) =>
        name.StartsWith("OnNewGameCreated", StringComparison.Ordinal) || name.StartsWith("OnCharacterCreation", StringComparison.Ordinal) ? " (only when a world or character is made)"
        : name is "TickEvent" ? " (every frame)"
        : name is "HourlyTickEvent" or "DailyTickEvent" or "WeeklyTickEvent" ? " (also runs on players' games)"
        : name.Contains("Tick", StringComparison.Ordinal) && PerObject.Any(o => name.Contains(o, StringComparison.Ordinal)) ? " (server only)" : "";

    private static readonly string[] PerObject = ["Settlement", "Town", "Clan", "Party", "Hero"];

    private static void ReadFiles(string subModuleXml, HashSet<(string, string, string)> parts)
    {
        var root = Path.GetDirectoryName(subModuleXml)!;
        var doc = new XmlDocument { XmlResolver = null };
        try { doc.Load(subModuleXml); } catch (XmlException) { return; }
        foreach (XmlElement node in doc.SelectNodes("//Xmls/XmlNode/XmlName")!)
            parts.Add((Data, "Loads " + node.GetAttribute("id"), node.GetAttribute("path").Replace('\\', '/')));
        foreach (XmlElement node in doc.SelectNodes("//DependedModules/DependedModule")!)
            if (node.GetAttribute("Id") is { Length: > 0 } id && !OfficialModules.Contains(id))
                parts.Add((Needs, (node.GetAttribute("Optional").Equals("true", StringComparison.OrdinalIgnoreCase) ? "Can use " : "Requires ") + id, "SubModule.xml"));
        // A server loads its own bin and asset folders, never the client's.
        if (HasFiles(root, "bin", "Win64_Shipping_Client") && !HasFiles(root, "bin", "Win64_Shipping_Server")) parts.Add((Server, "Ships DLLs only in the client folder", "bin"));
        if (HasFiles(root, "AssetPackages") && !HasFiles(root, "DsAssetPackages")) parts.Add((Server, "Has assets a server can't load", "AssetPackages"));
        if (HasFiles(root, "Assets")) parts.Add((Server, "Has unpacked assets", "Assets"));
        var data = Path.Combine(root, "ModuleData");
        if (Directory.Exists(data))
            foreach (var file in Directory.EnumerateFiles(data, "*.xslt", SearchOption.AllDirectories))
                parts.Add((Data, "Rewrites the game's own data", Path.GetRelativePath(root, file).Replace('\\', '/')));
        if (HasFiles(data, "DistanceCaches")) parts.Add((World, "Has its own settlement distances", "ModuleData/DistanceCaches"));
        var scenes = Path.Combine(root, "SceneObj");
        if (Directory.Exists(scenes))
            foreach (var scene in Directory.EnumerateDirectories(scenes).Select(d => Path.GetFileName(d)!))
                parts.Add((World, scene.Equals("Main_map", StringComparison.OrdinalIgnoreCase) ? "Replaces the campaign map" : "Adds a scene", "SceneObj/" + scene));
    }

    private static readonly HashSet<string> OfficialModules = new(StringComparer.OrdinalIgnoreCase)
        { "Native", "SandBoxCore", "Sandbox", "StoryMode", "CustomBattle", "BirthAndDeath", "Multiplayer", "NavalDLC" };

    private static bool HasFiles(params string[] folder) =>
        Path.Combine(folder) is var path && Directory.Exists(path) && Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any();

    private static IEnumerable<string> BaseNames(TypeDefinition type)
    {
        for (var t = type.BaseType; t != null;)
        {
            yield return t.GetElementType().Name.Split('`')[0];
            TypeDefinition? resolved;
            try { resolved = t.Resolve(); } catch (AssemblyResolutionException) { yield break; }
            t = resolved?.BaseType;
        }
    }

    private static bool HasHarmony(ICustomAttributeProvider p) => p.CustomAttributes.Any(a => a.AttributeType.Name.StartsWith("HarmonyPatch", StringComparison.Ordinal));

    private static string HarmonyTarget(ICustomAttributeProvider provider)
    {
        string type = "", member = "";
        foreach (var a in provider.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch"))
        {
            IList<CustomAttributeArgument> arguments;
            try { arguments = a.ConstructorArguments; } catch (AssemblyResolutionException) { continue; }
            foreach (var argument in arguments)
            {
                if (argument.Value is TypeReference t) type = t.Name;
                else if (argument.Value is string s) member = s;
            }
        }
        return type.Length > 0 && member.Length > 0 ? type + "." + member : type + member;
    }

    private static string Join(string type, string member) => type.Length == 0 || member.Contains('.') ? member : type + "." + member;

    private static bool OnlyCallsBase(MethodDefinition method) =>
        method.Body.Instructions.All(i => i.OpCode.Code is Code.Nop or Code.Ret or Code.Ldarg_0 or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3 || i.OpCode.Code == Code.Call && i.Operand is MethodReference m && m.Name == method.Name);

    private static string Handler(TypeDefinition type, MethodDefinition registeredIn, MethodReference? handler) =>
        Outer(type) + "::" + (handler == null || handler.Name.StartsWith('<') ? Plain(registeredIn.Name) : handler.Name);

    /// <summary>The class a person would find in the code, for compiler-made lambda classes.</summary>
    private static string Outer(TypeDefinition type)
    {
        while (type.DeclaringType != null && type.Name.StartsWith('<')) type = type.DeclaringType;
        return Name(type);
    }

    private static string Plain(string method) => method.StartsWith('<') && method.IndexOf('>') is > 1 and var end ? method[1..end] : method;
    private static string Name(TypeDefinition type) => type.DeclaringType == null ? type.Name : Name(type.DeclaringType) + "+" + type.Name;
}
