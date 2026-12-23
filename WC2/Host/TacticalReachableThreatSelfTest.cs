using WC2.AI;

namespace WC2;

internal static class TacticalReachableThreatSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Reachable threats: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, bool navy, int movement, ushort range)
        {
            var def = new ArmyDef { id = 86000 + checked((int)key), name = "threat-" + key, hp = 100,
                movement = movement, minAttack = 10, maxAttack = 10, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.maxRange = range;
            return new(key, 0, def, 100, 100, movement, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var own = Unit(1, false, 2, 1000);
        var navy = Unit(2, true, 3, 1000);
        var board = template with { Country = 0, Alliance = 1, PostAttackPlanning = true,
            Cards = [], TransportCards = [], Policy = template.Policy with { OccupationThreatMode = 0 },
            Areas = [new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [own]),
                new(1, 1, 2, true, true, false, 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [0, 2], []),
                new(2, 1, 2, true, true, false, 200, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [navy])],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)] };
        OccupationRisk Risk(TacticalSnapshot s) => TacticalOccupation.Assess(new(s, CancellationToken.None),
            s.Areas[0], s.Areas[0], own);
        Check(Risk(board) is { Complete: true, Attackers: 0, Damage: 0 },
            "a nearby short-range navy cannot threaten land when its only approach exhausts its sea movement");
        Check(Risk(board with { PostAttackPlanning = false }).Attackers == 1,
            "v2 retains its old basic proximity estimator for comparison");
        var rangedNavy = Unit(2, true, 3, 2000);
        var ranged = board with { Areas = [board.Areas[0], board.Areas[1], board.Areas[2] with { Units = [rangedNavy] }] };
        Check(Risk(ranged).Attackers == 1,
            "a navy that can actually fire across the strait still contributes its threat");
        var noThreat = TacticalAdvanceForces.Assess(new(board, CancellationToken.None), [2], [0], new HashSet<long> { own.Key });
        var realThreat = TacticalAdvanceForces.Assess(new(ranged, CancellationToken.None), [2], [0], new HashSet<long> { own.Key });
        Check(noThreat is { Complete: true, EnemyPower: 0, Incoming: 0 } && realThreat.EnemyPower > 0,
            "formation superiority counts only enemies able to hit one of the projected friendly positions");
        var land = board with { Areas = board.Areas.Select(a => a.Id == 0 ? a : a with { Sea = false,
            Units = a.Id == 2 ? [Unit(3, false, 1, 1000)] : [] }).ToArray() };
        Check(Risk(land).Attackers == 0,
            "the same threat gate excludes a land unit that cannot approach and still attack");
        var mobileLand = land with { Areas = land.Areas.Select(a => a.Id == 2
            ? a with { Units = [Unit(3, false, 2, 1000)] } : a).ToArray() };
        Check(Risk(mobileLand).Attackers == 1,
            "legal move-then-fire by an enemy land unit is included rather than checking only its current range");
        var costlyAir = Unit(4, true, 2, 5000);
        costlyAir.Definition.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
        costlyAir.Definition.combat.attack.attackCost = 3;
        Check(Risk(board with { Areas = [board.Areas[0], board.Areas[1], board.Areas[2] with { Units = [costlyAir] }] }).Attackers == 0,
            "an enemy with insufficient next-turn AP for its configured attack cost is not an available attacker");
        var shortCounter = Unit(20, false, 3, 1000);
        var blindGun = Unit(21, false, 1, 3000);
        blindGun.Definition.combat.attack.range.minRange = 1500;
        var approachBoard = board with { AdaptivePlanning = true, PersistentPlanning = true,
            Policy = board.Policy with { OccupationThreatMode = 1 },
            Areas = Enumerable.Range(0, 4).Select(id => new TacticalArea(id, id == 0 ? 0 : 1,
                id == 0 ? 1 : 2, true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
                new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 4).ToArray(),
                id == 0 ? [shortCounter] : id == 3 ? [blindGun] : [])).ToArray() };
        var approachRules = new TacticalRules(approachBoard, CancellationToken.None);
        var routes = approachRules.Reachable(approachBoard.Areas[0], shortCounter);
        Check(routes.ContainsKey(2) && routes[2].First == 1,
            "multi-step land movement enumerates the final close-range endpoint beyond its first exposed hop");
        var intermediate = TacticalOccupation.Assess(new(approachBoard, CancellationToken.None),
            approachBoard.Areas[0], approachBoard.Areas[1], shortCounter);
        var close = TacticalOccupation.Assess(new(approachBoard, CancellationToken.None),
            approachBoard.Areas[0], approachBoard.Areas[2], shortCounter);
        Check(intermediate.Complete && intermediate.Damage > 0 && close.Complete && close.Damage == 0,
            "crossing a firing band can finish safely in the minimum-range blind spot when retreating consumes the enemy attack AP");
        var retreatGun = blindGun with { Definition = TacticalDefinitions.Copy(blindGun.Definition) };
        retreatGun.Definition.movement = 2;
        var retreatBoard = approachBoard with { Areas = approachBoard.Areas.Select(a => a.Id == 3
            ? a with { Units = [retreatGun], Neighbors = [2, 4] } : a).Append(
                new TacticalArea(4, 1, 2, true, false, false, 400, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [3], [])).ToArray() };
        Check(TacticalOccupation.Assess(new(retreatBoard, CancellationToken.None), retreatBoard.Areas[0],
            retreatBoard.Areas[2], shortCounter).Damage > 0,
            "a minimum-range blind spot is not assumed safe when the enemy can actually retreat and fire next turn");
        return checks;
    }
}
