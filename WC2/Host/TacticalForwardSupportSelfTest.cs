using WC2.AI;

namespace WC2;

internal static class TacticalForwardSupportSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Forward support: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, int attack, bool navy = false)
        {
            var def = new ArmyDef { id = 89000 + checked((int)key), name = "forward-" + key, hp = hp,
                minAttack = attack, maxAttack = attack, movement = 3, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.maxRange = 1000;
            return new(key, 0, def, hp, hp, 3, true, navy ? 0 : 1 << (int)CARRIER, 0, 0, 0, 0, 100, 0, 0);
        }
        var strong = Unit(1, 200, 10);
        var weak = Unit(2, 100, 3);
        var tasked = Unit(3, 100, 3);
        var areas = Enumerable.Range(0, 4).Select(id => new TacticalArea(id, 0, 1, true, false, false,
            id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
            new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 4).ToArray(),
            id == 0 ? [strong] : id == 1 ? [weak] : id == 2 ? [tasked] : [])).ToArray();
        var board = template with { Country = 0, Alliance = 1, Areas = areas, PostAttackPlanning = true,
            Maritime = null, Cards = [], TransportCards = [], Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND)] };
        TacticalProposal Rest(int area, TacticalUnit unit) => new(AiAction.Hold, area, area, 0, unit.Key, 1, "rest");
        var first = Rest(0, strong);
        var quiet = Rest(1, weak);
        var held = Rest(2, tasked);
        var move = new TacticalProposal(AiAction.Move, 2, 3, 0, tasked.Key, 20, "reinforce", Destination: 3);
        var plan = new TacticalPlan([first, quiet, held, move], 1, 4, 0, null);
        var sleeping = TacticalIdleBatch.Orders(plan, first, board);
        Check(sleeping.Select(c => c.UnitKey).SequenceEqual([strong.Key, weak.Key]),
            "resting a stronger unit batches the quiet weaker unit but retains another weaker unit's explicit support task");
        var open = board with { Areas = areas.Select(a => a.Id == 3 ? a with { Owner = -1, Alliance = -1 } : a).ToArray() };
        Check(TacticalIdleBatch.Orders(plan, first, open).All(c => c.UnitKey != weak.Key),
            "a weaker quiet-looking unit is not slept when it can still occupy reachable unowned territory");
        var stronger = board with { Areas = areas.Select(a => a.Id == 1 ? a with { Units = [Unit(2, 300, 20)] } : a).ToArray() };
        Check(TacticalIdleBatch.Orders(plan, first, stronger).All(c => c.UnitKey != weak.Key),
            "a stronger candidate does not inherit a weaker unit's end-action decision");
        var adjacentEnemy = board with { PersistentPlanning = true,
            Areas = [areas[0] with { Neighbors = [1], StrategicValue = 10 },
                areas[1] with { Owner = 1, Alliance = 2, Neighbors = [0], Units = [] }],
            Countries = [board.Countries[0], new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Expeditions = null, HarvestPreparations = null, CampaignState = new(), LandingCosts = [] };
        var adjacentPlan = TacticalPlanner.Plan(adjacentEnemy, new(), CancellationToken.None);
        Check(adjacentPlan.Proposals.Any(p => p.Action == AiAction.Move
            && p.Source == 0 && p.Destination == 1),
            "a reserve on ordinary low-value land still captures adjacent undefended enemy territory");
        var disarmed = strong with { Definition = TacticalDefinitions.Copy(strong.Definition), Movement = 1 };
        disarmed.Definition.combat.attack.range.maxRange = 0;
        var unreachableFire = Unit(8, 1000, 0);
        unreachableFire.Definition.combat.attack.range.maxRange = 0;
        var harmlessContact = adjacentEnemy with { Areas = [areas[0] with { Units = [disarmed], StrategicValue = 0, Neighbors = [1, 2] },
            areas[1] with { Owner = 1, Alliance = 2, Units = [], Neighbors = [0, 2] },
            areas[2] with { Owner = 1, Alliance = 2, Units = [unreachableFire], Neighbors = [0, 1, 3] },
            areas[3] with { Owner = 1, Alliance = 2, Units = [], Neighbors = [2] }] };
        Check(TacticalPlanner.Plan(harmlessContact, new(), CancellationToken.None).Proposals.Any(p => p.Action == AiAction.Move
            && p.Source == 0 && p.Destination == 1),
            "contact with an enemy unable to threaten the destination does not forbid an adjacent safe land capture");
        Check(!TacticalPlanner.Plan(harmlessContact with { Areas = harmlessContact.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = harmlessContact.Policy.GarrisonValueThreshold } : a).ToArray() },
            new(), CancellationToken.None).Proposals.Any(p => p.Action == AiAction.Move && p.Source == 0 && p.Destination == 1),
            "safe adjacent capture still leaves the last necessary high-value garrison in place");

        var vessel = Unit(4, 400, 8, navy: true);
        var crew = Unit(5, 100, 3);
        var crew2 = Unit(6, 100, 3);
        var ocean = board with { Areas = [areas[0] with { Sea = true, Neighbors = [1], Units = [vessel, crew, crew2] },
            areas[1] with { Sea = true, Owner = -1, Alliance = -1, Neighbors = [0, 2], Units = [] },
            areas[2] with { Owner = 1, Alliance = 2, Neighbors = [1], Units = [] }],
            Countries = [board.Countries[0], new(1, "enemy", 2, DEFEAT_TYPE.LAND)] };
        TacticalCommand Travel(TacticalUnit u) => new(AiAction.Move, 0, 1, u.Key, 1);
        TacticalProposal Mission(params TacticalCommand[] orders) => new(AiAction.Move, 0, 1, 0,
            orders[0].UnitKey, 100, "cohort", Destination: 1, Sequence: new(orders));
        var splitShip = Mission(Travel(vessel));
        var splitCrew = Mission(Travel(crew));
        var group = Mission(Travel(vessel), Travel(crew), Travel(crew2));
        Check(!TacticalLandingScreenPlanner.FilterGroups([splitShip, splitCrew], ocean).Any(),
            "neither the naval screen alone nor one passenger can peel away from a ready sea cohort");
        Check(TacticalLandingScreenPlanner.FilterGroups([group], ocean).Single() == group,
            "a complete same-destination naval screen and passenger group remains executable");
        var waiting = ocean with { Areas = ocean.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Select(u => u.Key == crew2.Key ? u with { Movement = 0 } : u).ToArray() } : a).ToArray() };
        Check(!TacticalLandingScreenPlanner.FilterGroups([group], waiting).Any(),
            "a screen waits for an exhausted passenger instead of silently leaving it behind");
        Check(TacticalLandingScreenPlanner.FilterGroups([splitShip], ocean with { PostAttackPlanning = false }).Single() == splitShip,
            "v2 preserves its previous independent naval movement for comparison");
        var landing = Mission(new TacticalCommand(AiAction.Move, 0, 2, crew.Key, 2));
        Check(TacticalLandingScreenPlanner.FilterGroups([landing], ocean).Single() == landing,
            "a transport may land while its naval cover stays at sea rather than forcing a ship onto land");
        var routes = new TacticalSeaRoutes(new(ocean, CancellationToken.None), new double[3]);
        Check(routes.Find(ocean.Areas[0], crew)?.First == 1,
            "an unowned ordinary sea tile is a legal corridor to a hostile landing");
        var port = ocean with { Areas = ocean.Areas.Select(a => a.Id == 1 ? a with { Type = PORT } : a).ToArray() };
        Check(new TacticalSeaRoutes(new(port, CancellationToken.None), new double[3]).FindPort(port.Areas[0], crew)?.Landing == 1,
            "an unowned port is independently targetable without naval recruitment metadata");
        return checks;
    }
}
