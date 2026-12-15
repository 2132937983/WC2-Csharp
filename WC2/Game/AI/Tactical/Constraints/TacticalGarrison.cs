namespace WC2.AI;

/// <summary>Each scheduling sector retains a small reserve. The same original
/// area value captured on the main thread chooses its defensive anchor.</summary>
internal sealed class TacticalGarrison
{
    internal static int[] RegionalReserves(TacticalSnapshot board, CancellationToken cancellation)
    {
        var seen = new HashSet<int>();
        var reserved = new HashSet<int>();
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
            reserved.UnionWith(new TacticalGarrison(members, threshold: board.Policy.GarrisonValueThreshold,
                retainFraction: board.Maritime?.Active == true ? 0 : .25).Reserved);
        }
        foreach (var foothold in board.Campaign?.Footholds ?? [])
        {
            var guard = board.Areas[foothold.Target].Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy())
                .OrderByDescending(u => u.Hp >= u.MaxHp * .3).ThenBy(u => u.Value)
                .ThenBy(u => u.Key).FirstOrDefault();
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
    internal readonly HashSet<int> Reserved = new();
    internal int Anchor { get; }

    internal TacticalGarrison(IEnumerable<TacticalArea> members, TacticalReadSet reads = null, int threshold = 80,
        double retainFraction = .25)
    {
        var land = members.Where(a => !a.Sea).OrderByDescending(a => a.StrategicValue)
            .ThenBy(a => a.Id).ToArray();
        Anchor = land.FirstOrDefault()?.Id ?? -1;
        foreach (var area in land) reads?.Area(area.Id);
        foreach (var area in land.Where(a => a.StrategicValue >= threshold && a.Units.Length > 0))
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
