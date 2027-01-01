using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using ModderLords.Testing;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;

namespace ModderLords.Tests.Fourberie;

/// <summary>
/// Fourberie and ModderLords' co-op layer for it (src/ModderLords.CompatSync.Coop/Fourberie), by reflection only, so
/// this DLL builds without either. A name that moved fails the step that needs it, saying which.
/// </summary>
internal static class Layer
{
    internal const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    internal const string Tag = "Fourberie layer: ";
    private const string Adapter = "ModderLords.CompatSync.Coop";

    private static Assembly Loaded(string name) =>
        AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic && a.GetName().Name == name)
        ?? throw new StepFailedException(name + " is not loaded in this game");

    internal static Assembly Mod => Loaded("Fourberie");

    /// <summary>A type of the layer, by its name in the Fourberie namespace (or a full name).</summary>
    internal static Type Of(string name) =>
        Loaded(Adapter).GetType(name.Contains(".") ? name : Adapter + ".Fourberie." + name, false) ?? throw new StepFailedException("the layer has no type " + name);

    internal static object? Call(string type, string method, params object?[] args)
    {
        var m = Of(type).GetMethods(Any).FirstOrDefault(x => x.Name == method && x.GetParameters().Length == args.Length)
            ?? throw new StepFailedException($"the layer has no {type}.{method} with {args.Length} parameter(s)");
        try { return m.Invoke(null, args); }
        catch (TargetInvocationException ex) { throw new StepFailedException($"{type}.{method} threw: {ex.GetBaseException()}"); }
    }

    internal static object? Property(string type, string name) =>
        (Of(type).GetProperty(name, Any) ?? throw new StepFailedException($"the layer has no {type}.{name}")).GetValue(null);

    internal static string Summary() => Call("FourberieLayer", "Summary") as string ?? "";

    /// <summary>Runs as this player with their book in Fourberie's statics, the way the layer runs Fourberie's own code (FbBooks.Enter).</summary>
    internal static IDisposable EnterBook(Hero hero) =>
        Call("FbBooks", "Enter", hero, hero.PartyBelongedTo) as IDisposable ?? throw new StepFailedException("the books are not ready");

    /// <summary>Runs as this player with no book entered, the way Coop asks things for a player (ServerRelay.PlayerScope).</summary>
    internal static IDisposable StandIn(Hero hero)
    {
        var type = Of(Adapter + ".ServerRelay").GetNestedType("PlayerScope", BindingFlags.NonPublic | BindingFlags.Public)
            ?? throw new StepFailedException("the layer has no ServerRelay.PlayerScope");
        return (IDisposable)Activator.CreateInstance(type, hero, hero.PartyBelongedTo);
    }

    // ---- a player's book -------------------------------------------------------------------------------------------

    private static FieldInfo Static(string field) =>
        Mod.GetType("Fourberie.FourberieBehavior", true).GetField(field, Any) ?? throw new StepFailedException("FourberieBehavior has no " + field);

    /// <summary>A field of the player's book: the server's stored copy, or on a player's game Fourberie's own static.</summary>
    internal static object? Book(StepContext ctx, string field) =>
        ctx.IsServer ? Call("FbBooks", "Peek", HeroNames.Single(ctx.Arg("heroName")).StringId, field) : Static(field).GetValue(null);

    internal static object? Live(string field) => Static(field).GetValue(null);

    internal static object KeyFor(IDictionary rows, string key) =>
        rows.GetType().GetGenericArguments()[0] == typeof(int) ? int.Parse(key) : (object)key;

    internal static string Describe(object? value, string? key)
    {
        switch (value)
        {
            case null: return "none";
            case IDictionary rows when key != null:
                var k = KeyFor(rows, key);
                return rows.Contains(k) ? Plain(rows[k]) : "none";
            case IDictionary rows: return rows.Count.ToString();
            case IList list when key != null: return list.Cast<object?>().Count(x => Plain(x) == key).ToString();
            case IList list: return list.Count.ToString();
            default: return Plain(value);
        }
    }

    private static string Plain(object? value) => value switch
    {
        null => "none",
        TaleWorlds.ObjectSystem.MBObjectBase o => o.StringId,
        _ => value.ToString() ?? "",
    };

    // ---- logs ------------------------------------------------------------------------------------------------------

    /// <summary>This side's own ModderLords.Compat log, every line since this process started.</summary>
    internal static List<string> CompatLog() => Lines(ModderLords.CompatSync.Log.SideFilePath("ModderLords.Compat-", ".log"));

    /// <summary>The game's own log of this process (rgl_log_PID.txt).</summary>
    internal static List<string> GameLog() => Lines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Mount and Blade II Bannerlord", "logs", "rgl_log_" + Process.GetCurrentProcess().Id + ".txt"));

    private static List<string> Lines(string? path)
    {
        var lines = new List<string>();
        if (path == null || !File.Exists(path)) return lines;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines;
    }
}
