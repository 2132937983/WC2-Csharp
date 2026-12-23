using WC2.AI;

namespace WC2;

internal static class TacticalAdvanceSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical advance: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack, int movement = 1)
        {
            var definition = new ArmyDef { id = 81000 + checked((int)key), name = "advance-" + key,
                hp = 100, movement = movement, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            definition.combat.counter.range.maxRange = 1000;
            return new(key, 0, definition, 100, 100, movement, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var troops = Enumerable.Range(0, 3).Select(i => Unit(i, 10) with { Slot = i }).ToArray();
        var enemy = Unit(9, 6);
        enemy.Definition.combat.attack.range.maxRange = 3000;
        var board = template with
        {
            Country = 0, Alliance = 1, Cards = [], TransportCards = [],
            Areas = Enumerable.Range(0, 4).Select(id => new TacticalArea(id, id == 3 ? 1 : 0,
                id == 3 ? 2 : 1, true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0,
                new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 4).ToArray(),
                id == 0 ? troops : id == 3 ? [enemy] : [])).ToArray(),
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { CombatDepth = 0, Workers = 1, PlanningNodes = 65536 }
        };
        double Value(TacticalSnapshot s, int source = 0, int destination = 1) =>
            new TacticalFrontlineAdvance(new(s, CancellationToken.None))
                .Value(s.Areas[source], s.Areas[destination], s.Areas[source].Units[0]);
        Check(Value(board) > 0,
            "a superior formation can stage with one intervening tile despite incoming ranged pressure");
        foreach (int depth in new[] { 0, 3 })
        {
            var plan = TacticalPlanner.Plan(board with { Policy = board.Policy with { CombatDepth = depth } },
                new(), CancellationToken.None);
            Check(plan.Proposals.First().Action == AiAction.Move && plan.Proposals.First().Destination == 1
                && plan.Proposals.First().Reason == "advance a superior local formation",
                $"combat depth {depth}: the formation advances instead of resting two empty tiles from the enemy");
        }
        var committed = board with { SupportMoved = troops.Select(u => u.Key).ToArray() };
        Check(TacticalPlanner.Plan(committed, new(), CancellationToken.None).Proposals.Any(p =>
            p.Reason == "advance a superior local formation"),
            "a previous support movement does not freeze a strictly closer safe local advance");
        var alone = board with { Areas = board.Areas.Select(a => a.Id == 0 ? a with { Units = [troops[0]] } : a).ToArray() };
        Check(Value(alone) == 0,
            "one unsupported unit does not claim a formation advantage");
        var weak = board with { Areas = board.Areas.Select(a => a.Id == 0 ? a with
            { Units = a.Units.Select(u => Unit(u.Key, 1) with { Slot = u.Slot }).ToArray() } : a).ToArray() };
        Check(Value(weak) == 0,
            "multiple weak troops do not pass local superiority by headcount alone");
        var unavailable = board with { Areas = board.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Select(u => u.Key == 0 ? u : u with { Movement = 0 }).ToArray() } : a).ToArray() };
        Check(Value(unavailable) == 0,
            "rear troops unable to reach the assembly tile or cover the enemy do not inflate supporting strength");
        var wounded = board with { Areas = board.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Select(u => u.Key == 0 ? u with { Hp = 15 } : u).ToArray() } : a).ToArray() };
        Check(Value(wounded) == 0,
            "local superiority does not send a critically wounded lead unit into a likely lethal advance");
        var anchor = board with { Areas = board.Areas.Select(a => a.Id == 0
            ? a with { StrategicValue = 200, Units = [troops[0]] }
            : a.Id == 1 ? a with { Units = [troops[1], troops[2]] } : a).ToArray() };
        Check(Value(anchor) == 0,
            "advancing a formation never strips the final guard from a high-value source");
        var unavailableGuard = alone with { Areas = alone.Areas.Append(new TacticalArea(4, 0, 1, true, false,
            false, -100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [troops[1]], StrategicValue: 200))
            .Select(a => a.Id == 1 ? a with { Neighbors = [0, 2, 4] } : a).ToArray() };
        Check(Value(unavailableGuard) == 0,
            "another area's mandatory last guard is not counted as a mobile supporting unit");
        var engaged = board with { Areas = board.Areas.Append(new TacticalArea(4, 1, 2, true, false,
            false, -100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [0], [Unit(10, 2)]))
            .Select(a => a.Id == 0 ? a with { Neighbors = [1, 4] } : a).ToArray() };
        Check(Value(engaged) == 0,
            "local advance does not pull units away from their existing adjacent engagement");
        var blind = board with { Areas = board.Areas.Select(a => a.Id == 0 ? a with { Units = [] }
            : a.Id == 1 ? a with { Units = troops.Select(u => u with
                { Definition = TacticalDefinitions.Copy(u.Definition) }).ToArray() } : a).ToArray() };
        foreach (var unit in blind.Areas[1].Units) unit.Definition.combat.attack.range.minRange = 2000;
        Check(Value(blind, 1, 2) == 0,
            "minimum-range weapons retain their required spacing rather than advancing into an adjacent blind spot");
        Check(Value(board with { Policy = board.Policy with { AdvanceStrengthRatio = 10 } }) == 0,
            "the local superiority threshold is configurable independently of general assault rules");
        return checks;
    }
}
