using Mono.Cecil;
using Mono.Cecil.Cil;
using ModderLords.CompatSync.Coop.Fourberie;

namespace ModderLords.Core.Tests;

/// <summary>
/// The Fourberie layer (src/ModderLords.CompatSync.Coop/Fourberie) binds to Fourberie by name and switches a component
/// off when something moved. This checks those names against a real Fourberie.dll, and reads Fourberie's own IL so that
/// an update which saves a new field or registers a new event handler fails here rather than going unnoticed. Runs
/// against MODDERLORDS_FOURBERIE_DLL or the Workshop/Modules install; does nothing when none exists (CI has no Fourberie).
/// </summary>
public sealed class FourberieSurfaceTests
{
    private static string? FourberieDll()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("MODDERLORDS_FOURBERIE_DLL"),
            @"D:\Program Files (x86)\Steam\steamapps\workshop\content\261550\2875710877\bin\Win64_Shipping_Client\Fourberie.dll",
            @"C:\Program Files (x86)\Steam\steamapps\workshop\content\261550\2875710877\bin\Win64_Shipping_Client\Fourberie.dll",
            @"D:\Program Files (x86)\Steam\steamapps\common\Mount & Blade II Bannerlord\Modules\Fourberie\bin\Win64_Shipping_Client\Fourberie.dll",
        };
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    private static ModuleDefinition Module(string dll) => ModuleDefinition.ReadModule(dll, new ReaderParameters { ReadSymbols = false });

    /// <summary>The shapes FbBookCodec and FbGameRefs can write; a saved field of any other type would be left out of the book.</summary>
    private static readonly HashSet<string> WritableTypes = new(StringComparer.Ordinal)
    {
        "System.Boolean",
        "TaleWorlds.CampaignSystem.Hero",
        "TaleWorlds.CampaignSystem.Party.MobileParty",
        "TaleWorlds.CampaignSystem.Settlements.Settlement",
        "TaleWorlds.CampaignSystem.Settlements.Village",
        "System.Collections.Generic.List`1<System.String>",
        "System.Collections.Generic.List`1<TaleWorlds.CampaignSystem.Party.MobileParty>",
        "System.Collections.Generic.List`1<TaleWorlds.CampaignSystem.Roster.TroopRosterElement>",
        "System.Collections.Generic.Dictionary`2<System.String,TaleWorlds.CampaignSystem.CampaignTime>",
        "System.Collections.Generic.Dictionary`2<System.String,System.Int32>",
        "System.Collections.Generic.Dictionary`2<System.String,System.String>",
        "System.Collections.Generic.Dictionary`2<System.String,TaleWorlds.CampaignSystem.Hero>",
        "System.Collections.Generic.Dictionary`2<System.Int32,System.Int32>",
        "System.Collections.Generic.Dictionary`2<System.Int32,TaleWorlds.CampaignSystem.CampaignTime>",
    };

    [Fact]
    public void TheBookHoldsExactlyWhatFourberieSaves()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var behavior = module.GetType(FbFields.Behavior);
        Assert.NotNull(behavior);
        var syncData = behavior.Methods.Single(m => m.Name == "SyncData" && m.Parameters.Count == 1);
        var saved = syncData.Body.Instructions
            .Where(i => i.OpCode == OpCodes.Ldsflda && i.Operand is FieldReference)
            .Select(i => ((FieldReference)i.Operand).Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(saved.OrderBy(n => n), FbFields.Persisted.OrderBy(n => n));

        foreach (var name in FbFields.Persisted)
        {
            var field = behavior.Fields.Single(f => f.Name == name);
            Assert.True(field.IsStatic && !field.IsInitOnly, name + " must be a writable static");
            Assert.True(WritableTypes.Contains(field.FieldType.FullName), name + " has type " + field.FieldType.FullName + ", which the book format does not carry");
        }
    }

    [Fact]
    public void EveryScratchFieldExistsAndIsWritable()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        foreach (var (type, name) in FbFields.Scratch)
        {
            var field = module.GetType(type)?.Fields.SingleOrDefault(f => f.Name == name);
            Assert.True(field != null, type + "." + name + " not found");
            Assert.True(field!.IsStatic && !field.IsInitOnly, type + "." + name + " must be a writable static");
        }
    }

    [Fact]
    public void EveryFannedOutHandlerExistsWithItsParameterCount()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        foreach (var (type, method, count, _) in FbFields.Handlers)
        {
            var matches = module.GetType(type)?.Methods.Where(m => m.Name == method).ToList() ?? new List<MethodDefinition>();
            Assert.True(matches.Count == 1, $"{type}.{method}: {matches.Count} definition(s)");
            Assert.True(matches[0].Parameters.Count == count, $"{type}.{method} takes {matches[0].Parameters.Count} parameter(s), the layer expects {count}");
        }
    }

    [Fact]
    public void EveryRegisteredEventHandlerIsAccountedFor()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var known = FbFields.Handlers.Select(h => (h.Type, h.Method)).Concat(FbFields.NotFannedOut).ToHashSet();
        var unaccounted = new List<string>();
        foreach (var type in module.Types.Where(t => t.Methods.Any(m => m.Name == "RegisterEvents" && m.HasBody)))
        {
            var register = type.Methods.Single(m => m.Name == "RegisterEvents");
            foreach (var target in register.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldftn).Select(i => (MethodReference)i.Operand))
            {
                var owner = target.DeclaringType.FullName;
                if (!known.Contains((owner, target.Name))) unaccounted.Add(owner + "." + target.Name);
            }
        }
        Assert.True(unaccounted.Count == 0, "handler(s) neither run per player nor listed as deliberately not: " + string.Join(", ", unaccounted));
    }

    /// <summary>A player's game skips the timed handlers, found by name: each must be on a tick event, and no tick event may have another.</summary>
    [Fact]
    public void TheTimedHandlersAreTheOnesRegisteredOnTickEvents()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var onTicks = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var register in module.Types.SelectMany(t => t.Methods).Where(m => m.Name == "RegisterEvents" && m.HasBody))
        {
            var heard = "";   // CampaignEvents.HourlyTickEvent.AddNonSerializedListener(this, Handler): the event, then the handler
            foreach (var i in register.Body.Instructions)
            {
                if (i.Operand is not MethodReference r) continue;
                if (r.DeclaringType.Name == "CampaignEvents") heard = r.Name;
                else if (i.OpCode == OpCodes.Ldftn && heard.Contains("Tick")) onTicks.Add(r.DeclaringType.FullName + "." + r.Name);
            }
        }
        Assert.Equal(onTicks, FbFields.Handlers.Where(h => FbFields.IsTimed(h.Method)).Select(h => h.Type + "." + h.Method).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>Where each party Fourberie makes is handled (phase 4). Keyed by the method, or for a lambda the method it is written in.</summary>
    private static readonly Dictionary<string, string> PartyCreators = new(StringComparer.Ordinal)
    {
        ["Fourberie.FourbBanditBehavior.FOnDailyTickSettlement"] = "server tick",
        ["Fourberie.FourberieBehavior.HourlyTick"] = "server tick",
        ["Fourberie.FourberieBehavior.CreateVirtualParty"] = "ledger (FbLedgers)",
        ["Fourberie.HelperSubInsuScam.SpawnCaravan"] = "relayed",
        ["Fourberie.HelperSubInsuScam.SpawnBandits"] = "relayed",
        ["Fourberie.FourbBanditBehavior.LadsOnDoneClicked"] = "not in co-op (FbGaps.LadsDonePrefix)",
        ["Fourberie.FourbSafeHouseBehavior.CrookedEncounterStart"] = "not in co-op",
        ["Fourberie.FourbSafeHouseBehavior.BanditsRelEncounterStart"] = "not in co-op",
        ["Fourberie.HelperSubNotableExtortion.CreateExtoParty"] = "not in co-op (only TroopRosterManageExto calls it)",
        ["Fourberie.HelperSubCarambush.TroopRosterManageCarambush"] = "not in co-op",
        ["Fourberie.HelperSubSabotage.Menu"] = "not in co-op (the send-raiders lambda)",
    };

    private static readonly string[] Factories =
    {
        "TaleWorlds.CampaignSystem.Party.MobileParty::CreateParty",
        "TaleWorlds.CampaignSystem.Party.PartyComponents.BanditPartyComponent::CreateBanditParty",
        "TaleWorlds.CampaignSystem.Party.PartyComponents.BanditPartyComponent::CreateLooterParty",
        "TaleWorlds.CampaignSystem.Party.PartyComponents.CaravanPartyComponent::CreateCaravanParty",
        "TaleWorlds.CampaignSystem.Party.PartyComponents.CustomPartyComponent::CreateCustomPartyWithTroopRoster",
    };

    /// <summary>"Type.Method" of the method a body belongs to; a compiler-generated lambda maps to the method it is written in.</summary>
    private static string Owner(MethodDefinition m)
    {
        var type = m.DeclaringType;
        while (type.IsNested && type.Name.StartsWith("<", StringComparison.Ordinal)) type = type.DeclaringType;
        var name = m.Name.StartsWith("<", StringComparison.Ordinal) ? m.Name.Substring(1, m.Name.IndexOf('>') - 1) : m.Name;
        if (name.Length == 0 && m.DeclaringType.Name.StartsWith("<", StringComparison.Ordinal)) name = m.Name;
        return type.FullName + "." + name;
    }

    private static IEnumerable<MethodDefinition> AllBodies(ModuleDefinition module) =>
        module.Types.SelectMany(t => new[] { t }.Concat(t.NestedTypes).Concat(t.NestedTypes.SelectMany(n => n.NestedTypes)))
            .SelectMany(t => t.Methods).Where(m => m.HasBody);

    [Fact]
    public void EveryPlaceFourberieMakesAPartyIsHandled()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var unhandled = new SortedSet<string>();
        foreach (var body in AllBodies(module))
            foreach (var i in body.Body.Instructions)
                if (i.Operand is MethodReference r && Factories.Contains(r.DeclaringType.FullName + "::" + r.Name) && !PartyCreators.ContainsKey(Owner(body)))
                    unhandled.Add(Owner(body) + " (" + body.Name + " -> " + r.Name + ")");
        Assert.True(unhandled.Count == 0, "Fourberie makes parties where the layer does not handle it: " + string.Join("; ", unhandled));
    }

    /// <summary>
    /// FbEscape refuses, on a player's game in co-op, every method of FourbEscapeBehavior that calls
    /// PlayerCaptivity.EndCaptivity. That is right only while "Break free" is the one place Fourberie does that.
    /// </summary>
    [Fact]
    public void OnlyBreakFreeEndsThePlayersCaptivityDirectly()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var callers = AllBodies(module)
            .Where(m => m.Body.Instructions.Any(i => i.Operand is MethodReference r && r.DeclaringType.FullName == "TaleWorlds.CampaignSystem.PlayerCaptivity" && r.Name == "EndCaptivity"))
            .ToList();
        var breakFree = Assert.Single(callers);
        Assert.StartsWith("Fourberie.FourbEscapeBehavior", breakFree.DeclaringType.FullName);
        Assert.Contains(breakFree.Body.Instructions, i => i.Operand is MethodReference r && r.Name == "StartDisguiseMission");
    }

    /// <summary>FbEscape greys the option out through its condition, which hands back the menu arguments to change.</summary>
    [Fact]
    public void BreakFreeStillHasTheConditionTheLayerGreysOut()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var condition = Assert.Single(module.GetType("Fourberie.FourbEscapeBehavior").Methods, m => m.Name == "breakFree_cond");
        Assert.Equal("System.Boolean", condition.ReturnType.FullName);
        Assert.Equal("TaleWorlds.CampaignSystem.GameMenus.MenuCallbackArgs", Assert.Single(condition.Parameters).ParameterType.FullName);
    }

    [Fact]
    public void OnlyTheSendRaidersLambdaInSabotageMakesABanditParty()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var sabotage = module.GetType("Fourberie.HelperSubSabotage");
        var callers = new[] { sabotage }.Concat(sabotage.NestedTypes).SelectMany(t => t.Methods).Where(m => m.HasBody)
            .Where(m => m.Body.Instructions.Any(i => i.Operand is MethodReference r && r.Name == "CreateBanditParty")).ToList();
        Assert.Single(callers);
        Assert.Contains(callers[0].Body.Instructions, i => i.Operand is MethodReference r && r.Name == "SetMoveRaidSettlement");
    }

    [Fact]
    public void CreateVirtualPartyIsOnlyEverAskedForAKnownLedger()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var behavior = module.GetType(FbFields.Behavior);
        var create = behavior.Methods.Single(m => m.Name == "CreateVirtualParty");
        Assert.True(create.IsStatic && create.Parameters.Count == 3 && create.Parameters[0].ParameterType.FullName == "System.String"
            && create.Parameters[2].ParameterType.FullName == "TaleWorlds.CampaignSystem.Clan"
            && create.ReturnType.FullName == "TaleWorlds.CampaignSystem.Party.MobileParty");
        var roles = FbLedgerRoles.Ids.ToHashSet(StringComparer.Ordinal);
        foreach (var body in AllBodies(module))
        {
            var list = body.Body.Instructions.ToList();
            for (var k = 0; k < list.Count; k++)
            {
                if (list[k].Operand is not MethodReference r || r.Name != "CreateVirtualParty") continue;
                // The role id is the string pushed for the first argument: the nearest ldstr before the name's TextObject.
                var role = list.Take(k).Reverse().Where(i => i.OpCode == OpCodes.Ldstr).Select(i => (string)i.Operand).Skip(1).FirstOrDefault();
                Assert.True(role != null && roles.Contains(role), Owner(body) + " asks CreateVirtualParty for '" + role + "'");
                // The layer makes ledgers for the player's clan because every caller does.
                Assert.True(list[k - 1].Operand is MethodReference { Name: "get_PlayerClan" }, Owner(body) + " asks CreateVirtualParty for a clan other than the player's");
            }
        }
    }

    /// <summary>What FbPvp patches or calls by name; one that moved would leave players unprotected with only a log line.</summary>
    [Fact]
    public void EveryPlacePlayersAreKeptApartExistsWithItsShape()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        foreach (var (type, method, parameters, returns) in new[]
        {
            ("Fourberie.FourberieBehavior", "FSchMain", "System.Int32", "System.Void"),
            ("Fourberie.FourberieBehavior", "AbortScheme", "System.Int32", "System.Void"),
            ("Fourberie.FourbContractBehavior", "GetVictimHero", "TaleWorlds.CampaignSystem.Hero", "TaleWorlds.CampaignSystem.Hero"),
            ("Fourberie.FourbContractBehavior", "ContractAborted", "System.Boolean,System.Int32", "System.Void"),
        })
        {
            var m = module.GetType(type)?.Methods.SingleOrDefault(x => x.Name == method);
            Assert.True(m != null, type + "." + method + " not found");
            Assert.Equal(parameters, string.Join(",", m!.Parameters.Select(p => p.ParameterType.FullName)));
            Assert.Equal(returns, m.ReturnType.FullName);
        }
    }

    [Fact]
    public void RelayedAndBlockedMethodsExistWithTheirShapes()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        foreach (var (type, method, count) in FbRelayTable.Methods)
        {
            var m = module.GetType(type)?.Methods.SingleOrDefault(x => x.Name == method);
            Assert.True(m != null && m.IsStatic && m.Parameters.Count == count && m.ReturnType.FullName == "System.Void", type + "." + method + " must be a static void with " + count + " parameter(s)");
        }
        foreach (var (type, method, count) in FbGapsTable.Blocked)
        {
            var m = module.GetType(type)?.Methods.SingleOrDefault(x => x.Name == method);
            Assert.True(m != null && m.Parameters.Count == count, type + "." + method + " not found with " + count + " parameter(s)");
        }
        var lads = module.GetType("Fourberie.FourbBanditBehavior").Methods.Single(m => m.Name == "LadsOnDoneClicked");
        Assert.True(lads.Parameters.Count == 9 && lads.ReturnType.FullName == "System.Boolean");
    }

    /// <summary>Model answers that read "the player" but only ever matter on a player's own game (screens, menus, missions).</summary>
    private static readonly HashSet<string> ModelsForPlayersGamesOnly = new(StringComparer.Ordinal)
    {
        "FModelPrice.GetPrice",                               // trade screen
        "FModelAccess.CanMainHeroAccessLocation",             // settlement menus
        "FModelAccess.CanMainHeroDoSettlementAction",         // settlement menus
        "FModelDonation.GetXpBonusForDiscardingItems",        // inventory screen
        "FModelDamage.ApplyGeneralDamageModifiers",           // missions run on players' games
        "FModelDamage.DecideAgentKnockedDownByBlow",          // missions
    };

    private static bool ReadsThePlayer(Instruction i) => i.Operand switch
    {
        FieldReference f => f.DeclaringType.Namespace == "Fourberie" && f.Resolve()?.IsStatic == true,
        MethodReference r => (r.DeclaringType.Name, r.Name) is ("Hero", "get_MainHero") or ("Clan", "get_PlayerClan") or ("MobileParty", "get_MainParty")
            or ("MobileParty", "get_IsMainParty") or ("CharacterObject", "get_IsPlayerCharacter") or ("PartyBase", "get_MainParty") or ("Hero", "get_IsHumanPlayerCharacter"),
        _ => false,
    };

    [Fact]
    public void EveryModelAnswerThatReadsThePlayerIsAnsweredForTheRightPlayer()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var bodies = AllBodies(module).ToDictionary(b => b.FullName);
        var scoped = FbModelTable.Methods.Select(m => m.Type.Substring("Fourberie.".Length) + "." + m.Method).ToHashSet(StringComparer.Ordinal);
        var unhandled = new List<string>();
        foreach (var type in module.Types.Where(t => t.Name.StartsWith("FModel", StringComparison.Ordinal) && !t.Name.StartsWith("FModelHelper", StringComparison.Ordinal)))
            foreach (var answer in type.Methods.Where(m => m.HasBody && m.IsVirtual))
            {
                var seen = new HashSet<string>();
                var todo = new Stack<MethodDefinition>(new[] { answer });
                var reads = false;
                while (todo.Count > 0 && !reads)
                {
                    var body = todo.Pop();
                    if (!seen.Add(body.FullName)) continue;
                    foreach (var i in body.Body.Instructions)
                    {
                        if (ReadsThePlayer(i)) { reads = true; break; }
                        if (i.Operand is MethodReference r && bodies.TryGetValue(r.FullName, out var callee)) todo.Push(callee);
                    }
                }
                var name = type.Name + "." + answer.Name;
                if (reads && !scoped.Contains(name) && !ModelsForPlayersGamesOnly.Contains(name)) unhandled.Add(name);
            }
        Assert.True(unhandled.Count == 0, "model answers that read the player but are neither scoped on the server nor players'-games-only: " + string.Join(", ", unhandled));
    }

    [Fact]
    public void TheDailyCrimeChangeIsAnsweredForThePlayerAskedAboutNotSummed()
    {
        // Coop asks once per player: a sum would give every player everyone's crime.
        var crime = Assert.Single(FbModelTable.Methods, m => m.Method == "GetDailyCrimeRatingChange");
        Assert.Equal(FbModelTable.Kind.Asked, crime.Kind);
    }

    [Fact]
    public void EveryScopedModelMethodExistsWithAReturnTypeTheLayerHandles()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var handled = new[] { "TaleWorlds.CampaignSystem.ExplainedNumber", "System.Single", "System.Boolean", "TaleWorlds.CampaignSystem.CampaignTime",
            "System.Nullable`1<TaleWorlds.CampaignSystem.ComponentInterfaces.DiplomacyModel/DiplomacyStance>" };
        foreach (var (type, method, count, kind) in FbModelTable.Methods)
        {
            var m = module.GetType(type)?.Methods.SingleOrDefault(x => x.Name == method && x.Parameters.Count == count);
            Assert.True(m != null, type + "." + method + " with " + count + " parameter(s) not found");
            Assert.True(handled.Contains(m!.ReturnType.FullName), type + "." + method + " returns " + m.ReturnType.FullName);
            if (kind == FbModelTable.Kind.Summed) Assert.Equal("TaleWorlds.CampaignSystem.ExplainedNumber", m.ReturnType.FullName);
        }
    }

    [Fact]
    public void FollowerAnswersAreStillTheOnesTheLayerGivesItself()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        // The server answers these without running them, so their only state must be the follower list (and the label).
        void Check(string type, string method, float amount, params string[] calls)
        {
            var body = module.GetType("Fourberie." + type).Methods.Single(m => m.Name == method).Body.Instructions;
            Assert.Equal(amount, Assert.Single(body, i => i.OpCode == OpCodes.Ldc_R4).Operand);
            Assert.Equal("_banditsFollowers", Assert.Single(body.Select(i => i.Operand).OfType<FieldReference>(), f => f.Name != "_hordeCallStr").Name);
            Assert.Equal(calls, body.Select(i => i.Operand).OfType<MethodReference>().Select(r => r.Name));
        }
        Check("FModelHelperSpeed", "CalculateBaseSpeed", FbFollowerRules.HordeCallSpeed, "Contains", "get_IsCurrentlyAtSea", "Add");
        Check("FModelPartyTransition", "GetTransitionTimeDisembarking", FbFollowerRules.TransitionHours, "Contains", "Hours", "get_BaseModel", "GetTransitionTimeDisembarking");
        Check("FModelPartyTransition", "GetTransitionTimeForEmbarking", FbFollowerRules.TransitionHours, "Contains", "Hours", "get_BaseModel", "GetTransitionTimeForEmbarking");
        Assert.Equal(new[] { "get_BaseModel", "CalculateBaseSpeed", "CalculateBaseSpeed" },
            module.GetType("Fourberie.FModelMapSpeed").Methods.Single(m => m.Name == "CalculateBaseSpeed").Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Select(r => r.Name));
        Assert.Contains(module.GetType("Fourberie.FModelHelperSpeed").Fields, f => f.Name == "_hordeCallStr" && f.IsStatic);
    }

    /// <summary>
    /// Every place a server-run Fourberie handler can ask the player something. Each was reviewed for what the AI should
    /// pick when nobody answers (FbPrompts.AiAnswer): affirmative when available, else negative; first options of a list.
    /// </summary>
    private static readonly HashSet<string> ReviewedServerPrompts = new(StringComparer.Ordinal)
    {
        "Fourberie.FourbContractBehavior.HourlyTick",               // contract offer: Okay only
        "Fourberie.FourberieBehavior.HourlyTick",                   // a clan blackmails the player: NPCs pay
        "Fourberie.FourberieBehavior.FSchBribeSu",                  // the bribe the player arranged: pay
        "Fourberie.FourberieBehavior.PlayerActionsConsequences",    // uncovered: spend influence if there is enough; leaving: keep holdings
        "Fourberie.FourberieBehavior.FMapEventEnded",               // insurance scam notices: Okay only
        "Fourberie.FourberieBehavior.FOnRaidCompleted",             // extortion and militia notices: Okay only
        "Fourberie.FourberieBehavior.HideoutDeactivated",           // safe house destroyed: Okay only
    };

    [Fact]
    public void EveryPromptAServerRunHandlerCanRaiseWasReviewed()
    {
        if (FourberieDll() is not { } dll) return;
        using var module = Module(dll);
        var bodies = AllBodies(module).ToDictionary(b => b.FullName);
        var roots = FbFields.Handlers.Select(h => (h.Type, h.Method)).Concat(FbRelayTable.Methods.Select(r => (r.Type, r.Method))).ToList();
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (type, method) in roots)
        {
            var todo = new Stack<MethodDefinition>(bodies.Values.Where(b => b.DeclaringType.FullName == type && b.Name == method));
            var seen = new HashSet<string>();
            while (todo.Count > 0)
            {
                var body = todo.Pop();
                if (!seen.Add(body.FullName)) continue;
                foreach (var i in body.Body.Instructions)
                {
                    if (i.Operand is not MethodReference r) continue;
                    if (r.Name is "ShowInquiry" or "ShowMultiSelectionInquiry" && r.DeclaringType.Name is "InformationManager" or "MBInformationManager") found.Add(Owner(body));
                    if (bodies.TryGetValue(r.FullName, out var callee)) todo.Push(callee);
                    // A lambda handed to an inquiry runs later (on the answer); follow it too.
                    if (i.OpCode == OpCodes.Ldftn && bodies.TryGetValue(r.FullName, out var lambda)) todo.Push(lambda);
                }
            }
        }
        var unreviewed = found.Where(f => !ReviewedServerPrompts.Contains(f)).ToList();
        Assert.True(unreviewed.Count == 0, "server-run Fourberie code can raise prompts nobody reviewed for the AI's answer: " + string.Join(", ", unreviewed));
    }

    [Fact]
    public void TheReviewedVersionIsTheInstalledOne()
    {
        if (FourberieDll() is not { } dll) return;
        var manifest = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dll)!, "..", "..", "SubModule.xml"));
        if (!File.Exists(manifest)) return;
        // Not a gate (the layer binds by name and checks each member); a reminder to re-review when Fourberie updates.
        Assert.Contains("v1.5.7.8", File.ReadAllText(manifest));
    }
}
