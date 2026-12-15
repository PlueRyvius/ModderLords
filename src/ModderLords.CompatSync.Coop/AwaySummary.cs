using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GameInterface;
using GameInterface.Services.ObjectManager;
using GameInterface.Services.Players;
using ModderLords.CompatSync;
using Newtonsoft.Json;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;
using TaleWorlds.CampaignSystem.Election;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.CampaignSystem.Siege;
using TaleWorlds.Core;
using TaleWorlds.Library;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// <see cref="ModderLordsSettings.AwaySummary"/>. Server: while a player is offline, the campaign events that concern
/// them (their fiefs, wars and peace of their kingdom or clan, its votes and ruler, births, deaths, marriages and
/// captivity in their family and clan, sieges, raids, lost caravans) are written down as lines with the in-game date.
/// When the player's game is back on the map it asks for them (<see cref="Messages.NetworkRequestAwaySummary"/>) and
/// shows them in one pop-up, newest first, after how long they were away; the server forgets them once the game says the
/// pop-up is up. A player away for a day or more with nothing to tell gets the pop-up too, saying nothing affected them.
/// <para>The lines are kept in a file under the server's user folder, one per campaign (its unique id), so a restart
/// keeps them. A player offline when the server starts is counted as away from then.</para>
/// </summary>
public static class AwaySummary
{
    private sealed class Away
    {
        /// <summary>CampaignTime.Now in days when the player was first seen offline.</summary>
        public double SinceDays { get; set; }
        /// <summary>Oldest first.</summary>
        public List<string> Lines { get; set; } = new List<string>();
    }

    private sealed class SavedFile
    {
        public Dictionary<string, Away> Players { get; set; } = new Dictionary<string, Away>();
    }

    private static Dictionary<string, Away> _away = new Dictionary<string, Away>();
    /// <summary>Offline players' heroes at the last tick, by Coop controller id.</summary>
    private static Dictionary<string, Hero> _offline = new Dictionary<string, Hero>();
    /// <summary>When each player with a summary was first seen back online (real time; not saved).</summary>
    private static Dictionary<string, DateTime> _backAt = new Dictionary<string, DateTime>();
    /// <summary>
    /// How long a summary with nothing in it is kept for a player who is back, for their game to ask for it. One whose
    /// game never asks (the setting off, or a game without the adapter) must not date their next absence from this one.
    /// </summary>
    private static readonly TimeSpan EmptyKeptFor = TimeSpan.FromMinutes(10);
    /// <summary>A summary with nothing in it is shown only after this long away (in-game days): not after a dropped connection.</summary>
    internal const double EmptyShownAfterDays = 1;
    private static Campaign? _campaign;
    private static string? _file;
    private static bool _dirty;
    private static readonly object Listener = new object();

    // ---- server ------------------------------------------------------------------------------------------------

    /// <summary>From the adapter tick, on both sides: the server tracks who is away; a player's game shows a summary it received.</summary>
    public static void Tick()
    {
        bool client;
        try { client = Common.ModInformation.IsClient; } catch { return; }
        if (client) { ClientTick(); return; }

        var campaign = Campaign.Current;
        if (campaign is null) { _campaign = null; _offline = new Dictionary<string, Hero>(); return; }
        if (!ReferenceEquals(campaign, _campaign))
        {
            _campaign = campaign;
            _file = FileFor(campaign);
            _away = Load(_file);
            _offline = new Dictionary<string, Hero>();
            Wire();
            Log.Info($"away summary: watching; {_away.Count} player(s) with a summary kept from before");
        }

        var now = CampaignTime.Now.ToDays;
        var offline = new Dictionary<string, Hero>();
        if (ContainerProvider.TryResolve<IPlayerManager>(out var players) && ContainerProvider.TryResolve<IObjectManager>(out var objects))
            foreach (var p in players.Players.ToList())
            {
                if (!objects.TryGetObject<Hero>(p.HeroId, out var hero) || hero is null) continue;
                var online = players.TryGetPeer(p.ControllerId, out var peer) && peer is not null && players.IsConnected(p);
                if (online)
                {
                    if (!_away.TryGetValue(p.ControllerId, out var a)) { _backAt.Remove(p.ControllerId); continue; }
                    var nowUtc = DateTime.UtcNow;
                    if (!_backAt.TryGetValue(p.ControllerId, out var back)) _backAt[p.ControllerId] = back = nowUtc;
                    // Back with nothing to tell, and their game has had its chance to ask: nothing to keep.
                    if (a.Lines.Count == 0 && nowUtc - back > EmptyKeptFor) { _away.Remove(p.ControllerId); _backAt.Remove(p.ControllerId); _dirty = true; }
                    continue;
                }
                _backAt.Remove(p.ControllerId);
                offline[p.ControllerId] = hero;
                if (!_away.ContainsKey(p.ControllerId)) { _away[p.ControllerId] = new Away { SinceDays = now }; _dirty = true; }
            }
        _offline = offline;
        if (_dirty) Save();
    }

