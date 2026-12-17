using Mono.Cecil;

namespace ModderLords.Foundry;

/// <summary>
/// Finds where a mod's DLLs no longer match the installed game, by reading only. It catches members that are gone and
/// classes that no longer fill in what the game requires of them: both stop a mod in single player too, and usually
/// mean an old download. Anything whose assembly is not on this PC is skipped, not reported.
/// </summary>
public static class GameCheck
{
    public static IReadOnlyList<string> Problems(IEnumerable<string> modDlls, IEnumerable<string> gameFolders)
    {
        using var resolver = new DefaultAssemblyResolver();
        foreach (var folder in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(folder);
        // The game's folders come first, so a mod that carries an old copy of a game DLL is still checked against the real one.
        foreach (var folder in gameFolders) resolver.AddSearchDirectory(folder);
        modDlls = modDlls.ToList();
        foreach (var folder in modDlls.Select(d => Path.GetDirectoryName(d)!).Distinct()) resolver.AddSearchDirectory(folder);

        var problems = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var dll in modDlls)
        {
            using var assembly = AssemblyDefinition.ReadAssembly(dll, new ReaderParameters { AssemblyResolver = resolver });
            var module = assembly.MainModule;
            foreach (var member in module.GetMemberReferences().Where(m => m.DeclaringType is not ArrayType && IsGame(m.DeclaringType)))
            {
                var type = Try(() => member.DeclaringType.Resolve(), out var skipped);
                if (skipped) continue;
                if (type == null) { problems.Add($"Uses {Short(member.DeclaringType)}, which the game no longer has."); continue; }
                var found = Try<IMemberDefinition>(() => member is MethodReference m ? m.Resolve() : ((FieldReference)member).Resolve(), out skipped);
                if (found == null && !skipped) problems.Add($"Uses {Short(member.DeclaringType)}.{member.Name}, which is gone or has changed.");
            }
            foreach (var type in module.GetTypes().Where(t => t.IsClass && !t.IsAbstract))
                foreach (var missing in Unfilled(type))
                    problems.Add($"{type.Name} doesn't fill in {Short(missing.DeclaringType)}.{missing.Name} the way the game now requires, so it can't load.");
        }
        return [.. problems];
    }

    /// <summary>Abstract game methods that a class, with everything it inherits, leaves without a body.</summary>
    private static IEnumerable<MethodDefinition> Unfilled(TypeDefinition type)
    {
        var chain = new List<TypeDefinition>();
        for (var t = type; t != null; t = t.BaseType == null ? null : Try(() => t.BaseType.Resolve(), out _))
        {
            chain.Add(t);
            if (t.BaseType == null) break;
        }
        // Without the whole chain there is no telling what is inherited.
        if (chain[^1].FullName != "System.Object") yield break;
        for (var i = 1; i < chain.Count; i++)
            foreach (var method in chain[i].Methods.Where(m => m.IsAbstract && IsGame(m.DeclaringType)))
                if (!chain.Take(i).Any(t => t.Methods.Any(m => m.IsVirtual && !m.IsAbstract && Fills(m, method)))) yield return method;
    }

    private static bool Fills(MethodDefinition candidate, MethodDefinition required)
    {
        if (candidate.Overrides.Any(o => o.Name == required.Name && o.Parameters.Count == required.Parameters.Count)) return true;
        if (candidate.Name != required.Name || candidate.Parameters.Count != required.Parameters.Count) return false;
        // A generic parameter is filled in by the subclass, so its name can't be compared.
        return candidate.Parameters.Zip(required.Parameters).All(p =>
            p.Second.ParameterType.ContainsGenericParameter || p.First.ParameterType.FullName == p.Second.ParameterType.FullName);
    }

    private static bool IsGame(TypeReference type)
    {
        type = type.GetElementType();
        while (type.DeclaringType != null) type = type.DeclaringType;
        var name = type.Scope switch { AssemblyNameReference a => a.Name, ModuleDefinition m => m.Assembly.Name.Name, _ => "" };
        return name.StartsWith("TaleWorlds.", StringComparison.Ordinal) || name is "SandBox" or "StoryMode" || name.StartsWith("SandBox.", StringComparison.Ordinal);
    }

    private static string Short(TypeReference type) => type.GetElementType().Name.Split('`')[0];

    private static T? Try<T>(Func<T?> read, out bool skipped) where T : class
    {
        skipped = false;
        try { return read(); }
        catch (AssemblyResolutionException) { skipped = true; return null; }
    }
}
