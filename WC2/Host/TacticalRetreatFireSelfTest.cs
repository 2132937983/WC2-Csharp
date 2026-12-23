using WC2.AI;

namespace WC2;

internal static class TacticalRetreatFireSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Retreat and fire: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack, ushort min, ushort max, int movement)
        {
            var def = new ArmyDef { id = 88000 + checked((int)key), name = "retreat-" + key,
                hp = 100, movement = movement, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.minRange = min; def.combat.attack.range.maxRange = max;
            def.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            def.combat.counter.range.minRange = 1000; def.combat.counter.range.maxRange = 0;
            return new(key, 0, def, 100, 100, movement, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var gun = Unit(0, 6, 2000, 2000, 3);
        int[][] links = [[1, 2, 3], [0], [0], [0, 5], [5], [3, 4]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id is 0 or 2 ? 0 : 1,
            id is 0 or 2 ? 1 : 2, true, false, false, id * 100, 0,
            id == 3 ? LARGE_CITY : NORMAL, NO_INSTALLATION, 0, id == 3 ? 5 : 0, id == 3 ? 3 : 0,
            neighbors, id == 0 ? [gun] : id == 1 ? [Unit(1, 10, 0, 1000, 1)]
                : id == 4 ? [Unit(4, 20, 0, 2000, 1)] : [], StrategicValue: id == 3 ? 200 : 0)).ToArray();
        var board = template with { Country = 0, Alliance = 1, PostAttackPlanning = true, Areas = areas,
            Cards = [], TransportCards = [], GarrisonReserved = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { CombatDepth = 0, Workers = 1, PlanningNodes = 65536, ExtinctionBonus = 0 } };
        TacticalProposal Remedy(TacticalSnapshot s) => TacticalRetreatFirePlanner.Plan(new(s, CancellationToken.None), [0]).FirstOrDefault();
        var remedy = Remedy(board);
        Check(remedy?.Destination == 2 && remedy.Sequence.Commands.Count == 2
            && remedy.Sequence.Commands[1].Target == 1,
            "the dedicated blind-spot search retains a complete legal move-and-fire remedy against the touching enemy");
        var raid = TacticalCaptureRaid.Plan(new(board, CancellationToken.None), areas[0], areas[3], gun, 2, 3, 50);
        Check(raid != null && raid.Score > remedy.Score,
            "the regression fixture reproduces an attractive capture-return plan outscoring useful retreat fire");
        var plan = TacticalPlanner.Plan(board, new(), CancellationToken.None);
        Check(plan.Proposals.First().ResolvesBlindSpot && plan.Proposals.First().Destination == 2
            && !plan.Proposals.Any(p => p.UnitKey == gun.Key && p.Reason == "capture exposed territory and withdraw"),
            "actual v3 planning chooses retreat and fire instead of spending the same unit's AP on capture and return");
        Check(TacticalPlanner.Plan(board with { PostAttackPlanning = false }, new(), CancellationToken.None)
            .Proposals.Any(p => p.Reason == "capture exposed territory and withdraw")
            && Remedy(board with { PostAttackPlanning = false }) == null,
            "v2 keeps its previous raid and retreat evaluation for comparison");
        var melee = board with { Areas = areas.Select(a => a.Id == 0
            ? a with { Units = [Unit(0, 6, 0, 1000, 3)] } : a).ToArray() };
        Check(Remedy(melee) == null, "melee units are never assigned minimum-range retreats");
        Check(Remedy(board with { Areas = areas.Select(a => a.Id == 0
            ? a with { Units = [gun with { Movement = 1 }] } : a).ToArray() }) == null,
            "a retreat that exhausts attack AP does not reserve the unit or suppress its other legal tasks");
        Check(Remedy(board with { Areas = areas.Select(a => a.Id == 2 ? a with { Enabled = false } : a).ToArray() }) == null,
            "a blocked safe firing tile cannot be replaced by a suicidal retreat into the exposed city");
        var lethalCounter = TacticalDefinitions.Copy(areas[1].Units[0].Definition);
        lethalCounter.combat.counter.range.minRange = 0; lethalCounter.combat.counter.range.maxRange = 2000;
        lethalCounter.minAttack = lethalCounter.maxAttack = 50;
        Check(Remedy(board with { Areas = areas.Select(a => a.Id == 1
            ? a with { Units = [a.Units[0] with { Definition = lethalCounter }] } : a).ToArray() }) == null,
            "a retreat-and-fire forecast with lethal retaliation does not gain special task priority");
        var other = raid with { UnitKey = 99, Sequence = new(raid.Sequence.Commands.Select(c => c with { UnitKey = 99 })) };
        Check(TacticalRetreatFirePlanner.Filter([remedy, raid, other]).Contains(other),
            "reserving one blind-spot unit does not suppress another unit's profitable capture-return plan");
        var combined = remedy with { ResolvesBlindSpot = false, Reason = "combined fire" };
        Check(TacticalRetreatFirePlanner.Filter([remedy, combined]).Contains(combined),
            "multi-unit combat alternatives that include the required local shot remain selectable");
        Check(TacticalRetreatFirePlanner.Filter([raid]).Single() == raid,
            "without a verified useful remedy the filter leaves ordinary occupation decisions unchanged");
        var decisive = board with { Countries = [board.Countries[0], board.Countries[1] with { Defeat = DEFEAT_TYPE.CORE }] };
        Check(TacticalRetreatFirePlanner.Filter([remedy, raid], decisive).Contains(raid),
            "capturing the last enemy core retains its decisive elimination priority over an optional local retreat");
        Check(!TacticalRetreatFirePlanner.Plan(new(board, CancellationToken.None, workLimit: 2), [0]).Any(),
            "an incomplete retreat search never reserves a unit for an unverified shot");
        return checks;
    }
}
