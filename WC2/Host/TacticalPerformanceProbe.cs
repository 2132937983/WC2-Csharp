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
        var conquestBoard = template with { Country = 0, Alliance = 1,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "other", 2, DEFEAT_TYPE.CORE)],
            Areas = Enumerable.Range(0, 4096).Select(id => new TacticalArea(id, id == 0 ? 0 : 1, id == 0 ? 1 : 2,
                true, id != 0 && id != 4095, false, id, 0, id == 4095 ? LARGE_CITY : NORMAL,
                NO_INSTALLATION, 0, 0, 0, [], [])).ToArray() };
        int expectedConquests = -1;
        foreach (bool indexed in new[] { false, true })
        {
            var query = new TacticalRules(conquestBoard, CancellationToken.None);
            int conquests = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            for (int iteration = 0; iteration < 2048; iteration++)
            {
                var target = conquestBoard.Areas[iteration % 64 == 0 ? 4095 : 1 + iteration % 32];
                if (indexed ? query.WouldEliminate(target, true) : TacticalDefeatRules.AfterClear(conquestBoard, target, true)) conquests++;
            }
            if (expectedConquests >= 0 && expectedConquests != conquests) throw new InvalidOperationException("Conquest index changed exact defeat outcomes");
            expectedConquests = conquests;
            Console.WriteLine(FormattableString.Invariant($"PERF conquest areas=4096 queries=2048 indexed={indexed} ms={watch.Elapsed.TotalMilliseconds:0.000} bytes={GC.GetAllocatedBytesForCurrentThread() - before} results={conquests}"));
        }
        var definition = new ArmyDef { id = 990001, hp = 150, movement = 3, minAttack = 5, maxAttack = 8 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        definition.combat.attack.range.maxRange = 2000;
        FundingAndOccupation(template, definition);
        LandFundingAndFiring(template, definition);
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
        var larger = dense with { Areas = Enumerable.Range(0, 2048).Select(id =>
        {
            int offset = id / 512 * 512;
            var area = dense.Areas[id % 512];
            return area with { Id = id, Y = area.Y + offset * 100, Neighbors = area.Neighbors.Select(n => n + offset).ToArray(),
                Units = area.Units.Select((u, slot) => u with { Key = id * 4 + slot }).ToArray() };
        }).ToArray() };
        foreach (var board in new[] { dense, larger })
        {
            var roster = new TacticalSupportIndex(board);
            roster.Query(objectives);
            expected = null;
            foreach (bool reuseRoster in new[] { false, true })
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                (int Area, TacticalUnit Unit)[] result = null;
                int used = 0;
                for (int iteration = 0; iteration < 16; iteration++)
                    result = roster.Query(objectives, out used, reuseRanges: true, reuseResults: reuseRoster);
                watch.Stop();
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(used + ":" + string.Join(',', result.Select(p => p.Unit.Key)))));
                if (expected != null && expected != digest) throw new InvalidOperationException("Dense roster cache changed support or logical search work");
                expected = digest;
                Console.WriteLine(FormattableString.Invariant($"PERF dense-support units={board.Areas.Length * 4} roster={reuseRoster} ms={watch.Elapsed.TotalMilliseconds / 16:0.000} bytes={bytes / 16} work={used} digest={digest}"));
            }
        }
    }

    private static void LandFundingAndFiring(TacticalSnapshot template, ArmyDef definition)
    {
        var unit = new TacticalUnit(1, 0, definition, 150, 150, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        var board = template with { Country = 0, Alliance = 1, Areas = Enumerable.Range(0, 512).Select(id =>
            new TacticalArea(id, 0, 1, true, false, false, id % 8 * 100, id / 8 * 100, NORMAL,
                NO_INSTALLATION, 0, 0, 0, [], [])).ToArray(), CoverRecruits = [], LocalProductionSites = null,
            Cards = Enumerable.Range(0, 2048).Select(id => new TacticalCard(id, id % 512, 0, -1, AiSpend.Reinforcement,
                10 + id % 100, id % 30, definition.id, 1, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION,
                Recruit: unit with { Hp = 50 + id % 100 })).ToArray() };
        var scopes = Enumerable.Range(0, 512).Select(id => Enumerable.Range(0, 9).Select(n => (id + n) % 512).ToHashSet()).ToArray();
        string expected = null;
        foreach (bool indexed in new[] { false, true })
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            var index = indexed ? new TacticalLandFundingQuotes(board, TacticalUnitStrength.EvaluatePower) : null;
            var result = new StringBuilder();
            foreach (var scope in scopes)
            {
                int money, industry;
                if (indexed)
                {
                    var quote = index.Find(scope).Value;
                    money = quote.Money; industry = quote.Industry;
                }
                else
                {
                    var quote = board.Cards.Where(c => c.Recruit != null && c.Deployment == null
                        && !c.Recruit.Definition.IsNavy() && scope.Contains(c.Area) && board.Areas[c.Area].Owner == board.Country)
                        .OrderBy(c => (c.Money + c.Industry * 2d) / Math.Max(1, TacticalUnitStrength.EvaluatePower(c.Recruit))).First();
                    money = quote.Money; industry = quote.Industry;
                }
                result.Append(money).Append('/').Append(industry).Append(';');
            }
            string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.ToString())));
            if (expected != null && digest != expected) throw new InvalidOperationException("Land funding index changed reinforcement choices");
            expected = digest;
            Console.WriteLine(FormattableString.Invariant($"PERF land-funding sites=512 quotes=2048 scopes=512 indexed={indexed} ms={watch.Elapsed.TotalMilliseconds:0.000} bytes={GC.GetAllocatedBytesForCurrentThread() - before} digest={digest}"));
        }
        var circle = new ArmyDef { id = 990002, hp = 150, movement = 3, minAttack = 5, maxAttack = 8 };
        armydef_internal.SetDefaultCombatProfile(circle.combat.attack);
        armydef_internal.SetDefaultCombatProfile(circle.combat.counter);
        circle.combat.attack.range.shape = COMBAT_RANGE_CIRCLE;
        circle.combat.attack.range.maxRange = 4000;
        unit = unit with { Definition = circle };
        board = board with { Areas = board.Areas.Take(64).Select(a => a with { Units = a.Id == 27 ? [unit] : [],
            Neighbors = new[] { a.Id % 8 > 0 ? a.Id - 1 : -1, a.Id % 8 < 7 ? a.Id + 1 : -1,
                a.Id >= 8 ? a.Id - 8 : -1, a.Id < 56 ? a.Id + 8 : -1 }.Where(id => id >= 0).ToArray() }).ToArray() };
        var within = Enumerable.Range(0, 64).Reverse().ToHashSet();
        HashSet<int> targets = [8, 16, 32];
        foreach (int quota in new[] { 128, 8192 })
        {
            expected = null;
            foreach (bool reuse in new[] { false, true })
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                string digest = null;
                for (int iteration = 0; iteration < 16; iteration++)
                {
                    var rules = new TacticalRules(board, CancellationToken.None, quota);
                    var shots = reuse ? TacticalEngagement.FiringOrigins(rules, board.Areas[27], unit, targets, within: within)
                        : BeforeFiring(rules, board.Areas[27], unit, targets, within);
                    string state = string.Join(';', shots.Select(p => $"{p.Origin}/{p.Target}/{p.Remaining}"))
                        + $":{rules.WorkUsed}/{rules.Exhausted}";
                    digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state)));
                }
                if (expected != null && expected != digest) throw new InvalidOperationException("Firing scope ordering changed bounded results or work charges");
                expected = digest;
                Console.WriteLine(FormattableString.Invariant($"PERF firing-origins quota={quota} ordered-scope={reuse} ms={watch.Elapsed.TotalMilliseconds / 16:0.000} bytes={(GC.GetAllocatedBytesForCurrentThread() - before) / 16} digest={digest}"));
            }
        }
    }

    private static IEnumerable<(int Origin, int Target, int Remaining)> BeforeFiring(TacticalRules rules,
        TacticalArea source, TacticalUnit unit, IReadOnlySet<int> targets, IReadOnlySet<int> within)
    {
        foreach (var (origin, route) in rules.Reachable(source, unit, within: within))
        {
            if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, route.Remaining)) continue;
            foreach (int target in rules.Targets(origin, unit, within))
                if (targets.Contains(target)) yield return (origin, target, route.Remaining);
        }
    }

    private static void FundingAndOccupation(TacticalSnapshot template, ArmyDef definition)
    {
        var unit = new TacticalUnit(1, 0, definition, 150, 150, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        var card = new TacticalCard(1, 0, 0, -1, AiSpend.Reinforcement, 50, 10, definition.id, 1, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Recruit: unit);
        var quotes = template with { AdaptivePlanning = true, Cards = Enumerable.Range(0, 4096)
            .Select(i => card with { Id = i, Money = 20 + i % 80, Industry = i % 30 }).ToArray(),
            LandingCosts = Enumerable.Range(0, 4096).Select(i => new TacticalLandingCost(i % 64, i, i, 30 + i % 100, i % 30)).ToArray() };
        var funding = new TacticalMaritimeFunding(100, 50, true);
        string expected = null;
        foreach (bool cached in new[] { false, true })
        {
            var result = new StringBuilder();
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < 2048; i++)
            {
                var board = quotes with { Money = 100 + i % 100, Industry = 50 + i % 60 };
                int target = i % 2 == 0 ? 4097 : i % 64;
                bool preserve = i % 4 != 0;
                bool allows;
                if (cached) allows = funding.CanPrepare(board, 10, 5, target, preserve);
                else
                {
                    // The pre-index query, retained only as an exact benchmark reference.
                    var seed = board.LandingCosts.Where(c => c.Area == target).OrderBy(c => c.Money + c.Industry * 2d).FirstOrDefault();
                    var draft = board.Cards.Where(c => c.Recruit != null && !c.Recruit.Definition.IsNavy() && c.Deployment == null)
                        .OrderBy(c => c.Money + c.Industry * 2d).FirstOrDefault();
                    allows = board.Money - 10 >= funding.Money + (preserve ? seed?.Money ?? draft?.Money ?? 0 : 0)
                        && board.Industry - 5 >= funding.Industry + (preserve ? seed?.Industry ?? draft?.Industry ?? 0 : 0);
                }
                result.Append(allows ? '1' : '0');
            }
            string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(result.ToString())));
            if (expected != null && expected != digest) throw new InvalidOperationException("Funding index changed budget decisions");
            expected = digest;
            Console.WriteLine(FormattableString.Invariant($"PERF landing-funding quotes=4096 queries=2048 cached={cached} ms={watch.Elapsed.TotalMilliseconds:0.000} bytes={GC.GetAllocatedBytesForCurrentThread() - before} digest={digest}"));
        }
        int work = -1;
        foreach (int size in new[] { 64, 4096 })
        {
            var board = template with { Country = 0, Alliance = 1, PostAttackPlanning = true,
                Policy = new() { OccupationThreatMode = 1 }, Areas = Enumerable.Range(0, size).Select(id =>
                    new TacticalArea(id, 0, 1, true, false, false, id, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
                        id == 0 ? [1] : id == 1 ? [0] : [], id == 1 ? [unit] : [])).ToArray() };
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            int used = 0;
            for (int i = 0; i < 256; i++)
            {
                var rules = new TacticalRules(board, CancellationToken.None);
                var risk = TacticalOccupation.Assess(rules, board.Areas[1], board.Areas[0], unit);
                if (!risk.Complete || risk.Attackers != 0 || risk.Damage != 0) throw new InvalidOperationException("Empty occupation result changed");
                used = rules.WorkUsed;
            }
            if (work >= 0 && used != work) throw new InvalidOperationException("Occupation optimization changed search work");
            work = used;
            Console.WriteLine(FormattableString.Invariant($"PERF occupation-empty size={size} queries=256 ms={watch.Elapsed.TotalMilliseconds:0.000} bytes={GC.GetAllocatedBytesForCurrentThread() - before} work={used}"));
        }
    }
}
