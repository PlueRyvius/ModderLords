using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using GameInterface;
using GameInterface.Services.Players;
using HarmonyLib;
using TaleWorlds.CampaignSystem;

namespace ModderLords.CompatSync.Coop;

/// <summary>
/// Server only: runs the setup steps mods declare for a player who makes a character after the server loaded its
/// campaign, once per step and hero.
/// <para>
/// Mods set a player up when a campaign starts or a character is made: Retinues unlocks the clan's troops on
/// OnCharacterCreationIsOver, others hand out starting items or flags, or loop over clans at session launch. On a Coop
/// server all of that ran when the server made or loaded its world, before the player's hero existed. A joining
/// player's own game makes their character in a campaign it then throws away (it loads the server's save next), and the
/// server only adds the finished hero. So a player who joined a running server missed that setup.
/// </para>
/// <para>
/// Nothing is rerun by default: a campaign event's listeners may assume a brand-new campaign (Retinues' doctrines
/// listener resets every clan's doctrines), hand out gold twice or spawn world parties again. Instead a mod declares
/// named steps, each for one player's hero and clan, with a public static class <c>CoopPlayerSetup</c>, found by
/// reflection and never referenced, as HostSettings is: <c>string[] Steps</c> (a static property or field) and
/// <c>string Run(string step, string heroId)</c>. When a player hero that did not exist at load has a clan and a party,
/// each step not yet run for that hero runs inside <see cref="ServerRelay.PlayerScope"/>, so the mod's "the player"
/// (Hero.MainHero, Clan.PlayerClan, MobileParty.MainParty) is that player. A step must touch that hero and clan only.
/// </para>
/// <para>
/// ModderLords' own per-mod support can declare steps the same way for a mod that offers none (<see cref="Declare"/>).
/// </para>
/// <para>
/// Each run is recorded in a ledger file per campaign (<see cref="StepLedger"/>, under the server's
/// <c>ModderLords\new-player-setup</c> folder), so a rejoin, a reload or a restarted server never runs it again for that
/// hero, a failed run included. Runs recorded after the loaded save was made are forgotten (the host went back to an
/// older save, which never had them). Every run is logged with its hero and clan, and when a new player arrives the log names
/// the mods' OnCharacterCreationIsOver listeners that were not run, so a mod that needs a step shows up there.
/// </para>
/// </summary>
public static class NewPlayerSetup
{
    private sealed class Contract
    {
        public string Module = "";
        public List<string> Steps = new List<string>();
        /// <summary>Runs one step for one hero id; returns the line for the log.</summary>
        public Func<string, string, string?> Run = null!;
    }

    /// <summary>Steps ModderLords' own per-mod support declares for a mod that offers no CoopPlayerSetup itself.</summary>
    private static readonly List<Contract> Builtin = new List<Contract>();

    /// <summary>
    /// For ModderLords' per-mod support: declares a new-player step for <paramref name="module"/> (the mod's module
    /// folder), run like a mod's own: once per new player hero, as them, recorded in the ledger. <paramref name="run"/>
    /// gets the hero, must touch only that hero and clan, and returns a line for the log. Call it before the campaign
    /// loads (a layer's install); a step declared later counts from the next campaign.
    /// </summary>
    internal static void Declare(string module, string step, Func<Hero, string?> run)
    {
        var refused = new List<string>();
        if (NewPlayerSetupPolicy.CleanSteps(new[] { step }, refused).Count == 0) throw new ArgumentException("bad step name: " + step);
        var c = Builtin.FirstOrDefault(b => b.Module == module);
        if (c is null)
        {
            var steps = new Dictionary<string, Func<Hero, string?>>(StringComparer.Ordinal);
            c = new Contract { Module = module };
            c.Run = (name, heroId) => steps.TryGetValue(name, out var f) && PlayerHeroes.HeroFor(heroId) is { } h ? f(h) : "no such step or hero";
            Builtin.Add(c);
            BuiltinRuns[module] = steps;
        }
        if (!c.Steps.Contains(step)) c.Steps.Add(step);
        BuiltinRuns[module][step] = run;
    }

    private static readonly Dictionary<string, Dictionary<string, Func<Hero, string?>>> BuiltinRuns =
        new Dictionary<string, Dictionary<string, Func<Hero, string?>>>(StringComparer.Ordinal);

