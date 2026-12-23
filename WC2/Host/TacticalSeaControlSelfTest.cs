using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalSeaControlSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Regional sea control: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, int attack, bool navy = true)
        {
            var definition = new ArmyDef
            {
                id = 973000 + checked((int)key),
                name = "sea-test-" + key,
                hp = hp,
                movement = 3,
                minAttack = attack,
                maxAttack = attack,
                isNavy = navy
            };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            return new(key, 0, definition, hp, hp, 3, true, navy ? 0 : 1 << (int)CARRIER, 0, 0, 0, 0, 100, 0, 0);
        }
        var troop = Unit(1, 100, 4, false);
        var ship = Unit(2, 120, 4);
        var enemy = Unit(3, 800, 20);
        int[][] links = [[1], [0, 2, 5], [1, 3], [2, 4], [3], [1, 7], [7], [5, 6]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id is 0 or 1 or 6 or 7 ? 0 : id is 2 or 4 ? 1 : -1,
            id is 0 or 1 or 6 or 7 ? 1 : id is 2 or 4 ? 2 : -1, true, id is not (0 or 4 or 6), false,
            id * 100, 0, id == 1 ? PORT : NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors,
            id == 0 ? [troop, troop with { Key = 10, Slot = 1 }] : id == 1 ? [ship] : id == 2 ? [enemy] : [],
            StrategicValue: id == 4 ? 500 : id == 0 ? 100 : 0)).ToArray();
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            Turn = 3,
            Areas = areas,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND, 1000), new(1, "enemy", 2, DEFEAT_TYPE.LAND, 50)],
            Policy = new() { Workers = 1, CombatDepth = 0, SeaControlPlanningNodes = 65536 },
            AdaptivePlanning = true,
            PersistentPlanning = true,
            PostAttackPlanning = true,
            Campaign = null,
            Operational = null,
            Maritime = null,
            LandingAccess = null,
            GarrisonReserved = [],
            Cards = [],
            TransportCards = [],
            Expeditions = null,
            LandingCosts = [],
            EnemyProduction = [],
            CoverRecruits = [],
            LocalProductionSites = null,
            ExpansionSites = null,
            Money = 1000,
            Industry = 500,
            MoneyIncome = 1000,
            IndustryIncome = 0,
            CampaignState = new() { Operations = [new(AiOperationKind.Landing, 0, 4, 1, 2, 10, 0)] }
        };
        TacticalSnapshot Prepare(TacticalSnapshot b) => TacticalLongTermPlanning.Prepare(b with { Campaign = null }, CancellationToken.None);
        board = Prepare(board);
        var control = board.Campaign.SeaControl;
        Check(control != null && control.Operations.Any(o => o.Kind == AiOperationKind.SeaControl)
            && control.Missions.All(m => m.Operation.SeaControl.Mode != AiSeaControlMode.CriticalCoastDefense)
            && !control.LandingReady,
            "a closed safe homeland starts regional naval control before an outmatched landing is launched");
        double navalEnemy = control.Missions.Sum(m => m.Enemy);
        var passengers = Prepare(board with
        {
            Areas = areas.Select(a => a.Id == 1
            ? a with { Units = [ship, troop with { Key = 30, Hp = 10000, MaxHp = 10000 }] } : a.Id == 2
            ? a with { Units = [enemy, troop with { Key = 31, Hp = 20000, MaxHp = 20000 }] } : a).ToArray()
        });
        Check(passengers.Campaign.SeaControl.Missions.Sum(m => m.Enemy) == navalEnemy
            && !passengers.Campaign.SeaControl.LandingReady,
            "transported land armies on either side never inflate sea power or make naval control appear sufficient");
        var launch = new TacticalProposal(AiAction.Move, 0, 1, 0, troop.Key, 1000, "depart", Destination: 1,
            Sequence: new([new(AiAction.Move, 0, 1, troop.Key, 1, Embarkation: true)]));
        // Port acquisition is a separate prerequisite; make this an ordinary owned-sea departure.
        Check(!control.Allows(launch), "fresh invasion departures wait for the configured naval superiority");
        var landedNow = launch with { Source = 1, Destination = 3, Sequence = new([new(AiAction.Move, 1, 3, 30, 3)]) };
        Check(passengers.Campaign.SeaControl.Allows(landedNow),
            "already deployed passengers are not stranded by the new-departure naval gate");
        var donor = Prepare(board with
        {
            Areas = areas.Select(a => a.Id == 7
            ? a with { Units = [ship with { Key = 40 }, ship with { Key = 41, Slot = 1 }] } : a).ToArray()
        });
        Check(donor.Campaign.SeaControl.Missions.SelectMany(m => m.Fleet).All(p => p.Unit.Key is not (40 or 41)),
            "a neighboring region cannot lose more than the configured fraction of its navy to another front");
        var openBorrow = Prepare(donor with { Policy = donor.Policy with { SeaControlBorrowShare = 1 } });
        Check(openBorrow.Campaign.SeaControl.Missions.SelectMany(m => m.Fleet).Any(p => p.Unit.Key is 40 or 41),
            "cross-region naval reinforcement becomes available when its explicit borrowing preference allows it");
        var landEnemy = Unit(50, 2000, 30, false);
        var threatened = Prepare(board with
        {
            Areas = areas.Select(a => a.Id == 0 ? a with { Neighbors = [1, 8] } : a)
            .Append(new TacticalArea(8, 1, 2, true, false, false, 0, 100, NORMAL, NO_INSTALLATION,
                0, 0, 0, [0], [landEnemy])).ToArray()
        });
        Check(threatened.Campaign.SeaControl.Missions.Any(m => m.Home.Anchor == 0
            && m.Operation.SeaControl.Mode == AiSeaControlMode.CriticalCoastDefense)
            && !TacticalSeaControlPlanner.Plan(threatened, new(), CancellationToken.None)
                .Any(p => p.Sequence?.Commands.Any(c => c.Embarkation && c.Source == 0) == true),
            "strong nearby land opposition selects coastal-key-area defense and keeps its land troops ashore");
        var goodShip = Unit(60, 1600, 80);
        var secure = Prepare(board with { Areas = areas.Select(a => a.Id == 1 ? a with { Units = [goodShip] } : a).ToArray() });
        Check(secure.Campaign.SeaControl.LandingReady && secure.Campaign.SeaControl.Allows(launch),
            "a genuinely superior navy at the embarkation coast releases the landing gate");
        var firingBoard = Prepare(board with { Areas = areas.Select(a => a.Id == 2 ? a with { Units = [Unit(61, 50, 1)] } : a).ToArray() });
        var weakBattle = TacticalSeaControlPlanner.Plan(firingBoard, new(), CancellationToken.None).ToArray();
        Check(weakBattle.Any(p => p.Action == AiAction.Attack && p.Target == 2),
            "regional fleets still submit concrete native naval attacks instead of waiting forever for reinforcements");
        var draft = new TacticalCard(973100, 1, 0, -1, AiSpend.Reinforcement, 20, 0, goodShip.Definition.id, 100,
            -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: goodShip);
        var canBuild = board with { Cards = [draft] };
        Check(TacticalSeaControlPlanner.Plan(canBuild, new(), CancellationToken.None).Any(p => p.Card?.Id == draft.Id)
            && !TacticalSeaControlPlanner.Plan(canBuild with { Money = 0 }, new(), CancellationToken.None).Any(p => p.Card != null),
            "naval supplementation uses a real affordable available draft and never invents purchasing power");
        var poor = draft with { Id = 973101, Recruit = ship };
        var evaluate = new TacticalRules(canBuild, CancellationToken.None);
        Check(TacticalSeaControlPlanner.RecruitValue(canBuild, evaluate, draft, [areas[2]], 1000)
            > TacticalSeaControlPlanner.RecruitValue(canBuild, evaluate, poor, [areas[2]], 1000),
            "equally priced navy choices are compared on effective naval matchup benefit");
        var stored = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(board.Campaign.State));
        var alliedPort = Prepare(board with { Countries = board.Countries.Append(new TacticalCountry(2, "ally", 1, DEFEAT_TYPE.LAND)).ToArray(),
            Areas = areas.Select(a => a.Id == 1 ? a with { Owner = 2, Alliance = 1, Units = [] } : a).ToArray() });
        Check(alliedPort.Campaign.State.Operations.Any(o => o.Kind == AiOperationKind.SeaControl && o.Activity == AiPlanActivity.Suspended)
            && alliedPort.Campaign.Landing != null && !alliedPort.Campaign.SeaControl.LandingReady,
            "an ally-owned only port suspends unavailable naval production while retaining the landing intent and waiting for a sufficient assault wave");
        var wave = Prepare(alliedPort with { Areas = alliedPort.Areas.Select(a => a.Id == 0 ? a with
            { Units = Enumerable.Range(0, 3).Select(i => troop with { Key = 100 + i, Slot = i, Hp = 600, MaxHp = 600 }).ToArray() } : a).ToArray() });
        Check(wave.Campaign.SeaControl.LandingReady,
            "without a usable port a sufficiently strong collected assault wave can undertake the exceptional landing instead of waiting forever");
        var partiallyLaunched = Prepare(wave with { Areas = wave.Areas.Select(a => a.Id == 0 ? a with { Units = a.Units.Skip(1).ToArray() }
            : a.Id == 1 ? a with { Owner = 0, Alliance = 1, Units = [wave.Areas[0].Units[0] with { Active = false, Movement = 0 }] } : a).ToArray(),
            CampaignState = wave.Campaign.State });
        Check(partiallyLaunched.Campaign.SeaControl.LandingReady,
            "the first transport already launched still counts in its assembled wave so following troops are not stranded on shore");
        var resumed = Prepare(alliedPort with { CampaignState = alliedPort.Campaign.State,
            Areas = alliedPort.Areas.Select(a => a.Id == 1 ? a with { Owner = 0, Alliance = 1 } : a).ToArray(),
            Expeditions = new(new() { [1] = new([new(draft.Id, goodShip.Definition.id, 20, 0, 100, goodShip)]) }, []) });
        Check(resumed.Campaign.State.Operations.Any(o => o.Kind == AiOperationKind.SeaControl && o.Activity == AiPlanActivity.Active)
            && resumed.Campaign.State.Transitions.Any(t => t.Outcome == AiPlanOutcome.Resumed),
            "recovering actual naval production resumes the same suspended regional objective with lifecycle evidence");
        stored.Validate(areas.Length);
        Check(stored.Operations.Any(o => o.Kind == AiOperationKind.SeaControl && o.SeaControl.SeaAreas.Length > 0)
            && stored.Plans.Any(p => p.PlanKind == AiLongTermKind.SeaControl && p.Stage == AiPlanStage.ContestingSea),
            "sea-control geography and lifecycle survive the unified long-term save format");
        var copy = stored.DetachedCopy();
        copy.Operations.First(o => o.Kind == AiOperationKind.SeaControl).SeaControl.SeaAreas[0] = 4;
        Check(stored.Operations.First(o => o.Kind == AiOperationKind.SeaControl).SeaControl.SeaAreas[0] != 4,
            "sea-control geographic arrays are deeply isolated from worker copies");
        var conquered = AiLongTermLifecycle.ReviewOwnership(stored, new TacticalPlanWorld(board with
        { Areas = areas.Select(a => a.Id == 4 ? a with { Owner = 0, Alliance = 1 } : a).ToArray() }));
        Check(!conquered.State.Operations.Any(o => o.Kind == AiOperationKind.SeaControl && o.SeaControl.LandingTarget == 4),
            "securing the supported beach ends its associated sea-control objectives");
        var cleared = Prepare(board with
        {
            CampaignState = board.Campaign.State,
            Areas = areas.Select(a => a.Id == 2 ? a with { Units = [] } : a).ToArray()
        });
        Check(cleared.Campaign.SeaControl.LandingReady && cleared.Campaign.State.Transitions.Any(t =>
            t.Kind == AiLongTermKind.SeaControl && t.Outcome == AiPlanOutcome.Completed),
            "clearing the enemy fleet completes a control batch and unlocks the next landing preparation");
        Check(Prepare(board with { Policy = board.Policy with { SeaControlMaxPlans = 0 } }).Campaign.SeaControl == null,
            "the new naval planning preference can be disabled without changing the original AI engine");
        var anotherTurn = Prepare(board with { Turn = 4, CampaignState = board.Campaign.State });
        Check(anotherTurn.Campaign.SeaControl.Operations.First().StartedTurn == control.Operations.First().StartedTurn
            && anotherTurn.Campaign.SeaControl.Operations.First().LastProgressTurn == control.Operations.First().LastProgressTurn,
            "linking a nearshore control batch to a landing does not restart its persistent progress clock each action or turn");
        var even = Prepare(board with { Areas = areas.Select(a => a.Id == 2 ? a with { Units = [ship with { Key = 91 }] } : a).ToArray() });
        Check(!even.Campaign.SeaControl.LandingReady && Prepare(even with
        {
            Policy = even.Policy with
            { SeaControlLandingRatio = .9 }
        }).Campaign.SeaControl.LandingReady,
            "the commander-configurable naval advantage ratio changes landing willingness without changing ship attributes");
        var portBoard = Prepare(board with
        {
            Areas = areas.Select(a => a.Id == 1 ? a with
            { Owner = -1, Alliance = -1, Units = [] } : a).ToArray(),
            Expeditions = new(new()
            { [1] = new([new(draft.Id, goodShip.Definition.id, 20, 0, 100, goodShip)]) }, [])
        });
        var portPlan = TacticalSeaControlPlanner.Plan(portBoard, new(), CancellationToken.None)
            .FirstOrDefault(p => p.Sequence?.Commands.Any(c => c.Embarkation && c.Destination == 1) == true);
        Check(portPlan != null && portPlan.Sequence.Commands.Any(c => c.Card?.Recruit?.Definition.IsNavy() == true)
            && portPlan.Sequence.Commands.Last().Action == AiAction.Front && portBoard.Campaign.Allows(portPlan),
            "safe homeland infantry may seize a neutral port then pay for and front a matchup-selected navy in one accepted control-support task");
        OceanChecks(board, Unit, Prepare, Check);
        AssemblyChecks(board, troop, ship, goodShip, Prepare, Check);
        var openPort = Prepare(board with { Areas = areas.Select(a => a.Id == 1
            ? a with { Units = [ship with { Hp = 800, MaxHp = 800 }] }
            : a.Id == 2 ? a with { Units = [enemy with { Hp = 10, MaxHp = 10,
                Definition = Unit(70, 10, 1).Definition }] }
            : a.Id == 5 ? a with { Type = PORT, StrategicValue = 300 } : a).ToArray() });
        var securedPort = TacticalSeaControlPlanner.Plan(openPort, new(), CancellationToken.None)
            .FirstOrDefault(p => p.Reason.Contains("cleared port") && p.Destination == 5);
        Check(securedPort != null && securedPort.NavalRegion >= 0
            && openPort.Campaign.SeaControl.Allows(securedPort)
            && TacticalProposalProjection.Apply(openPort, securedPort, new(openPort, CancellationToken.None, 100000))?.Areas[5].Owner == 0,
            "regional naval control may secure an empty port in its own region even when that step is farther from the current enemy fleet");
        return checks;
    }

    private static void OceanChecks(TacticalSnapshot template, Func<long, int, int, bool, TacticalUnit> unit,
        Func<TacticalSnapshot, TacticalSnapshot> prepare, Action<bool, string> check)
    {
        var areas = Enumerable.Range(0, 15).Select(id => new TacticalArea(id, id == 0 || id == 1 ? 0 : id is 11 or 13 or 14 ? 1 : -1,
            id == 0 || id == 1 ? 1 : id is 11 or 13 or 14 ? 2 : -1, true, id is not (0 or 11), false,
            id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [], [], StrategicValue: id == 11 ? 1000 : 0)).ToArray();
        for (int id = 0; id < 12; id++) areas[id] = areas[id] with { Neighbors = new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 12).ToArray() };
        areas[10] = areas[10] with { Neighbors = [9, 11, 12] };
        areas[12] = areas[12] with { Neighbors = [10, 13] };
        areas[13] = areas[13] with { Neighbors = [12, 14], Units = [unit(70, 200, 10, true)] };
        areas[14] = areas[14] with { Neighbors = [13] };
        areas[0] = areas[0] with { Units = [unit(71, 100, 4, false)] };
        var board = prepare(template with
        {
            Areas = areas,
            Topology = null,
            CampaignState = new()
            { Operations = [new(AiOperationKind.Landing, 0, 11, 1, 2, 20, 0)] }
        });
        check(board.Campaign.SeaControl.Operations.Any(o => o.SeaControl.Mode == AiSeaControlMode.Oceanic
                && o.SeaControl.SeaAreas.Contains(13)) && !board.Campaign.SeaControl.LandingReady,
            "landing preparation includes enemy navy within three sea cells of the first landing target");
        var outside = prepare(board with
        {
            Areas = areas.Select(a => a.Id == 13 ? a with { Units = [] }
            : a.Id == 14 ? a with { Units = [unit(72, 1000, 30, true)] } : a).ToArray()
        });
        check(outside.Campaign.SeaControl.LandingReady,
            "a fleet outside the target's configured three-cell sea neighborhood is not a phantom landing veto");
        var enRoute = prepare(board with
        {
            Areas = areas.Select(a => a.Id == 13 ? a with { Units = [] }
            : a.Id == 6 ? a with { Owner = 1, Alliance = 2, Units = [unit(73, 50, 1, true)] }
            : a.Id == 1 ? a with { Units = [unit(74, 1500, 80, true)] } : a).ToArray()
        });
        var task = enRoute.Campaign.SeaControl.Missions.First(m => m.Operation.SeaControl.Mode == AiSeaControlMode.Oceanic);
        check(task.Committed > task.Enemy && task.Own == 0 && !enRoute.Campaign.SeaControl.LandingReady,
            "a strong fleet assigned from the homeland is a future commitment, not already-established remote sea control");
        check(TacticalSeaControlPlanner.Plan(enRoute, new(), CancellationToken.None).Any(p => p.Action == AiAction.Move && p.UnitKey == 74),
            "a distant committed fleet actually approaches its route-control batch before invasion troops depart");
        var staged = new TacticalProposal(AiAction.Move, 0, 1, 0, 71, 100, "safe route-prefix staging", Destination: 1,
            Sequence: new([new(AiAction.Move, 0, 1, 71, 1, Embarkation: true)]));
        check(enRoute.Campaign.SeaControl.CanStage(enRoute.Areas[0].Units[0], 0, 1)
            && enRoute.Campaign.SeaControl.Allows(staged),
            "troops may stage on a verified safe route prefix while a remote naval-control batch is still being contested");
        check(enRoute.Campaign.SeaControl.CanStage(enRoute.Areas[0].Units[0], 0, 5),
            "a weak reachable naval shot within the passenger loss tolerance does not block an otherwise usable route prefix");
        var dangerousRoute = prepare(enRoute with { Areas = enRoute.Areas.Select(a => a.Id == 6
            ? a with { Units = [unit(73, 50, 40, true)] } : a).ToArray() });
        check(!dangerousRoute.Campaign.SeaControl.CanStage(dangerousRoute.Areas[0].Units[0], 0, 5),
            "a route prefix with excessive actual naval damage still waits for control or escort");
        var financialPause = new TacticalCampaignPlan(enRoute with
            { MaritimeFunding = new(enRoute.Money + 1, 0, true) }, CancellationToken.None);
        check(financialPause.SeaControl.Operations.Any(o => o.SeaControl.Mode == AiSeaControlMode.Oceanic && o.Activity == AiPlanActivity.Suspended)
            && financialPause.SeaControl.Missions.Where(m => m.Operation.SeaControl.Mode == AiSeaControlMode.Oceanic).All(m => m.Fleet.Count == 0),
            "an unaffordable urgent land front suspends new invasion and offensive oceanic commitments without dragging the available fleet out to sea");
        var fundedLandAndSea = new TacticalCampaignPlan(enRoute with
            { MaritimeFunding = new(1, 0, true) }, CancellationToken.None);
        check(fundedLandAndSea.SeaControl.Missions.Any(m => m.Operation.SeaControl.Mode == AiSeaControlMode.Oceanic
            && m.Operation.Activity == AiPlanActivity.Active && m.Fleet.Count > 0),
            "an affordable land or bridgehead reserve keeps the existing oceanic fleet and landing support active");
        var financialResume = new TacticalCampaignPlan(enRoute with
            { CampaignState = financialPause.State, MaritimeFunding = new(0, 0, false) }, CancellationToken.None);
        check(financialResume.State.Transitions.Any(t => t.Outcome == AiPlanOutcome.Resumed),
            "restored land safety and funds resume the original landing and naval objectives rather than replacing their identity");
        var advance = TacticalSeaControlPlanner.Plan(enRoute, new(), CancellationToken.None)
            .First(p => p.Action == AiAction.Move && p.UnitKey == 74);
        check(enRoute.Campaign.SeaControl.Allows(advance)
            && !enRoute.Campaign.SeaControl.Allows(advance with { NavalRegion = -1 }),
            "a committed regional fleet advances under its own task and cannot be diverted by an unrelated convoy order");
        var batches = prepare(board with
        {
            Areas = areas.Select(a => a.Id is 2 or 6 or 9
            ? a with { Owner = 1, Alliance = 2, Units = [unit(80 + a.Id, 200, 10, true)] } : a).ToArray()
        });
        check(batches.Campaign.SeaControl.Missions.Count >= 2
            && batches.Campaign.SeaControl.Missions.SelectMany(m => m.Enemies).Select(a => a.Id).Distinct().Count()
                == batches.Campaign.SeaControl.Missions.Sum(m => m.Enemies.Length),
            "long invasion routes create several bounded control batches without counting one enemy fleet twice");
        var nextBatch = prepare(batches with
        {
            Policy = batches.Policy with { SeaControlMaxPlans = 1 },
            Areas = batches.Areas.Select(a => a.Id == 1 ? a with { Units = [unit(95, 4000, 150, true)] }
                : a.Id == 2 ? a with { Units = [unit(96, 20, 1, true)] } : a).ToArray()
        });
        check(nextBatch.Campaign.SeaControl.Operations.Any(o => o.SeaControl.Mode == AiSeaControlMode.Oceanic),
            "an already-controlled nearshore batch does not consume the last active slot and starve later oceanic work");
    }

    private static void AssemblyChecks(TacticalSnapshot template, TacticalUnit troop, TacticalUnit ship, TacticalUnit strong,
        Func<TacticalSnapshot, TacticalSnapshot> prepare, Action<bool, string> check)
    {
        var clear = template.Areas.Select(a => a.Id == 2 ? a with { Owner = -1, Alliance = -1, Units = [] }
            : a.Id == 5 ? a with { Owner = 0, Alliance = 1, Units = [strong with { Key = 90 }] } : a).ToArray();
        var board = prepare(template with { Areas = clear });
        var unit = board.Areas[0].Units[0];
        var wrong = new TacticalProposal(AiAction.Move, 0, 5, 0, unit.Key, 100, "wrong coast", Destination: 5,
            Sequence: new([new(AiAction.Move, 0, 5, unit.Key, 5, Embarkation: true)]));
        // Give the same land coast two legal sea entries, only one with a ship.
        var two = prepare(board with
        {
            Areas = clear.Select(a => a.Id == 0 ? a with { Neighbors = [1, 5] }
            : a.Id == 1 ? a with { Units = [] } : a).ToArray()
        });
        var empty = wrong with { Target = 1, Destination = 1, Sequence = new([new(AiAction.Move, 0, 1, unit.Key, 1, Embarkation: true)]) };
        check(two.Campaign.SeaControl.Allows(empty) && two.Campaign.SeaControl.Allows(wrong),
            "cluster troops may use a low-loss adjacent sea entry without exact-tile naval cover");
        var waiting = prepare(template with { Areas = clear.Select(a => a.Id == 1 ? a with { Units = [] } : a).ToArray() });
        check(waiting.Campaign.SeaControl.Assembly.ContainsKey(90)
            && TacticalSeaControlPlanner.Plan(waiting, new(), CancellationToken.None).Any(p => p.UnitKey == 90 && p.Action == AiAction.Move),
            "a nearby available ship remains an eligible escort while troops may use a low-loss route");
        var paired = new TacticalCommand[] { new(AiAction.Move, 5, 1, 90, 1), new(AiAction.Move, 0, 1, unit.Key, 1, Embarkation: true) };
        check(waiting.Campaign.SeaControl.ProtectEmbarkation(paired)[1].RequiresEmbarkEscort,
            "a promised preceding naval move becomes a live escort-presence requirement on the actual embarkation");
    }
}
