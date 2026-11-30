namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Which way a mod's own kingdom decision types reach players, picked from what the running Coop has. Kept free of game
/// types so the choice is tested without the game; <see cref="ModKingdomDecisions"/> applies it.
/// </summary>
public static class ModKingdomDecisionsPolicy
{
    /// <summary>Coop 0.1.8 and later: the official way for a mod to sync its decision types.</summary>
    public const string RegistryType = "GameInterface.Services.Kingdoms.KingdomDecisionTypeRegistry";

    /// <summary>Coop 0.1.7: the server handler we patch, and the field that holds its converter.</summary>
    public const string LegacyHandlerType = "Coop.Core.Server.Services.Kingdoms.Handlers.ServerKingdomHandler";
    public const string LegacyHandlerMethod = "HandleLocalDecisionAdded";
    public const string LegacyConverterField = "kingdomDecisionDataConverter";

    /// <summary>The converter and its table of vanilla types (the same names in 0.1.7 and 0.1.8).</summary>
    public const string ConverterType = "GameInterface.Services.Kingdoms.KingdomDecisionDataConverter";
    public const string ConverterTable = "supportedConversions";

    public enum Hook
    {
        /// <summary>
        /// Coop has its own registry. A type nobody registered is decided by the server's AI and never sent, so lists
        /// stay in line; mods register their own (Bellum Civile's DecisionSync does). We patch nothing.
        /// </summary>
        Registry,

        /// <summary>Coop 0.1.7: patch its server handler and send the types it cannot convert ourselves.</summary>
        Legacy,

        /// <summary>Neither: Coop has changed shape again.</summary>
        Missing,
    }

    /// <param name="registryFound">Coop has <see cref="RegistryType"/>.</param>
    /// <param name="legacyFound">Coop has the 0.1.7 handler method, its converter field and the converter's table.</param>
    public static Hook Choose(bool registryFound, bool legacyFound) =>
        registryFound ? Hook.Registry : legacyFound ? Hook.Legacy : Hook.Missing;
}
