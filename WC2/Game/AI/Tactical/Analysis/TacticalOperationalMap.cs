namespace WC2.AI;

internal sealed record TacticalFrontRegion(int Id, int Island, int[] Border, int[] Members, int[] Neighborhood);
/// <summary>Geographic islands ignore ownership. Front segments are bounded
/// along connected border cells; domestic depth follows actual own land links.
/// Each domestic area belongs to at most one front's reinforcement account.</summary>
internal sealed class TacticalOperationalMap
{
    internal int[] Islands { get; }
    internal TacticalFrontRegion[] Regions { get; }

    /// <summary>Nearby island groups share a maritime operation without merging
    /// their land-front accounting. Travel follows enabled sea links; it cannot
    /// jump across land simply because two map centers are close.</summary>
    internal int[] LandingIslands(TacticalSnapshot board, int target, CancellationToken token)
    {
        if (target < 0 || target >= Islands.Length || Islands[target] < 0)
            return[];
        var result = new HashSet<int>
        {
            Islands[target]
        };
        var visited = new HashSet<int>();
        var pending = new Queue<(int Id, int Depth)>();
        foreach (var coast in board.Areas.Where(a => Islands[a.Id] == Islands[target]))
            foreach (int next in coast.Neighbors)
                if (board.Areas[next].Enabled && board.Areas[next].Sea && visited.Add(next))
                    pending.Enqueue((next, 1));
        while (pending.TryDequeue(out var node))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in board.Areas[node.Id].Neighbors)
            {
                var area = board.Areas[next];
                if (!area.Enabled || area.Spectator)
                    continue;
                if (!area.Sea)
                {
                    if (Islands[next] >= 0)
                        result.Add(Islands[next]);
                    continue;
                }

                if (node.Depth < board.Policy.LandingIslandSpan && visited.Add(next))
                    pending.Enqueue((next, node.Depth + 1));
            }
        }

        return result.Order().ToArray();
    }

    internal TacticalOperationalMap(TacticalSnapshot board, double[] pressure, CancellationToken token)
    {
        var topology = TacticalTopologyIndex.Resolve(board, token);
        Islands = topology.Islands;
        var incoming = topology.Incoming;
        bool Land(int id) => board.Areas[id].Enabled && !board.Areas[id].Sea && !board.Areas[id].Spectator;
        var queue = new Queue<int>();
        bool Hostile(TacticalArea a) => a.Enabled && !a.Spectator && a.Owner >= 0 && a.Alliance != board.Alliance;
        var border = board.Areas
            .Where(a => Land(a.Id) && a.Owner == board.Country && (pressure[a.Id] > 0 || a.Neighbors.Any(id => Hostile(board.Areas[id]))
                || a.StrategicValue >= board.Policy.GarrisonValueThreshold && TacticalGarrison.NearbyThreat(board, a) > 0))
            .Select(a => a.Id).ToHashSet();
        var segments = new List<int[]>();
        var seen = new HashSet<int>();
        foreach (int seed in border.Order())
        {
            if (seen.Contains(seed))
                continue;
            var segment = new List<int>();
            queue.Enqueue(seed);
            while (queue.Count > 0 && segment.Count < board.Policy.OperationalFrontWidth)
            {
                int id = queue.Dequeue();
                if (!border.Contains(id) || !seen.Add(id))
                    continue;
                segment.Add(id);
                foreach (int next in board.Areas[id].Neighbors.Where(border.Contains).Order())
                    if (Islands[next] == Islands[seed])
                        queue.Enqueue(next);
            }

            queue.Clear();
            if (segment.Count > 0)
                segments.Add(segment.Order().ToArray());
        }

        var assignments = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        var distance = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
        for (int region = 0; region < segments.Count; region++)
            foreach (int id in segments[region])
            {
                assignments[id] = region;
                distance[id] = 0;
                queue.Enqueue(id);
            }

        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            if (distance[id] >= board.Policy.OperationalRadius)
                continue;
            foreach (int next in incoming[id].Concat(board.Areas[id].Neighbors).Distinct().Order())
                if (Land(next) && board.Areas[next].Owner == board.Country && distance[next] > distance[id] + 1)
                {
                    distance[next] = distance[id] + 1;
                    assignments[next] = assignments[id];
                    queue.Enqueue(next);
                }
        }

        Regions = segments.Select((front, index) =>
        {
            var neighborhood = new HashSet<int>(front);
            var pending = new Queue<(int Id, int Depth)>();
            foreach (int id in front)
                pending.Enqueue((id, 0));
            while (pending.TryDequeue(out var node))
            {
                token.ThrowIfCancellationRequested();
                if (node.Depth >= board.Policy.OperationalRadius)
                    continue;
                foreach (int next in board.Areas[node.Id].Neighbors)
                    if (board.Areas[next].Enabled && !board.Areas[next].Spectator && neighborhood.Add(next))
                        pending.Enqueue((next, node.Depth + 1));
            }

            return new TacticalFrontRegion(
                front[0],
                Islands[front[0]],
                front,
                Enumerable.Range(0, assignments.Length)
                .Where(id => assignments[id] == index)
                .ToArray(),
                neighborhood.Order()
                .ToArray()
            );
        }).ToArray();
    }
}
