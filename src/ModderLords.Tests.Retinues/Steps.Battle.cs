using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Helpers;
using ModderLords.Testing;
using Retinues.Domain.Characters.Wrappers;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Roster;
using TaleWorlds.Core;
using TaleWorlds.MountAndBlade;

namespace ModderLords.Tests.Retinues;

// What custom troops do in a battle: captains fielded and lost, the gear they spawn in, auto-resolved battles.
public static partial class Steps
{
    private static void RegisterBattle()
    {
        InGameTests.Register("retinues.watchBattle", StepSide.Client, WatchBattle);
        InGameTests.Register("retinues.battleWatched", StepSide.Client, BattleWatched);
        InGameTests.Register("retinues.partyAfterBattle", StepSide.Any, PartyAfterBattle);
        InGameTests.Register("retinues.autoResolve", StepSide.Client, AutoResolve);
        InGameTests.Register("retinues.setBattleType", StepSide.Client, SetBattleType);
    }

    private const string WatchKey = "retinues.battleWatch";

    /// <summary>What one battle did with a base troop and its captain in the player's own party.</summary>
    private sealed class BattleWatch
    {
        public CharacterObject Troop = null!;
        public CharacterObject? Captain;
        public int Down;
        public bool Started;
        public int Fielded, Captains, CaptainsDowned, CaptainsKilled, CaptainsWounded, Killed, Wounded, WrongSet;
        public string WrongSetExample = "";
    }

    /// <summary>
    /// Player: before a battle, watches the player's own party in it: how many of a troop (<c>troop</c>) and of its
    /// captain spawn, and how many of each are killed or knocked out. With <c>downCaptains</c> that many captains are
    /// struck dead, one a second, soon after the fighting starts. Read the result with retinues.battleWatched.
    /// </summary>
    private static IEnumerable<StepWait?> WatchBattle(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var watch = new BattleWatch { Troop = troop.Base, Captain = troop.Captain?.Base, Down = ctx.ArgInt("downCaptains", 0) };
        var owner = new object();
        CampaignEvents.OnMissionStartedEvent.AddNonSerializedListener(owner, mission =>
        {
            CampaignEvents.OnMissionStartedEvent.ClearListeners(owner);
            if (mission is not Mission m) return;
            watch.Started = true;
            m.AddMissionBehavior(new BattleWatchLogic(watch));
        });
        ctx.State[WatchKey] = watch;
        ctx.Report("captain", watch.Captain?.StringId);
        ctx.Report("value", watch.Troop.StringId);
        yield break;
    }

    private sealed class BattleWatchLogic : MissionLogic
    {
        private readonly BattleWatch _watch;
        private readonly List<Agent> _captains = new List<Agent>();
        private float _next = -1f;

        public BattleWatchLogic(BattleWatch watch) => _watch = watch;

        private bool IsOurs(Agent agent) =>
            agent.IsHuman && ReferenceEquals(agent.Origin?.BattleCombatant, PartyBase.MainParty)
            && (agent.Character == _watch.Troop || (_watch.Captain != null && agent.Character == _watch.Captain));

        public override void OnAgentBuild(Agent agent, Banner banner)
        {
            if (!IsOurs(agent)) return;
            _watch.Fielded++;
            if (agent.Character == _watch.Captain)
            {
                _watch.Captains++;
                _captains.Add(agent);
            }
            CheckSet(agent);
        }

        /// <summary>A troop must wear one of its sets that is on for field battles, whole (these battles are field battles).</summary>
        private void CheckSet(Agent agent)
        {
            var worn = agent.SpawnEquipment;
            var sets = WCharacter.Get((CharacterObject)agent.Character).Equipments.Where(e => e != null && !e.IsCivilian && e.FieldBattleSet).ToList();
            if (worn == null || sets.Count == 0) return;
            if (sets.Any(s => Enumerable.Range(0, (int)EquipmentIndex.ArmorItemEndSlot).All(i => s.Base[(EquipmentIndex)i].Item == worn[(EquipmentIndex)i].Item))) return;
            _watch.WrongSet++;
            if (_watch.WrongSetExample == "")
                _watch.WrongSetExample = string.Join(",", Enumerable.Range(0, (int)EquipmentIndex.ArmorItemEndSlot).Select(i => worn[(EquipmentIndex)i].Item?.StringId ?? "-"));
        }

