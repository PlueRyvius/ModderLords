using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mono.Cecil;
using ModderLords.Analysis;
using ModderLords.Operations;

namespace ModderLords.Foundry;

/// <summary>
/// Every type and member of one version of Coop or the game, each with a hash of its signature and body. It is saved per
/// version, so a check can still compare against a version that an update has since replaced on disk.
/// </summary>
public sealed class Surface
{
    public string Product { get; set; } = "";
    public string Version { get; set; } = "";
    /// <summary>Changes when the reader changes, so old snapshots are rebuilt or refused rather than misread.</summary>
    public int Format { get; set; } = CurrentFormat;
    public const int CurrentFormat = 1;
    /// <summary>Type full name to its base type's full name ("" when outside this product).</summary>
    public Dictionary<string, string> Types { get; set; } = new(StringComparer.Ordinal);
    /// <summary>"Type::Name(params)" or "Type::field" to a hash.</summary>
    public Dictionary<string, string> Members { get; set; } = new(StringComparer.Ordinal);

    private ILookup<string, string>? _byName;
    /// <summary>Every overload of "Type::Name".</summary>
    public IEnumerable<string> Overloads(string typeAndName) =>
        (_byName ??= Members.Keys.ToLookup(k => k.IndexOf('(') is var i and >= 0 ? k[..i] : k, StringComparer.Ordinal))[typeAndName];

    /// <summary>The key a member is found under, looking up through base types, or null.</summary>
    public string? Resolve(string type, string signature)
    {
        for (var depth = 0; type.Length > 0 && depth < 32; depth++)
        {
            if (Members.ContainsKey(type + "::" + signature)) return type + "::" + signature;
            if (!Types.TryGetValue(type, out type!)) return null;
        }
        return null;
    }

    public static Surface Read(string product, string version, IEnumerable<string> dlls, CancellationToken ct = default)
    {
        var surface = new Surface { Product = product, Version = version };
        foreach (var dll in dlls)
        {
            ct.ThrowIfCancellationRequested();
            AssemblyDefinition assembly;
            try { assembly = AssemblyDefinition.ReadAssembly(dll); }
            catch (BadImageFormatException) { continue; } // native
            using (assembly)
                foreach (var type in assembly.MainModule.GetTypes())
                {
                    if (type.Name == "<Module>" || IsGenerated(type)) continue;
                    var name = TypeName(type);
                    surface.Types[name] = type.BaseType is { } b ? TypeName(b) : "";
                    foreach (var field in type.Fields.Where(f => !f.Name.StartsWith('<')))
                        surface.Members[name + "::" + field.Name] = MethodSurface.Hash(Signature(field.FieldType) + (field.IsStatic ? " static" : ""))[..16];
                    foreach (var method in type.Methods.Where(m => !m.Name.StartsWith('<')))
                    {
                        var text = new StringBuilder();
                        Append(text, method, assembly.MainModule, []);
                        surface.Members[name + "::" + MethodSignature(method)] = MethodSurface.Hash(Stable(text.ToString()))[..16];
                    }
                }
        }
        return surface;
    }

    /// <summary>The method's text plus that of the lambdas and async state machines the compiler split out of it.</summary>
    private static void Append(StringBuilder text, MethodDefinition method, ModuleDefinition module, HashSet<MethodDefinition> seen)
    {
        if (!seen.Add(method) || seen.Count > 200) return;
        text.Append(CecilSurface.Canonicalize(method));
        if (!method.HasBody) return;
        foreach (var attribute in method.CustomAttributes.Where(a => a.AttributeType.Name.EndsWith("StateMachineAttribute", StringComparison.Ordinal)))
            if (attribute.ConstructorArguments.FirstOrDefault().Value is TypeReference machine && machine.Resolve() is { } m)
                foreach (var part in m.Methods.Where(x => x.Name == "MoveNext")) Append(text, part, module, seen);
        foreach (var called in method.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>())
        {
            if (!called.Name.StartsWith('<') && !called.DeclaringType.Name.StartsWith('<')) continue;
            if (called.DeclaringType.Scope != module && called.DeclaringType.Scope is not ModuleDefinition) continue;
            MethodDefinition? target;
            try { target = called.Resolve(); } catch (AssemblyResolutionException) { continue; }
            if (target != null && target.Module == module) Append(text, target, module, seen);
        }
    }

    private static bool IsGenerated(TypeDefinition type)
    {
        for (var t = type; t != null; t = t.DeclaringType) if (t.Name.StartsWith('<')) return true;
        return false;
    }

    /// <summary>Compiler-made names are numbered by position in the file, so adding one method renames its neighbours.</summary>
    private static string Stable(string canonical) => Regex.Replace(canonical, @"(?<=__|>d|>b|>g|\|)\d+(_\d+)*", "N");

    public static string TypeName(TypeReference type) => MethodSurface.NormalizeTypeName(type.GetElementType().FullName);

    /// <summary>The same spelling for a definition and for a reference to it, generic parameters included.</summary>
    public static string Signature(TypeReference type) => type switch
    {
        GenericParameter p => (p.Type == GenericParameterType.Method ? "!!" : "!") + p.Position,
        GenericInstanceType g => TypeName(g) + "<" + string.Join(",", g.GenericArguments.Select(Signature)) + ">",
        ArrayType a => Signature(a.ElementType) + "[" + new string(',', a.Rank - 1) + "]",
        ByReferenceType r => Signature(r.ElementType) + "&",
        PointerType p => Signature(p.ElementType) + "*",
        IModifierType m => Signature(m.ElementType),
        _ => TypeName(type),
    };

    public static string MethodSignature(MethodReference method) =>
        method.Name + "(" + string.Join(",", method.Parameters.Select(p => Signature(p.ParameterType))) + ")";

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var file = File.Create(path + ".tmp"))
        using (var zip = new GZipStream(file, CompressionLevel.Fastest))
            JsonSerializer.Serialize(zip, this);
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public static Surface? Load(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        var surface = JsonSerializer.Deserialize<Surface>(zip);
        return surface?.Format == CurrentFormat ? surface : null;
    }
}