    /// <summary>
    /// The summary for a player who is back, or null when there is none to show: never away, or away for less than
    /// <see cref="EmptyShownAfterDays"/> with nothing to tell. Kept until <see cref="Shown"/>.
    /// </summary>
    internal static (float Days, List<string> Lines)? For(string controllerId)
    {
        if (!ModderLordsSettings.AwaySummary || !_away.TryGetValue(controllerId, out var away)) return null;
        var days = (float)Math.Max(0, CampaignTime.Now.ToDays - away.SinceDays);
        if (away.Lines.Count == 0 && days < EmptyShownAfterDays)
        {
            // Nothing to tell after a short absence: forget it now, so the next one is counted from when it starts.
            _away.Remove(controllerId); _backAt.Remove(controllerId); _dirty = true; Save();
            return null;
        }
        return (days, Enumerable.Reverse(away.Lines).ToList());
    }

    /// <summary>The player's game shows the summary: forget it.</summary>
    internal static void Shown(string controllerId)
    {
        _backAt.Remove(controllerId);
        if (_away.Remove(controllerId)) { _dirty = true; Save(); }
    }

    private static void Wire()
    {
        // Each on its own: an event this game version lacks or changed must not stop the others.
        void On(string name, Action add)
        {
            try { add(); }
            catch (Exception ex) { Log.Warn($"away summary: cannot listen to {name}: {ex.GetBaseException().Message}"); }
        }
        On("settlement owner", () => CampaignEvents.OnSettlementOwnerChangedEvent.AddNonSerializedListener(Listener, OwnerChanged));
        On("war", () => CampaignEvents.WarDeclared.AddNonSerializedListener(Listener, (a, b, _) => War(a, b)));
        On("peace", () => CampaignEvents.MakePeace.AddNonSerializedListener(Listener, (a, b, _) => Peace(a, b)));
        On("kingdom decision", () => CampaignEvents.KingdomDecisionConcluded.AddNonSerializedListener(Listener, (d, o, _) => Decision(d, o)));
        On("clan changed kingdom", () => CampaignEvents.OnClanChangedKingdomEvent.AddNonSerializedListener(Listener, (c, o, n, _, _) => ClanKingdom(c, o, n)));
        On("ruling clan", () => CampaignEvents.RulingClanChanged.AddNonSerializedListener(Listener, RulingClan));
        On("hero killed", () => CampaignEvents.HeroKilledEvent.AddNonSerializedListener(Listener, (v, k, d, _) => Killed(v, k, d)));
        On("birth", () => CampaignEvents.OnGivenBirthEvent.AddNonSerializedListener(Listener, Birth));
        On("marriage", () => CampaignEvents.BeforeHeroesMarried.AddNonSerializedListener(Listener, (a, b, _) => Married(a, b)));
        On("prisoner taken", () => CampaignEvents.HeroPrisonerTaken.AddNonSerializedListener(Listener, Captured));
        On("prisoner released", () => CampaignEvents.HeroPrisonerReleased.AddNonSerializedListener(Listener, (h, _, _, d, _) => Released(h, d)));
        On("siege", () => CampaignEvents.OnSiegeEventStartedEvent.AddNonSerializedListener(Listener, Siege));
        On("village looted", () => CampaignEvents.VillageLooted.AddNonSerializedListener(Listener, Looted));
        On("party destroyed", () => CampaignEvents.MobilePartyDestroyed.AddNonSerializedListener(Listener, PartyDestroyed));
    }

