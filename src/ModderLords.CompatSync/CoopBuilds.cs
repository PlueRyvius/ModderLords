using System;
using System.Collections.Generic;
using System.Linq;

namespace ModderLords.CompatSync;

/// <summary>
/// Which build of the Coop adapter fits the Coop in this game. Coop moved its message types from Common.dll
/// (Common.Messaging, up to 0.1.9) to Coop.Api.dll (Coop.Api.Messaging) with no forwards, so one compiled adapter
/// cannot load on both. The same source is compiled twice, and this names the DLL to load by the types that are there,
/// never by Coop's version number. No game or Coop reference, so it is tested outside the game.
/// </summary>
public static class CoopBuilds
{
    /// <summary>Compiled against Coop 0.1.9 and earlier.</summary>
    public const string CommonAdapter = "ModderLords.CompatSync.Coop.dll";
    /// <summary>Compiled against a Coop with Coop.Api.dll.</summary>
    public const string ApiAdapter = "ModderLords.CompatSync.CoopApi.dll";

    public const string CommonNamespace = "Common.Messaging";
    public const string ApiNamespace = "Coop.Api.Messaging";

    /// <summary>The message types the adapter is compiled against; all of them moved together.</summary>
    public static readonly IReadOnlyList<string> MessageTypes = new[] { "IMessageBroker", "IMessage", "IHandler", "ICommand", "IEvent", "MessagePayload`1" };

    /// <summary>Coop's assemblies that must all be in the process before anything about it can be judged.</summary>
    public static readonly IReadOnlyList<string> RequiredAssemblies = new[] { "Common", "Coop.Core", "GameInterface" };

    public sealed class Choice
    {
        public Choice(string? adapter, string assembly, string ns, IReadOnlyList<string> missing)
        { Adapter = adapter; Assembly = assembly; Namespace = ns; Missing = missing; }

        /// <summary>The adapter DLL that fits, or null when neither does.</summary>
        public string? Adapter { get; }
        /// <summary>The Coop assembly and namespace its message types are in.</summary>
        public string Assembly { get; }
        public string Namespace { get; }
        /// <summary>The message types found in neither place; empty when an adapter fits.</summary>
        public IReadOnlyList<string> Missing { get; }
    }

    /// <summary>Whether Coop's own assemblies are loaded; false in single player, and before Coop has loaded.</summary>
    public static bool CoopLoaded(Func<string, bool> assemblyLoaded) => RequiredAssemblies.All(assemblyLoaded);

    /// <summary>Picks the adapter; <paramref name="hasType"/> answers whether an assembly (simple name) has a type (full name).</summary>
    public static Choice Pick(Func<string, string, bool> hasType)
    {
        var missing = Missing(hasType, "Coop.Api", ApiNamespace);
        if (missing.Count == 0) return new Choice(ApiAdapter, "Coop.Api", ApiNamespace, missing);
        var older = Missing(hasType, "Common", CommonNamespace);
        if (older.Count == 0) return new Choice(CommonAdapter, "Common", CommonNamespace, older);
        // Neither: report against the place that has more of them, which is the one Coop changed.
        return missing.Count < older.Count
            ? new Choice(null, "Coop.Api", ApiNamespace, missing)
            : new Choice(null, "Common", CommonNamespace, older);
    }

    private static IReadOnlyList<string> Missing(Func<string, string, bool> hasType, string assembly, string ns) =>
        MessageTypes.Where(t => !hasType(assembly, ns + "." + t)).ToList();
}
