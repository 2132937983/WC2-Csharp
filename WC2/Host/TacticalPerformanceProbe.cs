using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WC2.AI;

namespace WC2;

/// <summary>Optional detached benchmark: WC2_AI_PERF=1 with --test-tactical-ai.
/// Output fingerprints let optimization runs compare exact bounded results,
/// including partial searches. It never runs in ordinary gameplay.</summary>
internal static class TacticalPerformanceProbe
{
    internal static void Run(TacticalSnapshot template)
    {
        if (Environment.GetEnvironmentVariable("WC2_AI_PERF") != "1") return;
        var definition = new ArmyDef { id = 990001, hp = 150, movement = 3, minAttack = 5, maxAttack = 8 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        definition.combat.attack.range.maxRange = 2000;
        var scope = Enumerable.Range(0, 64).ToHashSet();
        foreach (int size in new[] { 64, 4096 })
        foreach (int quota in new[] { 128, 4096, 32768 })
        {
            var areas = Enumerable.Range(0, size).Select(id =>
            {
                int x = id % 8, y = id / 8;
                bool opponent = id < 64 && x >= 4;
                int[] neighbors = id >= 64 ? [] : new[]
                {
                    x > 0 ? id - 1 : -1, x < 7 ? id + 1 : -1,
                    y > 0 ? id - 8 : -1, y < 7 ? id + 8 : -1
                }.Where(n => n >= 0).ToArray();
                TacticalUnit[] units = id >= 64 ? [] : [new(id + 1, 0, definition,
                    90 + id % 61, 150, 3, true, 0, 0, 0, 0, 0, 100, 0, 0)];
                return new TacticalArea(id, opponent ? 1 : 0, opponent ? 2 : 1, true, false, false,
                    x * 100, y * 100, NORMAL, NO_INSTALLATION, 0, 0, 0, neighbors, units, StrategicValue: 100);
            }).ToArray();
            var board = template with
            {
                Areas = areas, Country = 0, Alliance = 1, AdaptivePlanning = true,
                Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "opponent", 2, DEFEAT_TYPE.LAND)],
                EnemyProduction = [], Policy = new() { ResponseActions = 48 }
            };
            for (int warmup = 0; warmup < 4; warmup++)
                TacticalEnemyResponse.Evaluate(board, scope, quota, CancellationToken.None);
            GC.Collect();
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            TacticalResponse result = null;
            for (int iteration = 0; iteration < 16; iteration++)
                result = TacticalEnemyResponse.Evaluate(board, scope, quota, CancellationToken.None);
            clock.Stop();
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            string state = result.Loss.ToString("R", CultureInfo.InvariantCulture) + "/" + result.Complete + "/"
                + string.Join(";", scope.Select(id => result.Board.Areas[id]).Select(a =>
                    $"{a.Id}:{a.Owner}:{a.Alliance}:" + string.Join(",", a.Units.Select(u => $"{u.Key}/{u.Hp}/{u.Movement}/{u.Slot}"))));
            string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state)));
            Console.WriteLine(FormattableString.Invariant(
                $"PERF response size={size} quota={quota} ms={clock.Elapsed.TotalMilliseconds / 16:0.000} bytes={allocated / 16} digest={digest}"));
        }
        var dense = template with { Country = 0, PostAttackPlanning = true,
            Policy = new() { PlanningNodes = 262144 }, Areas = Enumerable.Range(0, 512).Select(id =>
                new TacticalArea(id, 0, 1, true, false, false, id % 32 * 100, id / 32 * 100, NORMAL,
                    NO_INSTALLATION, 0, 0, 0, new[] { id % 32 > 0 ? id - 1 : -1, id % 32 < 31 ? id + 1 : -1,
                        id >= 32 ? id - 32 : -1, id < 480 ? id + 32 : -1 }.Where(n => n >= 0).ToArray(),
                    Enumerable.Range(0, 4).Select(slot => new TacticalUnit(id * 4 + slot, slot, definition,
                        100, 150, 3, true, 0, 0, 0, 0, 0, 100, 0, 0)).ToArray())).ToArray() };
        var index = new TacticalSupportIndex(dense);
        int[] objectives = [100, 200, 300, 400];
        index.Query(objectives); // warm only the immutable range index
        string expected = null;
        foreach (bool reuse in new[] { false, true })
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            (int Area, TacticalUnit Unit)[] result = null;
            int used = 0;
            for (int iteration = 0; iteration < 16; iteration++) result = index.Query(objectives, out used, reuse);
            string state = used + ":" + string.Join(',', result.Select(p => p.Unit.Key));
            string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state)));
            if (expected != null && expected != digest) throw new InvalidOperationException("Support benchmark changed the bounded result");
            expected = digest;
            Console.WriteLine(FormattableString.Invariant($"PERF support units=2048 cached={reuse} ms={watch.Elapsed.TotalMilliseconds / 16:0.000} bytes={(GC.GetAllocatedBytesForCurrentThread() - before) / 16} work={used} digest={digest}"));
        }
    }
}