    private static readonly NewPlayerTracker<Hero> Tracker = new NewPlayerTracker<Hero>();
    private static readonly HashSet<Hero> Announced = new HashSet<Hero>();
    private static Campaign? _campaign;
    private static DateTime _next;
    private static HashSet<string>? _skipped;
    private static List<Contract> _contracts = new List<Contract>();
    private static StepLedger _ledger = new StepLedger();
    private static string? _file;

    /// <summary>From the adapter tick.</summary>
    public static void Tick()
    {
        try { if (Common.ModInformation.IsClient) return; } catch { return; }
        var campaign = Campaign.Current;
        if (campaign is null) { _campaign = null; return; }
        if (!ReferenceEquals(campaign, _campaign))
        {
            var heroes = Hero.AllAliveHeroes.Concat(Hero.DeadOrDisabledHeroes).ToList();
            if (heroes.Count == 0) return;   // not loaded yet
            _campaign = campaign;
            Tracker.Loaded(heroes);
            Announced.Clear();
            _file = FileFor(campaign);
            _ledger = Load(_file);
            _contracts = Contracts().Concat(Builtin).ToList();
            var steps = _contracts.SelectMany(c => c.Steps.Select(s => NewPlayerSetupPolicy.StepId(c.Module, s))).ToList();
            Log.Info($"new player setup: {heroes.Count} heroes existed at load, {_ledger.Count} step run(s) recorded; " +
                     (steps.Count == 0 ? "no mod declares a step" : "steps: " + string.Join(", ", steps)));
            return;
        }

        var now = DateTime.UtcNow;
        if (now < _next) return;
        _next = now.AddSeconds(1);
        if (!ContainerProvider.TryResolve<IPlayerManager>(out var players)) return;
        foreach (var p in players.Players.ToList())
        {
            if (p.ControllerId == "Server" || PlayerHeroes.HeroFor(p.HeroId) is not { } hero) continue;
            if (!Tracker.IsNew(hero) || !hero.IsAlive || hero.Clan is null || hero.PartyBelongedTo is null) continue;
            if (Announced.Add(hero)) Announce(hero);
            RunDue(hero);
        }
    }

    private static void Announce(Hero hero)
    {
        Log.Info($"new player setup: {hero.Name} ({hero.StringId}, clan {hero.Clan?.StringId}) made a character on this server");
        var notRun = CreationListeners();
        if (notRun.Count > 0)
            Log.Info($"new player setup: character-creation listeners not run for {hero.Name} (no step declared for them): {string.Join(", ", notRun)}");
    }

    /// <summary>Runs every declared step not yet recorded for <paramref name="hero"/>, as them, and records each.</summary>
    private static void RunDue(Hero hero)
    {
        var heroId = hero.StringId;
        var clanId = hero.Clan?.StringId ?? "";
        var ran = false;
        foreach (var c in _contracts)
            foreach (var step in c.Steps)
            {
                var id = NewPlayerSetupPolicy.StepId(c.Module, step);
                if (_ledger.HasRun(id, heroId)) continue;
                // Recorded before it runs: a step that throws, or crashes the call half way, is not tried again.
                _ledger.Mark(id, heroId, clanId, CampaignSeconds(), DateTime.UtcNow);
                ran = true;
                try
                {
                    object? result;
                    using (new ServerRelay.PlayerScope(hero, hero.PartyBelongedTo))
                        result = c.Run(step, heroId);
                    Log.Info($"new player setup: ran {id} for {hero.Name} ({heroId}, clan {clanId}): {(result as string is { Length: > 0 } s ? s : "done")}");
                }
                catch (Exception ex)
                {
                    Log.Warn($"new player setup: {id} failed for {hero.Name} ({heroId}, clan {clanId}); it will not be tried again: {ex.GetBaseException().Message}");
                }
            }
        if (ran) Save();
    }

