using WC2.AI;

namespace WC2;

internal static class TacticalReuseSelfTest
{
    internal static int Run(TacticalSnapshot template, CCountry owner, CArmy liveUnit)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical reuse: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        TacticalCapture Capture(TacticalCaptureContext context)
        {
            var capture = new TacticalCapture(g_GameManager, g_Scene, owner, context);
            while (!capture.Step()) { }
            return capture;
        }
        var identity = new TacticalCaptureContext();
        using (var first = Capture(identity))
        {
            liveUnit.hp--;
            using var second = Capture(identity);
            Check(first.Snapshot.Areas[0].Units[0].Key == second.Snapshot.Areas[0].Units[0].Key
                && first.Snapshot.Areas[0].Units[0].Hp == second.Snapshot.Areas[0].Units[0].Hp + 1,
                "incremental capture keeps stable unit identity and detached old HP");
            Check(!ReferenceEquals(first.Snapshot.Areas[0], second.Snapshot.Areas[0])
                && ReferenceEquals(first.Snapshot.Areas[1], second.Snapshot.Areas[1]),
                "changed areas refresh while unchanged area snapshots are reused");
            liveUnit.hp++;
        }
        var prototype = template.Areas[0].Units[0];
        var quota = new TacticalRules(template, CancellationToken.None, workLimit: 8);
        Check(!quota.ChargeCachedWork(9) && quota.WorkUsed == 0 && quota.ChargeCachedWork(5)
            && quota.WorkUsed == 5 && !quota.ChargeCachedWork(4) && quota.TryWork(),
            "cached work is charged atomically and cannot consume or exceed an insufficient remaining budget");
        var areas = Enumerable.Range(0, 4).Select(id => new TacticalArea(id, id % 2, id % 2 + 1,
            true, false, false, id * 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0,
            [id % 2 == 0 ? id + 1 : id - 1], [prototype with { Key = id }])).ToArray();
        foreach (int depth in new[] { 0, 3 })
        {
            var board = template with
            {
                Areas = areas, Cards = [], Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
                Policy = template.Policy with { CombatDepth = depth, Workers = 2 }
            };
            var budget = new AiBudgetState();
            var original = TacticalPlanner.Plan(board, budget, CancellationToken.None);
            var repeated = TacticalPlanner.Plan(board, budget, CancellationToken.None, original.Cache);
            Check(repeated.ReusedZones == 2 && repeated.Proposals.SequenceEqual(original.Proposals),
                $"v{(depth == 0 ? 1 : 2)} reuses unchanged sectors without changing decisions");
            Check(repeated.ReusedThreats == 2,
                "unchanged enemy threat projections are reused with the original logical search cost");
            var changed = (TacticalArea[])areas.Clone();
            changed[1] = changed[1] with { Units = [changed[1].Units[0] with { Hp = 75 }] };
            var next = board with { Areas = changed, Revision = board.Revision + 1 };
            var warm = TacticalPlanner.Plan(next, budget, CancellationToken.None, original.Cache);
            var cold = TacticalPlanner.Plan(next, budget, CancellationToken.None);
            Check(warm.ReusedZones == 1 && warm.Proposals.SequenceEqual(cold.Proposals),
                $"v{(depth == 0 ? 1 : 2)} replans the affected sector and preserves the disconnected sector");
            Check(warm.ReusedThreats == 1,
                "an enemy HP change invalidates its threat contribution while the remote projection remains reusable");
            var anotherTurn = TacticalPlanner.Plan(board with { Turn = board.Turn + 1 }, budget,
                CancellationToken.None, original.Cache);
            Check(anotherTurn.ReusedZones == 0, "sector plans never survive a turn change");
        }
        var circle = TacticalDefinitions.Copy(prototype.Definition);
        circle.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
        circle.combat.attack.range.maxRange = 2000;
        var distant = (TacticalArea[])areas.Clone();
        distant[0] = distant[0] with { Units = [prototype with { Key = 0, Definition = circle }] };
        distant[2] = distant[2] with { X = 5000 };
        distant[3] = distant[3] with { X = 5100 };
        var ranged = template with
        {
            Areas = distant, Cards = [], Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { CombatDepth = 3 }
        };
        var rangedPlan = TacticalPlanner.Plan(ranged, new(), CancellationToken.None);
        var remoteHp = (TacticalArea[])distant.Clone();
        remoteHp[3] = remoteHp[3] with { Units = [remoteHp[3].Units[0] with { Hp = 75 }] };
        var rangedNext = ranged with { Areas = remoteHp };
        var rangedWarm = TacticalPlanner.Plan(rangedNext, new(), CancellationToken.None, rangedPlan.Cache);
        Check(rangedWarm.ReusedZones == 1
            && rangedWarm.Proposals.SequenceEqual(TacticalPlanner.Plan(rangedNext, new(), CancellationToken.None).Proposals),
            "a circle range scan does not invalidate its sector for unrelated remote HP changes");
        remoteHp[3] = remoteHp[3] with { X = 150 };
        var changedGeometry = ranged with { Areas = remoteHp };
        var geometryWarm = TacticalPlanner.Plan(changedGeometry, new(), CancellationToken.None, rangedPlan.Cache);
        Check(geometryWarm.ReusedZones == 0 && geometryWarm.Proposals.SequenceEqual(
                TacticalPlanner.Plan(changedGeometry, new(), CancellationToken.None).Proposals),
            "changed geometry still invalidates a previously out-of-range circle target");

        var progress = new TacticalTurnProgress();
        int movement = liveUnit.movement;
        bool active = liveUnit.active;
        liveUnit.active = true;
        liveUnit.movement = liveUnit.basicAbilities.movement;
        progress.Begin(owner, 12);
        progress.Observe([liveUnit]);
        Check(progress.Read() == 0, "turn progress starts at zero rather than a fake pending percentage");
        liveUnit.movement = 0;
        int advanced = progress.Read();
        liveUnit.movement = liveUnit.basicAbilities.movement;
        var newUnit = new CArmy { country = owner, basicAbilities = liveUnit.basicAbilities,
            hp = 100, active = true, movement = liveUnit.movement };
        progress.Observe([liveUnit, newUnit]);
        Check(advanced > 0 && progress.Read() >= advanced,
            "kill refunds and freshly drafted units never move turn progress backwards");
        progress.Begin(owner, 12);
        Check(progress.Read() >= advanced, "same-turn replanning does not reset progress");
        progress.Complete();
        Check(progress.Read() == 10, "progress reaches full only when the turn has no more actions");
        progress.Begin(owner, 13);
        Check(progress.Read() == 0, "a new turn resets progress");
        liveUnit.movement = movement;
        liveUnit.active = active;
        return checks;
    }
}
