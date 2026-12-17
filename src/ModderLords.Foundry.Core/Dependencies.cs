using Mono.Cecil;
using Mono.Cecil.Cil;

namespace ModderLords.Foundry;

public enum UseKind { Called, ByName }

/// <summary>One type or member of Coop (or the game) that a mod relies on. An empty Member means the type itself.</summary>
public sealed record Dependency(UseKind Kind, string Type, string Member)
{
    public string Display => Member.Length == 0 ? Type : Type + "::" + Member;
}

/// <summary>
/// Reads what a mod relies on from its compiled DLLs. Compiled references are exact. Members found by name at run time
/// are matched from the text in the same class: a Coop type's full name, then the names of that type's members.
/// Reliance on behaviour (timing, id formats) leaves no trace in a DLL, so it can never appear here.
/// </summary>
public static class DependencyReader
{
    public static IReadOnlySet<Dependency> Read(IEnumerable<string> modDlls, IReadOnlySet<string> productAssemblies, IEnumerable<string> searchFolders, params Surface[] surfaces)
    {
        // Harmony attributes with an enum in them can only be read when Harmony itself is found.
        using var resolver = new DefaultAssemblyResolver();
        foreach (var folder in searchFolders) resolver.AddSearchDirectory(folder);
        modDlls = modDlls.ToList();
        foreach (var folder in modDlls.Select(d => Path.GetDirectoryName(d)!).Distinct()) resolver.AddSearchDirectory(folder);
        var found = new HashSet<Dependency>();
        foreach (var dll in modDlls)
        {
            AssemblyDefinition assembly;
            try { assembly = AssemblyDefinition.ReadAssembly(dll, new ReaderParameters { AssemblyResolver = resolver }); }
            catch (BadImageFormatException) { continue; }
            using (assembly)
            {
                var module = assembly.MainModule;
                foreach (var type in module.GetTypeReferences().Where(InProduct))
                    found.Add(new(UseKind.Called, Surface.TypeName(type), ""));
                foreach (var member in module.GetMemberReferences().Where(m => InProduct(m.DeclaringType)))
                {
                    var type = Surface.TypeName(member.DeclaringType);
                    if (member is MethodReference method) found.Add(new(UseKind.Called, type, Surface.MethodSignature(method)));
                    else if (member is FieldReference field) found.Add(new(UseKind.Called, type, field.Name));
                }
                foreach (var top in module.Types) ReadNames(top, surfaces, found);
            }
        }
        return found;

        bool InProduct(TypeReference type)
        {
            type = type.GetElementType();
            while (type.DeclaringType != null) type = type.DeclaringType;
            return type.Scope is AssemblyNameReference a && productAssemblies.Contains(a.Name);
        }
    }

    private static void ReadNames(TypeDefinition top, Surface[] surfaces, HashSet<Dependency> found)
    {
        var strings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in Nested(top))
        {
            foreach (var method in type.Methods)
            {
                if (method.HasBody)
                    foreach (var i in method.Body.Instructions)
                        if (i.OpCode.Code == Code.Ldstr) strings.Add((string)i.Operand);
                AddAttributes(method);
            }
            AddAttributes(type);
        }
        var types = strings.Select(s => s.Split(',')[0].Trim().Replace('/', '+'))
            .Where(s => s.Contains('.') && surfaces.Any(x => x.Types.ContainsKey(s))).ToHashSet(StringComparer.Ordinal);
        foreach (var type in types)
        {
            found.Add(new(UseKind.ByName, type, ""));
            foreach (var name in strings.Where(s => s.Length > 1))
                foreach (var candidate in new[] { name, "get_" + name, "set_" + name })
                    if (surfaces.Any(x => x.Overloads(type + "::" + candidate).Any())) found.Add(new(UseKind.ByName, type, candidate));
        }

        void AddAttributes(ICustomAttributeProvider provider)
        {
            foreach (var argument in provider.CustomAttributes.Where(a => a.AttributeType.Name.StartsWith("HarmonyPatch", StringComparison.Ordinal)).SelectMany(a => a.ConstructorArguments))
            {
                if (argument.Value is string s) strings.Add(s);
                if (argument.Value is TypeReference t) strings.Add(Surface.TypeName(t));
            }
        }
    }

    private static IEnumerable<TypeDefinition> Nested(TypeDefinition type) => type.NestedTypes.SelectMany(Nested).Prepend(type);
}

public enum Change { Same, Changed, Missing }

public sealed record DependencyChange(Dependency Dependency, Change Change);

/// <summary>The outcome for one mod between two versions.</summary>
public sealed record UpdateCheck(IReadOnlyList<DependencyChange> Items, int Unresolved)
{
    public IEnumerable<DependencyChange> Missing => Items.Where(i => i.Change == Change.Missing);
    public IEnumerable<DependencyChange> Changed => Items.Where(i => i.Change == Change.Changed);
    /// <summary>A missing compiled reference will fail. A missing name may be one of several the mod tries in turn.</summary>
    public bool WillBreak => Missing.Any(m => m.Dependency.Kind == UseKind.Called);

    public static UpdateCheck Compare(IEnumerable<Dependency> dependencies, Surface from, Surface to)
    {
        var items = new List<DependencyChange>();
        var unresolved = 0;
        foreach (var d in dependencies.OrderBy(d => d.Display, StringComparer.Ordinal))
        {
            var before = Hashes(from, d);
            var after = Hashes(to, d);
            if (before == null && after == null) { unresolved++; continue; }
            // Missing from the old version and present in the new one: the mod was already built for the new one.
            if (before == null) { items.Add(new(d, Change.Same)); continue; }
            items.Add(new(d, after == null ? Change.Missing : before == after ? Change.Same : Change.Changed));
        }
        return new(items, unresolved);
    }

    private static string? Hashes(Surface surface, Dependency d)
    {
        if (d.Member.Length == 0) return surface.Types.ContainsKey(d.Type) ? "type" : null;
        if (d.Kind == UseKind.Called) return surface.Resolve(d.Type, d.Member) is { } key ? surface.Members[key] : null;
        var all = surface.Overloads(d.Type + "::" + d.Member).Order(StringComparer.Ordinal).Select(k => k + surface.Members[k]).ToList();
        return all.Count == 0 ? null : string.Join("|", all);
    }
}
