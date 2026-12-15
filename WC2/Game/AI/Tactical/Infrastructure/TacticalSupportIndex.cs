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
    private int rangeComputations, rangeHits;
    internal int RangeComputations => rangeComputations;
    internal int RangeHits => rangeHits;

    internal TacticalSupportIndex(TacticalSnapshot board)
    {
        this.board = board;
        candidates = !board.PostAttackPlanning ? [] : board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => u.Active && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement))
                .Select(u => (Area: a.Id, Unit: u))).ToArray();
    }

    internal (int Area, TacticalUnit Unit)[] Query(int[] targets) => Query(targets, out _);

    internal (int Area, TacticalUnit Unit)[] Query(int[] targets, out int workUsed, bool reuseRanges = true)
    {
        workUsed = 0;
        if (!board.PostAttackPlanning || targets.Length == 0) return [];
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
                var key = (candidate.Area, range, candidate.Unit.AirRadius);
                if (reuseRanges && ranges.TryGetValue(key, out var saved) && rules.ChargeCachedWork(saved.Work))
                {
                    Interlocked.Increment(ref rangeHits);
                    hits = saved.Targets.Any(targetSet.Contains);
                }
                else
                {
                    int before = rules.WorkUsed;
                    var actual = rules.Targets(candidate.Area, candidate.Unit).ToArray();
                    Interlocked.Increment(ref rangeComputations);
                    if (reuseRanges && !rules.Exhausted) ranges.TryAdd(key, (actual, rules.WorkUsed - before));
                    hits = actual.Any(targetSet.Contains);
                }
            }
            workUsed = rules.WorkUsed;
            if (rules.Exhausted) return candidates; // same conservative incomplete result
            if (hits) result.Add(candidate);
        }
        return result.ToArray();
    }
}
