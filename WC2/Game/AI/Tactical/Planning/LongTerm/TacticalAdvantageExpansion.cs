namespace WC2.AI;

/// <summary>Find sparse land directions for the persistent "expand advantage"
/// intent. Density facts are immutable within this planning pass and shared by
/// the short-term relay. No future income or production is executed here.</summary>
internal sealed class TacticalAdvantageExpansion(TacticalSnapshot board, CancellationToken token)
{
    private readonly TacticalRules rules = new(board, token, board.Policy.AdvantagePlanningNodes);
    private readonly Dictionary<int, TacticalDensity> densities = new();
    private bool Open(TacticalArea a) => a.Enabled && !a.Busy && !a.Sea && !a.Spectator
        && (a.Owner == board.Country || a.Units.Length == 0 && (a.Owner < 0
            || a.Alliance != board.Alliance));
    internal TacticalDensity Density(int id)
    {
        if (densities.TryGetValue(id, out var result)) return result;
        result = TacticalExpansionDensity.Assess(board, id, rules.TryWork);
        if (result.Complete) densities[id] = result;
        return result;
    }
    internal bool Allows(int id) => board.Policy.AdvantageExpansionPreference > 0 && Density(id).Sparse(board.Policy);
    internal bool IsObjective(int id) => id >= 0 && id < board.Areas.Length && Open(board.Areas[id])
        && board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance && board.Areas[id].StrategicValue >= board.Policy.GarrisonValueThreshold && Allows(id);

    internal (int Target, int Distance, TacticalDensity Density)[] Candidates(IEnumerable<int> seeds)
    {
        if (board.Policy.AdvantageExpansionPreference <= 0 || board.Policy.ExpansionRelayDepth <= 0) return [];
        var queue = new Queue<(int Id, int Depth)>();
        var seen = new HashSet<int>();
        // Start only from our own land. An empty enemy border cell must not
        // become a new seed that lets the search jump behind a blocked front.
        foreach (int id in seeds.Where(id => Open(board.Areas[id])
            && board.Areas[id].Owner == board.Country).Distinct().Order())
        { seen.Add(id); queue.Enqueue((id, 0)); }
        var reachable = new List<(int Id, int Depth)>();
        while (queue.TryDequeue(out var node))
        {
            if (!rules.TryWork()) break;
            var area = board.Areas[node.Id];
            if (node.Depth > 0 && area.Owner >= 0 && area.Alliance != board.Alliance
                && area.StrategicValue >= board.Policy.GarrisonValueThreshold)
                reachable.Add(node);
            if (node.Depth >= board.Policy.ExpansionRelayRadius) continue;
            foreach (int next in area.Neighbors)
                if (Open(board.Areas[next]) && seen.Add(next)) queue.Enqueue((next, node.Depth + 1));
        }
        return reachable.OrderByDescending(p => board.Areas[p.Id].StrategicValue).ThenBy(p => p.Depth).ThenBy(p => p.Id)
            .Take(board.Policy.ResponseCandidates).Select(p => (Target: p.Id, Distance: p.Depth, Density: Density(p.Id)))
            .Where(p => p.Density.Sparse(board.Policy)).ToArray();
    }
}