        public override void OnAgentRemoved(Agent agent, Agent killer, AgentState state, KillingBlow blow)
        {
            if (!IsOurs(agent)) return;
            var captain = agent.Character == _watch.Captain;
            if (state == AgentState.Killed)
            {
                _watch.Killed++;
                if (captain) _watch.CaptainsKilled++;
            }
            else if (state == AgentState.Unconscious)
            {
                _watch.Wounded++;
                if (captain) _watch.CaptainsWounded++;
            }
        }

        public override void OnMissionTick(float dt)
        {
            if (_watch.CaptainsDowned >= _watch.Down || Mission.Mode != MissionMode.Battle) return;
            if (_next < 0f) _next = Mission.CurrentTime + 3f;
            if (Mission.CurrentTime < _next) return;
            var captain = _captains.FirstOrDefault(a => a.IsActive());
            var enemy = Mission.PlayerEnemyTeam?.ActiveAgents.FirstOrDefault();
            if (captain == null || enemy == null) return;
            _next = Mission.CurrentTime + 1f;
            _watch.CaptainsDowned++;
            // A mortal cut from an enemy: the game's own death, so Coop reports it as any other.
            var blow = new Blow(enemy.Index)
            {
                DamageType = DamageTypes.Cut,
                BoneIndex = captain.Monster.HeadLookDirectionBoneIndex,
                GlobalPosition = captain.Position,
                BaseMagnitude = 1000f,
                InflictedDamage = 1000,
                SwingDirection = captain.LookDirection,
                Direction = captain.LookDirection,
                DamageCalculated = true,
            };
            blow.WeaponRecord.FillAsMeleeBlow(null, null, -1, -1);
            captain.Die(blow);
        }
    }

    /// <summary>
    /// Player: what retinues.watchBattle saw: <c>fielded</c> (base troop and captains), <c>captains</c>,
    /// <c>killed</c> and <c>wounded</c> (both kinds), <c>captainsKilled</c>, <c>captainsWounded</c>, <c>wrongSet</c>.
    /// Fails with fewer than <c>minCaptains</c> spawned, more than <c>maxCaptains</c>, fewer than
    /// <c>minCaptainsFallen</c> fallen, or, with <c>checkSets</c> "true", a soldier in gear that is none of the
    /// troop's field battle sets.
    /// </summary>
    private static IEnumerable<StepWait?> BattleWatched(StepContext ctx)
    {
        var watch = ctx.State.TryGetValue(WatchKey, out var found) && found is BattleWatch w
            ? w : throw new StepFailedException("run retinues.watchBattle before the battle");
        ctx.Log($"fielded {watch.Fielded} ({watch.Captains} captains); killed {watch.Killed} ({watch.CaptainsKilled} captains), wounded {watch.Wounded} ({watch.CaptainsWounded} captains); captains struck down by the step {watch.CaptainsDowned}; wrong gear {watch.WrongSet} {watch.WrongSetExample}");
        ctx.Report("fielded", watch.Fielded);
        ctx.Report("captains", watch.Captains);
        ctx.Report("killed", watch.Killed);
        ctx.Report("wounded", watch.Wounded);
        ctx.Report("captainsKilled", watch.CaptainsKilled);
        ctx.Report("captainsWounded", watch.CaptainsWounded);
        ctx.Report("wrongSet", watch.WrongSet);
        ctx.Report("value", watch.Captains);
        ctx.Assert(watch.Started, "no battle started since retinues.watchBattle");
        ctx.Assert(watch.Fielded > 0, $"no {watch.Troop.StringId} of the player's party spawned");
        ctx.Assert(watch.Captains >= ctx.ArgInt("minCaptains", 0), $"{watch.Captains} captains spawned among {watch.Fielded}, expected at least {ctx.ArgInt("minCaptains", 0)}");
        ctx.Assert(watch.Captains <= ctx.ArgInt("maxCaptains", int.MaxValue), $"{watch.Captains} captains spawned among {watch.Fielded}, expected at most {ctx.ArgInt("maxCaptains", int.MaxValue)}");
        var fallen = watch.CaptainsKilled + watch.CaptainsWounded;
        ctx.Assert(fallen >= ctx.ArgInt("minCaptainsFallen", 0), $"{fallen} captains fell, expected at least {ctx.ArgInt("minCaptainsFallen", 0)}");
        if (ctx.Arg("checkSets", "false") == "true")
            ctx.Assert(watch.WrongSet == 0, $"{watch.WrongSet} of {watch.Fielded} spawned in gear that is none of the troop's field battle sets, e.g. {watch.WrongSetExample}");
        yield break;
    }

