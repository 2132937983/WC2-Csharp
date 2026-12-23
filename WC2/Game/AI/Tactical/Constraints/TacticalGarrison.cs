namespace WC2.AI;

/// <summary>Each scheduling sector retains a small reserve. The same original
/// area value captured on the main thread chooses its defensive anchor.</summary>
internal sealed class TacticalGarrison
{
    internal static long[] RegionalReserves(TacticalSnapshot board, CancellationToken cancellation)
    {
        var seen = new HashSet<int>();
        var reserved = new HashSet<long>();
        var arrivalTimes = new Dictionary<int, int>();
        foreach (var seed in board.Areas)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!seed.Enabled || seed.Sea || seed.Owner != board.Country || !seen.Add(seed.Id)) continue;
            var members = new List<TacticalArea>();
            var queue = new Queue<int>(); queue.Enqueue(seed.Id);
            while (queue.TryDequeue(out int id))
            {
                cancellation.ThrowIfCancellationRequested();
                var area = board.Areas[id]; members.Add(area);
                foreach (int next in area.Neighbors)
                {
                    var neighbor = board.Areas[next];
                    if (neighbor.Enabled && !neighbor.Sea && neighbor.Owner == board.Country && seen.Add(next))
                        queue.Enqueue(next);
                }
            }
            var anchor = members.Where(a => !a.Sea).OrderByDescending(a => a.StrategicValue)
                .ThenBy(a => a.Id).FirstOrDefault();
            int arrival = anchor == null ? int.MaxValue
                : arrivalTimes.TryGetValue(anchor.Id, out var cached) ? cached
                : EnemyArrivalTurns(board, anchor);
            if (anchor != null) arrivalTimes[anchor.Id] = arrival;
            bool threatened = arrival <= board.Policy.LandingDepartureEnemyDistance;
            reserved.UnionWith(new TacticalGarrison(members, threshold: board.Policy.GarrisonValueThreshold,
                retainFraction: threatened && board.Maritime?.Active != true ? .25 : 0,
                reserveValuable: threatened).Reserved);
        }
        foreach (var foothold in board.Campaign?.Footholds ?? [])
        {
            var guard = board.Areas[foothold.Target].Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy())
                .OrderByDescending(u => u.Hp >= u.MaxHp * .3).ThenBy(u => u.Value)
                .ThenBy(u => u.Key).FirstOrDefault();
            if (guard != null) reserved.Add(guard.Key);
        }
        // A live defense plan reserves one real land unit at every protected
        // objective, even when maritime mode disables the normal mainland
        // retain fraction. Otherwise the defense task could pull its entire
        // local stack away while the ordinary garrison task still kept a token.
        foreach (var defense in board.CampaignState?.StrategicOperations
            .Where(o => o.Goal == StrategicGoal.Protect) ?? [])
            foreach (int id in defense.ProtectedAreas ?? [])
            {
                if (id < 0 || id >= board.Areas.Length) continue;
                var guard = board.Areas[id].Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy())
                    .OrderByDescending(u => u.Hp >= u.MaxHp * .3).ThenBy(u => u.Value).ThenBy(u => u.Key)
                    .FirstOrDefault();
                if (guard != null) reserved.Add(guard.Key);
            }
        return reserved.Order().ToArray();
    }
    internal static double NearbyThreat(TacticalSnapshot board, TacticalArea source) => NearbyThreat(
        board.Areas, board.Alliance, source, board.Policy.GarrisonValueThreshold);

    internal static double NearbyThreat(TacticalArea[] areas, int alliance, TacticalArea source, int threshold)
    {
        if (source.Sea || source.StrategicValue < threshold) return 0;
        var seen = new HashSet<int> { source.Id };
        var queue = new Queue<(int Id, int Depth)>();
        queue.Enqueue((source.Id, 0));
        double threat = 0;
        while (queue.TryDequeue(out var node))
        {
            var area = areas[node.Id];
            if (!area.Enabled) continue;
            if (!area.Spectator && area.Owner >= 0 && area.Alliance != alliance)
                threat += area.Units.Sum(TacticalUnitStrength.EvaluatePower);
            if (node.Depth == 3) continue;
            foreach (int next in area.Neighbors)
                if (seen.Add(next)) queue.Enqueue((next, node.Depth + 1));
        }
        return threat;
    }

    /// <summary>Decide whether a standing garrison may be released for an
    /// overseas mission. A landing assignment is not enough by itself. The
    /// local reserve, the normal land departure test and nearby land pressure
    /// all have to agree that leaving is acceptable.</summary>
    internal static bool SafeLandingDeparture(TacticalSnapshot board, TacticalArea source, TacticalUnit unit,
        Dictionary<int, int> arrivalCache = null)
    {
        if (source is null || unit is null || source.Sea || source.Owner != board.Country
            || !unit.Active || unit.Movement <= 0) return false;
        if ((board.GarrisonReserved ?? []).Contains(unit.Key)) return false;
        var departure = TacticalLandingAccess.Resolve(board).Departure;
        if (departure?.Normal(source.Id, TacticalUnitStrength.MaximumMovement(unit)) != true) return false;

        int landCount = source.Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy());
        int arrival = arrivalCache != null && arrivalCache.TryGetValue(source.Id, out var saved)
            ? saved
            : EnemyArrivalTurns(board, source);
        if (arrivalCache != null) arrivalCache[source.Id] = arrival;
        bool imminent = arrival <= board.Policy.LandingDepartureEnemyDistance;
        // A lone unit on a threatened valuable tile is still the garrison. A
        // quiet island or an unpressured rear tile may release its only unit.
        return !imminent || landCount > 1 || source.StrategicValue < board.Policy.GarrisonValueThreshold;
    }

    /// <summary>Estimate the normal arrival time of the fastest affordable
    /// enemy force. Land steps consume a fraction of a turn based on movement,
    /// while every sea step consumes a full turn under the transport rules.</summary>
    internal static int EnemyArrivalTurns(TacticalSnapshot board, TacticalArea target)
    {
        if (target is null || target.Id < 0) return int.MaxValue;
        int best = int.MaxValue;
        foreach (var country in board.Countries.Where(c => c.Id >= 0 && c.Alliance != board.Alliance))
        {
            var origins = board.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner == country.Id
                && (a.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy())
                    || board.EnemyProduction?.Any(p => p.Country == country.Id && p.Area == a.Id) == true))
                .Select(a => a.Id).ToArray();
            if (origins.Length == 0) continue;

            var candidates = board.Areas.Where(a => a.Owner == country.Id)
                .SelectMany(a => a.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy())
                    .Select(u => (Movement: Math.Max(1, TacticalUnitStrength.MaximumMovement(u)), Delay: 0)))
                .ToList();
            foreach (var production in board.EnemyProduction?.Where(p => p.Country == country.Id) ?? [])
                foreach (var option in production.Options?.Options ?? [])
                    foreach (var recruit in option.Recruits?.Choices ?? [])
                    {
                        if (recruit.Recruit is not { } unit) continue;
                        int delay = ProductionDelay(recruit.Money, recruit.Industry, country);
                        candidates.Add((Math.Max(1, TacticalUnitStrength.MaximumMovement(unit)), delay));
                    }
            foreach (var candidate in candidates.Distinct())
            {
                double distance = ArrivalDistance(board, origins, target.Id, candidate.Movement);
                if (!double.IsFinite(distance)) continue;
                best = Math.Min(best, (int)Math.Ceiling(distance) + candidate.Delay);
            }
        }
        return best;
    }

    private static int ProductionDelay(int money, int industry, TacticalCountry country)
    {
        int moneyTurns = money <= 0 ? 0 : country.MoneyIncome > 0
            ? (int)Math.Ceiling(money / (double)country.MoneyIncome) : 99;
        int industryTurns = industry <= 0 ? 0 : country.IndustryIncome > 0
            ? (int)Math.Ceiling(industry / (double)country.IndustryIncome) : 99;
        return Math.Max(moneyTurns, industryTurns);
    }

    private static double ArrivalDistance(TacticalSnapshot board, int[] origins, int target, int movement)
    {
        var distance = Enumerable.Repeat(double.PositiveInfinity, board.Areas.Length).ToArray();
        var queue = new PriorityQueue<int, double>();
        foreach (int origin in origins) { distance[origin] = 0; queue.Enqueue(origin, 0); }
        while (queue.TryDequeue(out int id, out double cost))
        {
            if (cost > distance[id]) continue;
            if (id == target) return cost;
            foreach (int next in board.Areas[id].Neighbors)
            {
                if (next < 0 || next >= board.Areas.Length || !board.Areas[next].Enabled || board.Areas[next].Spectator) continue;
                double step = board.Areas[next].Sea ? 1 : 1d / Math.Max(1, movement);
                double nextCost = cost + step;
                if (nextCost >= distance[next]) continue;
                distance[next] = nextCost;
                queue.Enqueue(next, nextCost);
            }
        }
        return double.PositiveInfinity;
    }
    internal readonly HashSet<long> Reserved = new();
    internal int Anchor { get; }

    internal TacticalGarrison(IEnumerable<TacticalArea> members, TacticalReadSet reads = null, int threshold = 80,
        double retainFraction = .25, bool reserveValuable = true)
    {
        var land = members.Where(a => !a.Sea).OrderByDescending(a => a.StrategicValue)
            .ThenBy(a => a.Id).ToArray();
        Anchor = land.FirstOrDefault()?.Id ?? -1;
        foreach (var area in land) reads?.Area(area.Id);
        foreach (var area in land.Where(a => reserveValuable && a.StrategicValue >= threshold && a.Units.Length > 0))
            Reserved.Add(area.Units.OrderByDescending(u => u.Hp >= u.MaxHp * .3)
                .ThenBy(u => u.Value).ThenBy(u => TacticalUnitStrength.Evaluate(u).Power).ThenBy(u => u.Key).First().Key);
        var units = land.SelectMany(a => a.Units.Select(u => (Area: a, Unit: u)))
            .Where(p => !p.Unit.Definition.IsNavy()).ToArray();
        int retain = Anchor >= 0 && land[0].StrategicValue > 1
            ? (int)Math.Ceiling(units.Length * retainFraction) : 0;
        foreach (var entry in units.OrderByDescending(p => p.Area.Id == Anchor)
            .ThenByDescending(p => p.Area.StrategicValue).ThenBy(p => p.Unit.Value)
            .ThenBy(p => TacticalUnitStrength.Evaluate(p.Unit).Power)
            .ThenBy(p => p.Unit.Key))
        {
            if (Reserved.Count >= retain) break;
            Reserved.Add(entry.Unit.Key);
        }
    }
}
