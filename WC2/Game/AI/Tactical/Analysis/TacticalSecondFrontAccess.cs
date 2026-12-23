namespace WC2.AI;

/// <summary>Two linear land partitions replace one full path search per beach.
/// Own-only regions identify a different friendly front; hostile, neutral and
/// unowned land may connect it to a beach. Allied land is not used as a bridge.</summary>
internal sealed class TacticalSecondFrontAccess
{
    private readonly TacticalSnapshot observed;
    private readonly int[] ownRegion, corridor, landmass;
    private readonly Dictionary<int, HashSet<int>> connected = new();
    private readonly HashSet<int> safeIslands = new(), fighting = new();
    private bool complete = true;

    internal TacticalSecondFrontAccess(TacticalSnapshot board, CancellationToken token)
    {
        observed = board;
        ownRegion = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        corridor = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        landmass = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        var budget = new TacticalWorkBudget(board.Policy.SecondFrontPlanningNodes);
        bool Land(int id) => board.Areas[id] is { Enabled: true, Sea: false, Spectator: false };
        Partition(ownRegion, id => Land(id) && board.Areas[id].Owner == board.Country);
        Partition(corridor, id => Land(id) && (board.Areas[id].Owner < 0 || board.Areas[id].Owner == board.Country
            || board.Areas[id].Alliance != board.Alliance));
        Partition(landmass, Land);
        if (!complete)
            return;
        safeIslands.UnionWith(board.Areas.Where(a => ownRegion[a.Id] >= 0).Select(a => landmass[a.Id]));
        foreach (var area in board.Areas.Where(a => Land(a.Id) && a.Owner >= 0 && a.Owner != board.Country && a.Alliance != board.Alliance))
            safeIslands.Remove(landmass[area.Id]);
        foreach (var area in board.Areas.Where(a => ownRegion[a.Id] >= 0))
        {
            int id = corridor[area.Id];
            if (!connected.TryGetValue(id, out var regions))
                connected[id] = regions = new();
            regions.Add(ownRegion[area.Id]);
            if (area.Neighbors.Any(id => Land(id) && board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance))
                fighting.Add(ownRegion[area.Id]);
        }
        void Partition(int[] labels, Func<int, bool> passable)
        {
            foreach (var area in board.Areas)
            {
                token.ThrowIfCancellationRequested();
                if (labels[area.Id] >= 0 || !passable(area.Id))
                    continue;
                var queue = new Queue<int>();
                queue.Enqueue(area.Id);
                labels[area.Id] = area.Id;
                while (queue.TryDequeue(out int id))
                {
                    if (!budget.Spend())
                    {
                        complete = false;
                        return;
                    }
                    foreach (int next in board.Areas[id].Neighbors)
                        if (labels[next] < 0 && passable(next))
                        {
                            labels[next] = area.Id;
                            queue.Enqueue(next);
                        }
                }
            }
        }
    }

    internal bool Matches(TacticalSnapshot board)
    {
        if (observed.Country != board.Country || observed.Alliance != board.Alliance || observed.Areas.Length != board.Areas.Length
            || observed.Policy.SecondFrontPlanningNodes != board.Policy.SecondFrontPlanningNodes)
            return false;
        for (int id = 0; id < board.Areas.Length; id++)
        {
            var a = observed.Areas[id];
            var b = board.Areas[id];
            if (ReferenceEquals(a, b))
                continue;
            if (a.Enabled != b.Enabled || a.Sea != b.Sea || a.Spectator != b.Spectator || !a.Neighbors.SequenceEqual(b.Neighbors)
                || !b.Sea && (a.Owner != b.Owner || a.Alliance != b.Alliance))
                return false;
        }
        return true;
    }

    internal int OwnRegion(int source) => complete && source >= 0 && source < ownRegion.Length ? ownRegion[source] : -1;
    internal bool HasDirectContact(int source) => OwnRegion(source) is >= 0 and var region && fighting.Contains(region);
    internal bool SameCorridor(int source, int target) => complete && source >= 0 && target >= 0
        && source < corridor.Length && target < corridor.Length && corridor[source] >= 0 && corridor[source] == corridor[target];

    internal bool Opens(int target, int origin) => complete && target >= 0 && origin >= 0
        && target < ownRegion.Length && origin < ownRegion.Length
        && ownRegion[origin] >= 0 && safeIslands.Contains(landmass[origin]) && landmass[origin] != landmass[target]
        && connected.TryGetValue(corridor[target], out var regions) && regions.Any(id => fighting.Contains(id) && id != ownRegion[origin]);

    internal int[] Sources(TacticalSnapshot board)
    {
        var ready = board.Areas.Where(a => a.Owner == board.Country && ownRegion[a.Id] >= 0
                && a.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(u)))
            .Select(a => landmass[a.Id]).ToHashSet();
        ready.UnionWith(board.Cards.Where(c => c.Recruit != null && !c.Recruit.Definition.IsNavy() && c.Deployment == null
            && c.Money <= board.Money && c.Industry <= board.Industry && ownRegion[c.Area] >= 0).Select(c => landmass[c.Area]));
        return board.Areas.Where(a => ownRegion[a.Id] >= 0 && safeIslands.Contains(landmass[a.Id]) && ready.Contains(landmass[a.Id])
            && a.Neighbors.Any(id => board.Areas[id].Enabled && board.Areas[id].Sea)).Select(a => a.Id).Order().ToArray();
    }

    internal bool AnyOpportunity(int target, int[] sources) => sources.Any(source => Opens(target, source));

    internal (int[] Distance, int[] Origin) SeaTravel(TacticalSnapshot board, int[] sources, CancellationToken token)
    {
        var distance = Enumerable.Repeat(int.MaxValue / 4, board.Areas.Length).ToArray();
        var origin = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
        var queue = new Queue<int>();
        foreach (int source in sources)
            foreach (int sea in board.Areas[source].Neighbors.Where(id => board.Areas[id] is { Enabled: true, Sea: true, Spectator: false }))
                if (distance[sea] > 1)
                {
                    distance[sea] = 1;
                    origin[sea] = source;
                    queue.Enqueue(sea);
                }
        int work = board.Policy.SecondFrontPlanningNodes;
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            if (--work < 0)
                return (Enumerable.Repeat(int.MaxValue / 4, board.Areas.Length).ToArray(), origin);
            foreach (int next in board.Areas[id].Neighbors)
                if (board.Areas[next] is { Enabled: true, Spectator: false } && distance[next] > distance[id] + 1)
                {
                    distance[next] = distance[id] + 1;
                    origin[next] = origin[id];
                    if (board.Areas[next].Sea)
                        queue.Enqueue(next);
                }
        }
        return (distance, origin);
    }

    internal double[] FrontOutputs(TacticalSnapshot board)
    {
        var output = new double[board.Areas.Length];
        if (!complete)
            return output;
        foreach (var area in board.Areas.Where(a => ownRegion[a.Id] >= 0 && fighting.Contains(ownRegion[a.Id]))
            .Where(a => a.Neighbors.Any(id => board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance
                || board.Areas[id].Owner == board.Country && board.Areas[id].Neighbors.Any(n => board.Areas[n].Owner >= 0
                    && !board.Areas[n].Sea && board.Areas[n].Alliance != board.Alliance))))
        {
            output[corridor[area.Id]] += area.Units.Sum(u => TacticalUnitStrength.Evaluate(u).Output);
        }
        return board.Areas.Select(a => corridor[a.Id] >= 0 ? output[corridor[a.Id]] : 0).ToArray();
    }
}