    /// <summary>
    /// Any: a hero's (<c>heroName</c>) party after a battle. It holds <c>before</c> less <c>killed</c> of the troop
    /// (<c>troop</c>), a captain killed counting as one of them, and never the captain itself (<c>captain</c>), which
    /// is in no party. <c>value</c> is both counts, for comparing sides; <c>wounded</c> is reported only, as the
    /// wounded heal while the world runs.
    /// </summary>
    private static IEnumerable<StepWait?> PartyAfterBattle(StepContext ctx)
    {
        var hero = HeroArg(ctx);
        var party = hero.PartyBelongedTo ?? throw new StepFailedException($"{hero.Name} has no party");
        var troop = TroopArg(ctx).Base;
        var captain = WCharacter.Get(ctx.Arg("captain"))?.Base ?? throw new StepFailedException($"no captain '{ctx.Arg("captain")}'");
        string Read() => $"{CountIn(party.MemberRoster, troop)} troops, {CountIn(party.MemberRoster, captain)} captains";
        var expected = $"{ctx.ArgInt("before") - ctx.ArgInt("killed")} troops, 0 captains";
        yield return ctx.Settled(() => Read(), $"{troop.StringId} and its captain in {party.Name} (now {Read()})", expected, timeout: Sync);
        var i = party.MemberRoster.FindIndexOfTroop(troop);
        ctx.Report("wounded", i < 0 ? 0 : party.MemberRoster.GetElementWoundedNumber(i));
        ctx.Report("value", Read());
    }

    /// <summary>
    /// Player: attacks bandit party <c>enemy</c> (battle.placeEnemy) and auto-resolves it: the encounter menu's Send
    /// troops, the scoreboard skipped to its end and closed, then the result menus. <c>men</c> as in battle.fight. In
    /// Coop the server runs the rounds and this game replays them.
    /// </summary>
    private static IEnumerable<StepWait?> AutoResolve(StepContext ctx)
    {
        var id = ctx.Arg("enemy");
        MobileParty? Enemy() => MobileParty.All.FirstOrDefault(p => p.StringId == id && p.IsActive);
        yield return ctx.Until(() => Enemy() != null, $"bandit party {id} on this game's map", Sync);
        var men = ctx.ArgInt("men", 0);
        yield return ctx.Until(() => MobileParty.MainParty.MemberRoster.TotalHealthyCount >= men, $"{men} healthy men in this player's party", TimeSpan.FromSeconds(60));
        ctx.Assert(PlayerEncounter.Current == null, "the player is already in an encounter");

        var enemy = Enemy()!;
        var engage = typeof(MobileParty).GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == "SetMoveEngageParty" && m.GetParameters().FirstOrDefault()?.ParameterType == typeof(MobileParty))
            .OrderBy(m => m.GetParameters().Length).FirstOrDefault() ?? throw new StepFailedException("no MobileParty.SetMoveEngageParty in this game");
        engage.Invoke(MobileParty.MainParty, engage.GetParameters().Select((p, i) => i == 0 ? enemy : p.HasDefaultValue ? p.DefaultValue : Activator.CreateInstance(p.ParameterType)).ToArray());

        yield return ctx.Until(() => PlayerEncounter.Current != null || Campaign.Current.ConversationManager?.IsConversationInProgress == true, "the encounter with the bandits", TimeSpan.FromSeconds(60));
        if (Campaign.Current.ConversationManager?.IsConversationInProgress == true) Campaign.Current.ConversationManager.EndConversation();
        if (EncounterOption("str_order_attack") < 0 && PlayerEncounter.Current != null && Campaign.Current.CurrentMenuContext?.GameMenu?.StringId != "encounter")
        {
            PlayerEncounter.SetMeetingDone();
            if (Campaign.Current.CurrentMenuContext?.GameMenu?.StringId != "encounter_meeting") TaleWorlds.CampaignSystem.GameMenus.GameMenu.ActivateGameMenu("encounter_meeting");
        }
        yield return ctx.Until(() => EncounterOption("str_order_attack") >= 0, "the encounter menu with its Send troops option", TimeSpan.FromSeconds(60));
        Campaign.Current.GameMenuManager.RunConsequencesOfMenuOption(Campaign.Current.CurrentMenuContext!, EncounterOption("str_order_attack"));

