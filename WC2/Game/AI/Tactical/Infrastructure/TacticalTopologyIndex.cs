namespace WC2.AI;

/// <summary>Immutable reverse links and geographic islands, independent of unit
/// count, AP, ownership and budgets. Reuse only after checking every topology
/// field; tactical regions, targets and combat searches are still recomputed.</summary>
internal sealed class TacticalTopologyIndex
{
    private readonly (bool Enabled, bool Sea, bool Spectator, int[] Neighbors)[] state;
    private readonly Lazy<int[]> islands;
    internal int[][] Incoming { get; }
    internal int[] Islands => islands.Value;

    internal TacticalTopologyIndex(TacticalSnapshot board, CancellationToken token = default)
    {
        state = board.Areas.Select(a => (a.Enabled, a.Sea, a.Spectator, a.Neighbors)).ToArray();
        var incoming = board.Areas.Select(_ => new List<int>()).ToArray();
        foreach (var area in board.Areas)
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in area.Neighbors) incoming[next].Add(area.Id);
        }
        Incoming = incoming.Select(a => a.ToArray()).ToArray();
        // Do not retain a previous job's cancellation token in a shared lazy
        // value. No live scene or mutable country state enters this index.
        islands = new(BuildIslands, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private int[] BuildIslands()
    {
        var result = Enumerable.Repeat(-1, state.Length).ToArray();
        bool Land(int id) => state[id].Enabled && !state[id].Sea && !state[id].Spectator;
        var queue = new Queue<int>();
        for (int seed = 0; seed < state.Length; seed++)
        {
            if (!Land(seed) || result[seed] >= 0) continue;
            result[seed] = seed; queue.Enqueue(seed);
            while (queue.TryDequeue(out int id))
                foreach (int next in state[id].Neighbors.Concat(Incoming[id]))
                    if (Land(next) && result[next] < 0) { result[next] = seed; queue.Enqueue(next); }
        }
        return result;
    }

    internal bool Matches(TacticalSnapshot board)
    {
        if (board.Areas.Length != state.Length) return false;
        for (int id = 0; id < state.Length; id++)
        {
            var now = board.Areas[id]; var old = state[id];
            if (now.Enabled != old.Enabled || now.Sea != old.Sea || now.Spectator != old.Spectator
                || !(ReferenceEquals(now.Neighbors, old.Neighbors) || now.Neighbors.SequenceEqual(old.Neighbors))) return false;
        }
        return true;
    }

    internal static TacticalTopologyIndex Resolve(TacticalSnapshot board, CancellationToken token = default, TacticalTopologyIndex previous = null)
    {
        token.ThrowIfCancellationRequested();
        if (board.Topology is { } current && current.Matches(board)) return current;
        return previous != null && previous.Matches(board) ? previous : new(board, token);
    }
}
