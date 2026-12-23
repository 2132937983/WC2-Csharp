namespace WC2.AI;

/// <summary>Own-land Voronoi districts seeded by valuable areas. Home/theater
/// connectivity remains separate from local standing garrison responsibility.</summary>
internal sealed class TacticalGuardRegions
{
    internal int[] Centers { get; }
    internal int[] District { get; }
    internal TacticalGuardRegions(TacticalSnapshot board, CancellationToken token)
    {
        District = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        bool Land(int id) => board.Areas[id] is { Enabled: true, Sea: false, Spectator: false } a && a.Owner == board.Country;
        var neighbors = TacticalTopologyIndex.Resolve(board, token).Incoming;
        IEnumerable<int> Links(int id) => board.Areas[id].Neighbors.Concat(neighbors[id]).Distinct();
        var suppressed = new HashSet<int>();
        var seeds = new List<int>();
        void Seed(int id)
        {
            seeds.Add(id);
            var visited = new HashSet<int> { id };
            var queue = new Queue<(int Id, int Depth)>(); queue.Enqueue((id, 0));
            while (queue.TryDequeue(out var node))
            {
                suppressed.Add(node.Id);
                if (node.Depth >= board.Policy.ForceGuardSeedSpacing) continue;
                foreach (int next in Links(node.Id))
                    if (Land(next) && visited.Add(next)) queue.Enqueue((next, node.Depth + 1));
            }
        }
        foreach (var area in board.Areas.Where(a => Land(a.Id) && a.StrategicValue >= board.Policy.GarrisonValueThreshold)
            .OrderByDescending(a => a.StrategicValue).ThenBy(a => a.Id))
        {
            token.ThrowIfCancellationRequested();
            if (!suppressed.Contains(area.Id)) Seed(area.Id);
        }
        void Flood(IEnumerable<int> origins)
        {
            var queue = new Queue<int>();
            foreach (int id in origins) { District[id] = id; queue.Enqueue(id); }
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int next in Links(id).Order())
                    if (Land(next) && District[next] < 0) { District[next] = District[id]; queue.Enqueue(next); }
            }
        }
        Flood(seeds);
        // An isolated empty island still needs a local command even if it has
        // no high-value construction. Use its most valuable real land area.
        foreach (var area in board.Areas.Where(a => Land(a.Id)).OrderByDescending(a => a.StrategicValue).ThenBy(a => a.Id))
            if (District[area.Id] < 0) { seeds.Add(area.Id); Flood([area.Id]); }
        Centers = seeds.Order().ToArray();
        var sea = new Queue<int>(board.Areas.Where(a => Land(a.Id)).Select(a => a.Id));
        while (sea.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in Links(id))
                if (board.Areas[next] is { Enabled: true, Sea: true, Spectator: false } && District[next] < 0)
                { District[next] = District[id]; sea.Enqueue(next); }
        }
    }
    internal int At(int area) => area >= 0 && area < District.Length && District[area] >= 0 ? District[area] : Math.Max(0, area);
}
