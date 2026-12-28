using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace BellumCivileCoopCompat
{
    // A player's PC: why a lord thinks of the player as they do.
    //
    // The relation itself is Coop's to sync. Bellum's reasons for it (what was done, how much it still counts, until when)
    // are records in DynamicRelationBehavior, thousands of them, made on the server; a PC had those from when it joined.
    // The server sends each player the records of their own hero and house with its state (StateMirror), and their PC puts
    // them in place of its own ones for that hero and house. The rest of the behaviour stays the PC's.
    internal static class Relations
    {
        private const string Behaviour = "BellumCivile.Behaviors.DynamicRelationBehavior";

        public static byte[] Write(Hero hero)
        {
            var records = Records(out _);
            if (records == null || hero == null) return null;
            var mine = (IList)Activator.CreateInstance(records.GetType());
            foreach (var record in records)
                if (Concerns(record, hero)) mine.Add(record);
            return StateMirror.EncodeObject(mine);
        }

        public static void Read(byte[] bytes)
        {
            var records = Records(out var behaviour);
            if (records == null || !(StateMirror.DecodeObject(bytes) is IList mine)) return;
            var hero = Hero.MainHero;
            for (var i = records.Count - 1; i >= 0; i--)
                if (records[i] == null || Concerns(records[i], hero)) records.RemoveAt(i);
            foreach (var record in mine) records.Add(record);
            AccessTools.Method(behaviour.GetType(), "RebuildMemoryIndexes")?.Invoke(behaviour, null);
        }

        private static IList Records(out object behaviour)
        {
            behaviour = RemoteCalls.Behaviour(Behaviour);
            return behaviour == null ? null : AccessTools.Field(behaviour.GetType(), "_relationMemories")?.GetValue(behaviour) as IList;
        }

        private static bool Concerns(object record, Hero hero)
        {
            if (record == null || hero == null) return false;
            var first = News.Get(record, "FirstId") as string;
            var second = News.Get(record, "SecondId") as string;
            bool Is(string id) => !string.IsNullOrEmpty(id) && (first == id || second == id);
            return Is(hero.StringId) || Is(hero.Clan?.StringId);
        }
    }
}