    /// <summary>Adds a line for each offline player <paramref name="line"/> has one for (their hero; null = none).</summary>
    private static void Note(Func<Hero, string?> line)
    {
        if (!ModderLordsSettings.AwaySummary || _offline.Count == 0) return;
        string date;
        try { date = CampaignTime.Now.ToString(); } catch { date = ""; }
        foreach (var pair in _offline)
        {
            string? text;
            try { text = line(pair.Value); }
            catch (Exception ex) { Log.Warn("away summary: a line failed: " + ex.GetBaseException().Message); continue; }
            if (string.IsNullOrWhiteSpace(text) || !_away.TryGetValue(pair.Key, out var away)) continue;
            away.Lines.Add(date.Length > 0 ? date + ": " + text : text!);
            _dirty = true;
        }
    }

    // ---- what is written down ---------------------------------------------------------------------------------

    private static string N(object? named) => named switch
    {
        null => "someone",
        Hero h => h.Name?.ToString() ?? h.StringId,
        Clan c => c.Name?.ToString() ?? c.StringId,
        Kingdom k => k.Name?.ToString() ?? k.StringId,
        Settlement s => s.Name?.ToString() ?? s.StringId,
        IFaction f => f.Name?.ToString() ?? f.StringId,
        PartyBase p => p.Name?.ToString() ?? "a party",
        MobileParty m => m.Name?.ToString() ?? m.StringId,
        _ => named.ToString(),
    };

    /// <summary>The player's kingdom, else their clan: the side wars and peace are made by.</summary>
    private static IFaction? Side(Hero h) => (IFaction?)h.Clan?.Kingdom ?? h.Clan;

    /// <summary>How the player knows <paramref name="x"/>, or null when it is none of their business.</summary>
    private static string? Who(Hero x, Hero h)
    {
        if (x == null) return null;
        if (x == h) return "You";
        if (x == h.Spouse) return "Your spouse " + N(x);
        if (h.Children.Contains(x)) return "Your child " + N(x);
        if (x == h.Father) return "Your father " + N(x);
        if (x == h.Mother) return "Your mother " + N(x);
        if (h.Siblings.Contains(x)) return (x.IsFemale ? "Your sister " : "Your brother ") + N(x);
        if (h.Clan != null && x.Clan == h.Clan) return (x.IsPlayerCompanion || x.CompanionOf == h.Clan ? "Your companion " : "Your clan's ") + N(x);
        return null;
    }

    private static string Was(string who) => who == "You" ? "were" : "was";

    private static void OwnerChanged(Settlement s, bool openToClaim, Hero newOwner, Hero oldOwner, Hero capturer,
        ChangeOwnerOfSettlementAction.ChangeOwnerOfSettlementDetail detail)
    {
        if (s == null || !(s.IsTown || s.IsCastle)) return;
        Note(h =>
        {
            var clan = h.Clan;
            if (clan == null) return null;
            var lost = oldOwner?.Clan == clan;
            var won = newOwner?.Clan == clan;
            if (lost && !won) return $"Your clan lost {N(s)} to {N(newOwner?.Clan)}" + (newOwner?.Clan?.Kingdom is { } k ? $" ({N(k)})" : "") + ".";
            if (won && !lost) return $"Your clan now holds {N(s)}" + (oldOwner?.Clan is { } from ? $", taken from {N(from)}." : ".");
            var kingdom = clan.Kingdom;
            if (kingdom == null) return null;
            var wasOurs = oldOwner?.Clan?.Kingdom == kingdom;
            var isOurs = newOwner?.Clan?.Kingdom == kingdom;
            if (wasOurs && !isOurs) return $"{N(kingdom)} lost {N(s)} to {N(newOwner?.MapFaction)}.";
            if (isOurs && !wasOurs) return $"{N(kingdom)} took {N(s)} from {N(oldOwner?.MapFaction)}; it went to {N(newOwner?.Clan)}.";
            if (wasOurs && isOurs) return $"{N(s)} passed from {N(oldOwner?.Clan)} to {N(newOwner?.Clan)}.";
            return null;
        });
    }

    private static void War(IFaction a, IFaction b) => Note(h =>
    {
        var side = Side(h);
        return side != null && (a == side || b == side) ? $"{N(a)} declared war on {N(b)}." : null;
    });

