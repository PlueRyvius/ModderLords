using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Localization;

namespace BellumCivileCoopCompat
{
    // A player's PC: other players' heroes carry their feudal title in their name, as lords do and as the player's own does.
    //
    // Bellum leaves minor factions untitled "except the player's clan", and every player's clan is one (PlayerHouses). The
    // two methods that decide it keep "is this the player's clan?" in a local far from the IsMinorFaction read, so the scan
    // there does not reach them. They are rewritten on their own, and only count on a player's PC: the server's names stay
    // plain, as it writes them into messages to PCs.
    //
    // This module tells players' heroes apart by name between PCs (their ids differ), so it always uses the name without a
    // title: Plain.
    public static class Names
    {
        private static readonly MethodInfo PlayerClan = AccessTools.PropertyGetter(typeof(Clan), nameof(Clan.PlayerClan));
        private static readonly FieldInfo Raw = AccessTools.Field(typeof(Hero), "_name");
        private static int _count;

        private static readonly (string Type, string Method)[] Tests =
        {
            ("BellumCivile.Patches.FeudalTitleHeroNamePatch", "ShouldApplyTitlePrefix"),
            ("BellumCivile.FeudalTitleDisplayHelper", "IsEligibleStyledHero"),
        };

        public static void Install(Harmony harmony)
        {
            var missing = new List<string>();
            if (Raw == null || Raw.FieldType != typeof(TextObject)) missing.Add("Hero._name");
            foreach (var (typeName, name) in Tests)
            {
                var type = AccessTools.TypeByName(typeName);
                var method = type == null ? null : AccessTools.DeclaredMethod(type, name);
                _count = 0;
                if (method != null) harmony.Patch(method, transpiler: new HarmonyMethod(typeof(Names), nameof(Transpiler)));
                if (_count == 0) missing.Add(name);
            }
            SubModule.Log("Names: other players' titles show in their names on a player's PC.");
            if (missing.Count > 0) SubModule.Log("Names: not found in this Bellum version: " + string.Join(", ", missing));
        }

        /// <summary>The hero's own name, without the title Bellum puts before it; "" for none.</summary>
        public static string Plain(Hero hero)
        {
            if (hero == null) return "";
            var raw = Raw?.GetValue(hero) as TextObject;
            return (raw ?? hero.Name)?.ToString() ?? "";
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var list = instructions.ToList();
            for (var i = 0; i + 1 < list.Count; i++)
                if (list[i].operand is MethodInfo called && called == PlayerClan
                    && PlayerHouses.Ask(list, i, AccessTools.Method(typeof(Names), nameof(Titled)))) _count++;
            return list;
        }

        public static bool Titled(Clan clan) => Coop.OnPlayerPc ? PlayerHouses.IsHouse(clan) : ReferenceEquals(clan, Clan.PlayerClan);
    }
}