        yield return ctx.Until(() => PlayerEncounter.Current?.BattleSimulation != null, "the auto-resolve to start", Sync);
        var simulation = PlayerEncounter.Current!.BattleSimulation;
        // A moment for the scoreboard, then its Skip and Done buttons.
        yield return ctx.Delay(TimeSpan.FromSeconds(2));
        simulation.Skip();
        yield return ctx.Until(() => simulation.IsSimulationFinished, "the auto-resolve to finish", TimeSpan.FromSeconds(120));
        yield return ctx.Delay(TimeSpan.FromSeconds(1));
        ctx.Log($"auto-resolved: {simulation.MapEvent.BattleState}");
        ctx.Report("value", simulation.MapEvent.BattleState.ToString());
        (ActiveState as MapState)?.EndBattleSimulation();
        simulation.OnFinished();

        var next = DateTime.UtcNow.AddSeconds(2);
        yield return ctx.Until(() =>
        {
            var state = ActiveState;
            if (state is PartyState) CloseBattlePartyScreen();
            else if (state is InventoryState) InventoryScreenHelper.CloseScreen(false);
            if (PlayerEncounter.Current == null) return ActiveState is MapState;
            if (state is not MapState || DateTime.UtcNow < next) return false;
            var option = EncounterOption("continue");
            if (option < 0) option = EncounterOption("leave");
            if (option < 0) return false;
            next = DateTime.UtcNow.AddSeconds(5);
            Campaign.Current.GameMenuManager.RunConsequencesOfMenuOption(Campaign.Current.CurrentMenuContext!, option);
            return false;
        }, "the encounter to end and the map to return", TimeSpan.FromMinutes(2));
    }

    private static void CloseBattlePartyScreen()
    {
        var close = typeof(PartyState).Assembly.GetTypes()
            .Where(t => t.Name == "PartyScreenHelper" || t.Name == "PartyScreenManager")
            .Select(t => t.GetMethod("CloseScreen", BindingFlags.Static | BindingFlags.Public))
            .FirstOrDefault(m => m != null) ?? throw new StepFailedException("no static CloseScreen on PartyScreenHelper or PartyScreenManager");
        close.Invoke(null, close.GetParameters().Select((p, i) => p.ParameterType == typeof(bool) ? (object)(i == 0) : p.HasDefaultValue ? p.DefaultValue : null).ToArray());
    }

    private static int EncounterOption(string id)
    {
        var menu = Campaign.Current?.CurrentMenuContext?.GameMenu;
        return menu?.StringId == "encounter" ? menu.MenuOptions.ToList().FindIndex(o => o.IdString == id) : -1;
    }

    /// <summary>
    /// Player: ticks or unticks a set's (<c>set</c>, its index) battle type (<c>type</c>: Field, Siege or Naval) on the
    /// equipment page (<c>value</c>: "true" or "false").
    /// </summary>
    private static IEnumerable<StepWait?> SetBattleType(StepContext ctx)
    {
        var troop = TroopArg(ctx);
        var set = ctx.ArgInt("set");
        var type = ctx.Arg("type", "Field");
        var value = ctx.Arg("value") == "true";
        ctx.Assert(set >= 0 && set < troop.Equipments.Count, $"{troop.StringId} has {troop.Equipments.Count} set(s), no set {set}");
        foreach (var wait in RunAction(ctx, troop, $"Set{type}BattleSet", value, Array.Empty<string>(), set: set)) yield return wait;
        bool Read() => type switch
        {
            "Siege" => troop.Equipments[set].SiegeBattleSet,
            "Naval" => troop.Equipments[set].NavalBattleSet,
            _ => troop.Equipments[set].FieldBattleSet,
        };
        yield return ctx.Settled(() => Read(), $"{troop.StringId}'s set {set} for {type} battles", value, timeout: Sync);
        ctx.Report("value", Read());
    }
}