    private static void Peace(IFaction a, IFaction b) => Note(h =>
    {
        var side = Side(h);
        return side != null && (a == side || b == side) ? $"{N(a)} and {N(b)} made peace." : null;
    });

    private static void Decision(KingdomDecision decision, DecisionOutcome outcome) => Note(h =>
    {
        var kingdom = h.Clan?.Kingdom;
        if (kingdom == null || decision?.Kingdom != kingdom) return null;
        var title = decision.GetGeneralTitle()?.ToString();
        var chosen = outcome?.GetDecisionTitle()?.ToString();
        return $"{N(kingdom)} voted" + (string.IsNullOrWhiteSpace(title) ? "" : $" on \"{title}\"") + (string.IsNullOrWhiteSpace(chosen) ? "." : $": {chosen}.");
    });

    private static void ClanKingdom(Clan clan, Kingdom? oldKingdom, Kingdom? newKingdom) => Note(h =>
    {
        var mine = h.Clan;
        if (mine == null || clan == null) return null;
        if (clan == mine)
        {
            if (newKingdom == null) return $"Your clan left {N(oldKingdom)}.";
            if (oldKingdom == null) return $"Your clan joined {N(newKingdom)}.";
            return $"Your clan moved from {N(oldKingdom)} to {N(newKingdom)}.";
        }
        var kingdom = mine.Kingdom;
        if (kingdom == null) return null;
        if (newKingdom == kingdom) return $"{N(clan)} joined {N(kingdom)}.";
        if (oldKingdom == kingdom) return $"{N(clan)} left {N(kingdom)}" + (newKingdom != null ? $" for {N(newKingdom)}." : ".");
        return null;
    });

    private static void RulingClan(Kingdom kingdom, Clan clan) => Note(h =>
        kingdom != null && kingdom == h.Clan?.Kingdom ? $"{N(clan?.Leader)} of {N(clan)} now rules {N(kingdom)}." : null);

    private static void Killed(Hero victim, Hero killer, KillCharacterAction.KillCharacterActionDetail detail) => Note(h =>
    {
        if (Who(victim, h) is not { } who || who == "You") return null;
        var how = detail switch
        {
            KillCharacterAction.KillCharacterActionDetail.DiedOfOldAge => " of old age",
            KillCharacterAction.KillCharacterActionDetail.DiedInBattle => " in battle",
            KillCharacterAction.KillCharacterActionDetail.DiedInLabor => " in childbirth",
            KillCharacterAction.KillCharacterActionDetail.Executed or KillCharacterAction.KillCharacterActionDetail.ExecutionAfterMapEvent => ", executed",
            KillCharacterAction.KillCharacterActionDetail.Murdered => ", murdered",
            _ => "",
        };
        var by = killer != null && killer != victim ? $" (by {N(killer)})" : "";
        return $"{who} died{how}{by}.";
    });

    private static void Birth(Hero mother, List<Hero> children, int stillborn) => Note(h =>
    {
        var related = Who(mother, h) != null || (mother?.Spouse is { } father && Who(father, h) != null);
        if (!related) return null;
        var who = Who(mother!, h) ?? N(mother);
        var born = children == null || children.Count == 0 ? "" : " to " + string.Join(" and ", children.Select(N));
        var lost = stillborn > 0 ? (born.Length > 0 ? $"; {stillborn} stillborn" : $" to {stillborn} stillborn") : "";
        return (who == "You" ? "You gave" : who + " gave") + $" birth{born}{lost}.";
    });

    private static void Married(Hero a, Hero b) => Note(h =>
    {
        var who = Who(a, h) ?? (Who(b, h) is { } other ? other : null);
        if (who == null) return null;
        var partner = Who(a, h) != null ? b : a;
        return $"{who} married {N(partner)}.";
    });

    private static void Captured(PartyBase capturer, Hero prisoner) => Note(h =>
        Who(prisoner, h) is { } who ? $"{who} {Was(who)} taken prisoner by {N(capturer?.MapFaction ?? (object?)capturer)}." : null);

    private static void Released(Hero prisoner, EndCaptivityDetail detail) => Note(h =>
    {
        if (Who(prisoner, h) is not { } who) return null;
        return detail switch
        {
            EndCaptivityDetail.ReleasedAfterEscape => $"{who} escaped captivity.",
            EndCaptivityDetail.Ransom => $"{who} {Was(who)} ransomed.",
            EndCaptivityDetail.Death => null,
            _ => $"{who} {Was(who)} released from captivity.",
        };
    });

