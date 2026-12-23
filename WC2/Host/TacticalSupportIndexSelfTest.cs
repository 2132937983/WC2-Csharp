using WC2.AI;

namespace WC2;

internal static class TacticalSupportIndexSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Support index: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var definition = new ArmyDef { id = 986000, hp = 100, movement = 3, minAttack = 5, maxAttack = 5 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        definition.combat.attack.range.maxRange = 3000;
        var areas = Enumerable.Range(0, 128).Select(id => new TacticalArea(id, 0, 1, true, false, false,
            id * 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
            new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 128).ToArray(),
            Enumerable.Range(0, 4).Select(slot => new TacticalUnit(id * 4 + slot, slot, definition,
                100, 100, 3, true, 0, 0, 0, 0, 0, 100, 0, 0)).ToArray())).ToArray();
        foreach (int nodes in new[] { 512, 65536 })
        {
            var board = template with { Country = 0, Areas = areas, PostAttackPlanning = true,
                Policy = template.Policy with { PlanningNodes = nodes } };
            var index = new TacticalSupportIndex(board);
            int[] targets = [31, 64, 100];
            var legacy = index.Query(targets, out int legacyWork, reuseRanges: false);
            int before = index.RangeComputations;
            var first = index.Query(targets, out int firstWork);
            int coldComputations = index.RangeComputations - before;
            var warm = index.Query(targets, out int warmWork);
            Check(legacy.SequenceEqual(first) && legacy.SequenceEqual(warm) && legacyWork == firstWork && firstWork == warmWork,
                $"quota={nodes}: support range sharing preserves the exact roster and work debit including incomplete cutoffs");
            Check(coldComputations < areas.Sum(a => a.Units.Length) && index.RangeHits > 0,
                $"quota={nodes}: repeated same-range stack members and sector checks reuse completed topology walks");
            int beforeQueries = index.QueryComputations;
            var sameGoals = index.Query([100, 31, 64, 31], out int sameWork);
            Check(index.QueryComputations == beforeQueries && index.QueryHits > 0
                && sameGoals.SequenceEqual(legacy) && sameWork == legacyWork,
                $"quota={nodes}: equivalent goal sets reuse the whole dense roster and retain the exact logical work");
            var changed = board with { Areas = areas.Select(a => a.Id == 31 ? a with
                { Units = a.Units.Select(u => u with { Active = false, Movement = 0 }).ToArray() } : a).ToArray() };
            var fresh = new TacticalSupportIndex(changed);
            Check(fresh.Query(targets).SequenceEqual(fresh.Query(targets, out _, reuseRanges: false))
                && !fresh.Query(targets).Any(p => p.Area == 31),
                $"quota={nodes}: a changed snapshot rebuilds support availability instead of reusing an obsolete roster");
            var errors = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.For(0, 8, i =>
            {
                int[] goals = [20 + i, 70 + i];
                var expected = index.Query(goals, out int oldWork, reuseRanges: false);
                var actual = index.Query(goals, out int newWork);
                if (!actual.SequenceEqual(expected) || oldWork != newWork) errors.Add("mismatch");
            });
            Check(errors.IsEmpty, $"quota={nodes}: parallel sectors share immutable ranges while retaining independent work ledgers");
        }
        var threatBoard = template with { Country = 0, Alliance = 1, PostAttackPlanning = true,
            Areas = areas.Take(16).Select(a => a with { Neighbors = a.Neighbors.Where(n => n < 16).ToArray(),
                Owner = a.Id < 8 ? 0 : 1, Alliance = a.Id < 8 ? 1 : 2 }).ToArray() };
        var defender = threatBoard.Areas[7].Units[0];
        var cold = new TacticalRules(threatBoard, CancellationToken.None);
        var expectedThreat = TacticalThreatField.ForUnitUncached(cold, 7, defender);
        int cost = cold.WorkUsed;
        foreach (bool shared in new[] { false, true })
        {
            var query = new TacticalRules(threatBoard, CancellationToken.None,
                sharedBudget: shared ? new TacticalWorkBudget(cost * 3) : null);
            var firstThreat = TacticalThreatField.ForUnit(query, 7, defender);
            int firstWork = query.WorkUsed;
            var secondThreat = TacticalThreatField.ForUnit(query, 7, defender);
            Check(expectedThreat == firstThreat && firstThreat == secondThreat && firstWork == cost
                && query.WorkUsed == cost * 2,
                $"shared={shared}: identical threat queries reuse results without changing damage or the bounded search allowance");
        }
        if (Environment.GetEnvironmentVariable("WC2_AI_PERF") == "1")
            foreach (bool reuse in new[] { false, true })
            {
                var query = new TacticalRules(threatBoard, CancellationToken.None);
                long before = GC.GetAllocatedBytesForCurrentThread();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 100; i++)
                {
                    var result = reuse ? TacticalThreatField.ForUnit(query, 7, defender)
                        : TacticalThreatField.ForUnitUncached(query, 7, defender);
                    if (result != expectedThreat) throw new InvalidOperationException("Threat cache changed damage");
                }
                Console.WriteLine($"PERF threat repeated=100 cached={reuse} ms={watch.Elapsed.TotalMilliseconds:0.000} bytes={GC.GetAllocatedBytesForCurrentThread() - before} work={query.WorkUsed}");
            }
        return checks;
    }
}