    /// <summary>Every loaded mod's CoopPlayerSetup that declares steps.</summary>
    private static List<Contract> Contracts()
    {
        var found = new List<Contract>();
        var skipped = SkippedFolders();
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var location = SafeLocation(asm);
            if (!NewPlayerSetupPolicy.IsModAssembly(location, skipped)) continue;
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray()!; }
            catch { continue; }
            foreach (var t in types)
            {
                if (t.Name != NewPlayerSetupPolicy.ContractClass || !t.IsPublic || !(t.IsAbstract && t.IsSealed)) continue;
                var module = NewPlayerSetupPolicy.ModuleFolder(location) ?? asm.GetName().Name;
                var run = t.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(string) }, null);
                object? names = null;
                try
                {
                    names = t.GetProperty("Steps", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null)
                            ?? t.GetField("Steps", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                }
                catch (Exception ex) { Log.Warn($"new player setup: {t.FullName}.Steps failed: {ex.GetBaseException().Message}"); }
                if (run is null || names is not string[] list)
                {
                    Log.Warn($"new player setup: {module} {t.FullName} needs public static string[] Steps and string Run(string step, string heroId); ignored");
                    continue;
                }
                var refused = new List<string>();
                var steps = NewPlayerSetupPolicy.CleanSteps(list, refused);
                if (refused.Count > 0) Log.Warn($"new player setup: {module} step name(s) with '/' or a tab ignored: {string.Join(", ", refused)}");
                if (steps.Count > 0)
                    found.Add(new Contract
                    {
                        Module = module,
                        Steps = steps,
                        Run = (step, heroId) => { try { return run.Invoke(null, new object[] { step, heroId }) as string; } catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; } },
                    });
            }
        }
        return found;
    }

    /// <summary>The types of mods' listeners on OnCharacterCreationIsOver, for the "not run" line.</summary>
    private static List<string> CreationListeners()
    {
        var names = new List<string>();
        try
        {
            var events = AccessTools.Property(typeof(Campaign), "CampaignEvents")?.GetValue(Campaign.Current, null);
            var ev = events is null ? null : AccessTools.Field(events.GetType(), "_onCharacterCreationIsOverEvent")?.GetValue(events);
            var rec = ev is null ? null : AccessTools.Field(ev.GetType(), "_nonSerializedListenerList")?.GetValue(ev);
            var skipped = SkippedFolders();
            while (rec != null)
            {
                var t = rec.GetType();
                var owner = AccessTools.Property(t, "Owner")?.GetValue(rec, null);
                var action = AccessTools.Property(t, "Action")?.GetValue(rec, null) as Delegate;
                var type = owner?.GetType() ?? action?.Method.DeclaringType;
                if (type != null && NewPlayerSetupPolicy.IsModAssembly(SafeLocation(type.Assembly), skipped) && !names.Contains(type.FullName!))
                    names.Add(type.FullName!);
                rec = AccessTools.Field(t, "Next")?.GetValue(rec);
            }
        }
        catch (Exception ex) { names.Add("(could not read the listeners: " + ex.GetBaseException().Message + ")"); }
        return names;
    }

    /// <summary>The campaign's clock in whole seconds, the ledger's "when" in game time.</summary>
    private static long CampaignSeconds() => (long)Math.Floor(CampaignTime.Now.ToSeconds);

    private static string? FileFor(Campaign campaign)
    {
        var dir = Environment.GetEnvironmentVariable("BANNERLORD_USER_DIR");
        var id = campaign.UniqueGameId;
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(id)) return null;
        var safe = new string(id.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_').ToArray());
        return Path.Combine(dir, "ModderLords", "new-player-setup", safe + ".tsv");
    }

    private static StepLedger Load(string? file)
    {
        try
        {
            if (file != null && File.Exists(file))
            {
                var ledger = StepLedger.Parse(File.ReadAllLines(file), CampaignSeconds(), out var forgotten);
                if (forgotten > 0) Log.Info($"new player setup: forgot {forgotten} step run(s) recorded after this save was made");
                return ledger;
            }
        }
        catch (Exception ex) { Log.Warn("new player setup: could not read " + file + ": " + ex.GetBaseException().Message); }
        if (file is null) Log.Warn("new player setup: no folder to keep the step ledger in (BANNERLORD_USER_DIR); steps are kept once per server run only");
        return new StepLedger();
    }

    private static void Save()
    {
        if (_file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllLines(tmp, _ledger.Lines);
            if (File.Exists(_file)) File.Delete(_file);
            File.Move(tmp, _file);
        }
        catch (Exception ex) { Log.Warn("new player setup: could not write " + _file + ": " + ex.GetBaseException().Message); }
    }

    private static HashSet<string> SkippedFolders()
    {
        if (_skipped != null) return _skipped;
        var set = new HashSet<string>(NewPlayerSetupPolicy.SkippedModules, StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var m in TaleWorlds.ModuleManager.ModuleHelper.GetModules())
                if (m.IsOfficial) set.Add(Path.GetFileName(m.FolderPath.TrimEnd('/', '\\')));
        }
        catch (Exception ex) { Log.Warn("new player setup: could not list the official modules: " + ex.GetBaseException().Message); }
        return _skipped = set;
    }

    private static string? SafeLocation(Assembly? a)
    {
        try { return a is null || a.IsDynamic ? null : a.Location; } catch { return null; }
    }
}