    private static void Siege(SiegeEvent siege) => Note(h =>
    {
        var s = siege?.BesiegedSettlement;
        var clan = h.Clan;
        if (s == null || clan == null) return null;
        var by = N(siege!.BesiegerCamp?.LeaderParty?.MapFaction);
        if (s.OwnerClan == clan) return $"{by} besieged your {N(s)}.";
        if (clan.Kingdom != null && s.MapFaction == clan.Kingdom) return $"{by} besieged {N(s)} of {N(clan.Kingdom)}.";
        return null;
    });

    private static void Looted(Village village) => Note(h =>
        village?.Settlement?.OwnerClan is { } owner && owner == h.Clan ? $"Your village {N(village.Settlement)} was raided." : null);

    private static void PartyDestroyed(MobileParty party, PartyBase destroyer) => Note(h =>
        party != null && party.IsCaravan && h.Clan != null && party.ActualClan == h.Clan
            ? $"Your caravan {N(party)} was destroyed" + (destroyer != null ? $" by {N(destroyer)}." : ".")
            : null);

    // ---- the file ---------------------------------------------------------------------------------------------

    private static string? FileFor(Campaign campaign)
    {
        var dir = Environment.GetEnvironmentVariable("BANNERLORD_USER_DIR");
        var id = campaign.UniqueGameId;
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(id)) return null;
        var safe = new string(id.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray());
        return Path.Combine(dir, "ModderLords", "away", safe + ".json");
    }

    private static Dictionary<string, Away> Load(string? file)
    {
        try
        {
            if (file != null && File.Exists(file))
                return JsonConvert.DeserializeObject<SavedFile>(File.ReadAllText(file))?.Players ?? new Dictionary<string, Away>();
        }
        catch (Exception ex) { Log.Warn("away summary: could not read " + file + ": " + ex.GetBaseException().Message); }
        return new Dictionary<string, Away>();
    }

    private static void Save()
    {
        _dirty = false;
        if (_file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(new SavedFile { Players = _away }, Formatting.Indented));
            if (File.Exists(_file)) File.Delete(_file);
            File.Move(tmp, _file);
        }
        catch (Exception ex) { Log.Warn("away summary: could not write " + _file + ": " + ex.GetBaseException().Message); }
    }

    // ---- the player's game ------------------------------------------------------------------------------------

    /// <summary>Set from the network thread, taken on the game thread: one reference, so it is never seen half-written.</summary>
    private static volatile Tuple<float, List<string>>? _pending;
    /// <summary>Set by the client handler: tells the server the pop-up is up.</summary>
    internal static Action? SendShown;

    /// <summary>A player's game: the summary the server sent, shown once the campaign map is up.</summary>
    internal static void Received(float days, List<string> lines) => _pending = Tuple.Create(days, lines);

    private static void ClientTick()
    {
        if (_pending is not { } received) return;
        if (Campaign.Current == null || GameStateManager.Current?.ActiveState is not MapState) return;
        _pending = null;
        var summary = (Days: received.Item1, Lines: received.Item2);
        var span = Span(summary.Days);
        var title = $"While you were away ({span})";
        InformationManager.ShowInquiry(new InquiryData(title, Body(summary.Days, summary.Lines), true, false, "OK", "", null, null), true);
        InformationManager.DisplayMessage(new InformationMessage(summary.Lines.Count == 0
            ? $"You were away for {span}. Nothing affected you."
            : $"While you were away: {summary.Lines.Count} event(s). The list is on screen."));
        Log.Info($"away summary: shown {summary.Lines.Count} line(s) after {span} away");
        SendShown?.Invoke();
    }

    /// <summary>"less than a day", "1 day" or "7 days".</summary>
    internal static string Span(float days) => days < 1 ? "less than a day" : days < 1.5 ? "1 day" : $"{Math.Round(days):0} days";

    /// <summary>The pop-up's text: how long the player was away, then what happened, or that nothing affected them.</summary>
    internal static string Body(float days, IReadOnlyList<string> lines) =>
        $"You were away for {Span(days)}.\n\n" + (lines.Count == 0 ? "Nothing affected you." : string.Join("\n", lines));
}
