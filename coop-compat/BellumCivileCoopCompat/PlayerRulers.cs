using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // Server: Bellum waits for a player ruler's own answer in the places it tells one apart by Hero.MainHero alone.
    //
    // Bellum 1.5.9 brought new business between realms: an exchange of prisoners, a client kingdom's union with its
    // overlord, fiefs demanded back after a civil war. Each asks "is this ruler the player?" and has its AI answer for
    // everyone else. On the server that was every real player: their captives were traded away and their realm absorbed
    // without a word. In the methods below that test now means "is this ruler any player?". Bellum then waits:
    // - an exchange is put to the ruler by Bellum's own standing question (Pollers), waits while they are away, and lapses at its deadline;
    // - a union goes to the vote only if the client's ruler was told of it in time, else it is dropped, as in single player;
    // - a demand for fiefs is put to the ruler by Restitution.
    public static class PlayerRulers
    {
        private const string B = "BellumCivile.Behaviors.";

        /// <summary>Methods of Bellum 1.5.9 and later; one an older Bellum lacks is not reported.</summary>
        public static readonly (string Type, string Method)[] Targets =
        {
            (B + "CourtAgendaBehavior", "AdvanceExchange"),
            (B + "CourtAgendaBehavior", "AdvanceClientMotion"),
            (B + "CivilWarResolutionBehavior", "IsPlayerRestitutionRuler"),
        };

        private static readonly MethodInfo MainHero = AccessTools.PropertyGetter(typeof(Hero), nameof(Hero.MainHero));
        private static int _count;

        public static void Install(Harmony harmony)
        {
            var done = new List<string>();
            var trouble = new List<string>();
            foreach (var (typeName, name) in Targets)
            {
                var type = AccessTools.TypeByName(typeName);
                var method = type == null ? null : AccessTools.DeclaredMethod(type, name);
                if (method == null) continue;
                _count = 0;
                harmony.Patch(method, transpiler: new HarmonyMethod(typeof(PlayerRulers), nameof(Transpiler)));
                (_count > 0 ? done : trouble).Add(name);
            }
            SubModule.Log(done.Count == 0 ? "Player rulers: this Bellum has no business that needs it."
                : "Player rulers: on the server, Bellum waits for a player ruler's own answer (" + string.Join(", ", done) + ").");
            if (trouble.Count > 0)
                SubModule.Log("Player rulers: the player test was not found in " + string.Join(", ", trouble) + ".");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            for (var i = 0; i + 1 < list.Count; i++)
                if (list[i].operand is MethodInfo called && called == MainHero && PlayerHouses.Ask(list, i, AccessTools.Method(typeof(PlayerRulers), nameof(IsPlayer))))
                    _count++;
            return list;
        }

        /// <summary>The game's own player, or on the server any player's hero.</summary>
        public static bool IsPlayer(Hero hero) => ReferenceEquals(hero, Hero.MainHero) || (hero != null && Coop.OnServer && Coop.IsPlayerHero(hero));
    }
}
