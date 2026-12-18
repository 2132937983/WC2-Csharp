using System.Collections.Concurrent;

namespace WC2.AI;

/// <summary>One immutable planning pass's support roster and range queries,
/// shared by sector workers. Cached walks debit the original work exactly, so
/// dense stacks do not change cutoffs merely because their ranges are shared.</summary>
internal sealed class TacticalSupportIndex
{
    private readonly TacticalSnapshot board;
    private readonly (int Area, TacticalUnit Unit)[] candidates;
    private readonly ConcurrentDictionary<(int Area, ArmyCombatRange Range, float Radius), (int[] Targets, int Work)> ranges = new();
    private readonly ConcurrentDictionary<string, ((int Area, TacticalUnit Unit)[] Roster, int Work)> rosters = new();
    private int rangeComputations, rangeHits;
    private int queryComputations, queryHits;
    private int rosterEntries;
    internal int RangeComputations => rangeComputations;
    internal int RangeHits => rangeHits;
    internal int QueryComputations => queryComputations;
    internal int QueryHits => queryHits;

    internal TacticalSupportIndex(TacticalSnapshot board)
    {
        this.board = board;
        candidates = !board.PostAttackPlanning ? [] : board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => u.Active && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement))
                .Select(u => (Area: a.Id, Unit: u))).ToArray();
    }

    internal (int Area, TacticalUnit Unit)[] Query(int[] targets) => Query(targets, out _);

    internal (int Area, TacticalUnit Unit)[] Query(int[] targets, out int workUsed, bool reuseRanges = true, bool reuseResults = true)
    {
        workUsed = 0;
        if (!board.PostAttackPlanning || targets.Length == 0)
            return [];
        // One index belongs to one immutable snapshot. Identical goal sets have
        // identical rosters and independent logical work limits, even across
        // sector workers. Returned rosters are read-only planning data.
        string key = reuseRanges && reuseResults ? string.Join(',', targets.Distinct().Order()) : null;
        if (key != null && rosters.TryGetValue(key, out var cached))
        {
            Interlocked.Increment(ref queryHits);
            workUsed = cached.Work;
            return cached.Roster;
        }
        Interlocked.Increment(ref queryComputations);
        (int Area, TacticalUnit Unit)[] Complete((int Area, TacticalUnit Unit)[] roster, int work)
        {
            if (key != null)
            {
                if (Interlocked.Increment(ref rosterEntries) > 64)
                    Interlocked.Decrement(ref rosterEntries);
                else if (!rosters.TryAdd(key, (roster, work)))
                    Interlocked.Decrement(ref rosterEntries);
            }
            return roster;
        }
        var rules = new TacticalRules(board, CancellationToken.None, Math.Max(128, board.Policy.PlanningNodes / 4));
        var targetSet = targets.ToHashSet();
        var result = new List<(int Area, TacticalUnit Unit)>();
        foreach (var candidate in candidates)
        {
            var range = candidate.Unit.Definition.combat.attack.range;
            bool hits;
            if (range.shape == COMBAT_RANGE_CIRCLE)
            {
                var source = board.Areas[candidate.Area];
                double min = range.minRange / 10d, max = range.radiusFromCountry ? candidate.Unit.AirRadius : range.maxRange / 10d;
                hits = targets.Any(id =>
                {
                    var target = board.Areas[id];
                    double distance = Math.Sqrt(Math.Pow(source.X - target.X, 2) + Math.Pow(source.Y - target.Y, 2));
                    return id != source.Id && target.Enabled && distance >= min
                        && (range.maxInclusive ? distance <= max : distance < max);
                });
            }
            else
            {
                var rangeKey = (candidate.Area, range, candidate.Unit.AirRadius);
                if (reuseRanges && ranges.TryGetValue(rangeKey, out var saved) && rules.ChargeCachedWork(saved.Work))
                {
                    Interlocked.Increment(ref rangeHits);
                    hits = saved.Targets.Any(targetSet.Contains);
                }
                else
                {
                    int before = rules.WorkUsed;
                    var actual = rules.Targets(candidate.Area, candidate.Unit).ToArray();
                    Interlocked.Increment(ref rangeComputations);
                    if (reuseRanges && !rules.Exhausted)
                        ranges.TryAdd(rangeKey, (actual, rules.WorkUsed - before));
                    hits = actual.Any(targetSet.Contains);
                }
            }
            workUsed = rules.WorkUsed;
            if (rules.Exhausted)
                return Complete(candidates, workUsed); // same conservative incomplete result
            if (hits)
                result.Add(candidate);
        }
        return Complete(result.ToArray(), workUsed);
    }
}
