namespace WC2.AI;

internal sealed partial class TacticalForceOrganization
{
    private readonly Dictionary<int, int[]> localFields = new();
    private int[] localFront;
    private int[] ownFrontDistance;

    private int OwnFrontDistance(int source)
    {
        if (ownFrontDistance == null)
        {
            ownFrontDistance = Enumerable.Repeat(TacticalLandingClusters.Far, board.Areas.Length).ToArray();
            var queue = new Queue<int>();
            foreach (var area in board.Areas.Where(a => a.Enabled && !a.Spectator && !a.Sea
                && a.Owner >= 0 && a.Alliance != board.Alliance))
            { ownFrontDistance[area.Id] = 0; queue.Enqueue(area.Id); }
            var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int previous in incoming[id])
                    if (board.Areas[previous] is { Enabled: true, Spectator: false, Sea: false } area
                        && (area.Owner < 0 || area.Owner == board.Country || area.Alliance != board.Alliance)
                        && ownFrontDistance[previous] > ownFrontDistance[id] + 1)
                    { ownFrontDistance[previous] = ownFrontDistance[id] + 1; queue.Enqueue(previous); }
            }
        }
        return ownFrontDistance[source];
    }

    private int LocalDistance(int target, int source)
    {
        if (!localFields.TryGetValue(target, out var field))
        {
            field = Enumerable.Repeat(TacticalLandingClusters.Far, board.Areas.Length).ToArray();
            var queue = new Queue<int>(); field[target] = 0; queue.Enqueue(target);
            var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int previous in incoming[id])
                    if (board.Areas[previous] is { Enabled: true, Spectator: false } area
                        && area.Sea == board.Areas[target].Sea
                        && (area.Owner == board.Country || area.Sea && area.Units.All(u => u.Hp <= 0)
                            && (area.Owner < 0 || area.Alliance != board.Alliance))
                        && field[previous] > field[id] + 1)
                    { field[previous] = field[id] + 1; queue.Enqueue(previous); }
            }
            localFields[target] = field;
        }
        return field[source];
    }

    private int LocalFront(int source)
    {
        if (localFront == null)
        {
            localFront = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
            var queue = new Queue<int>();
            foreach (var area in board.Areas.Where(a => a.Enabled && !a.Spectator && !a.Sea
                && a.Owner >= 0 && a.Alliance != board.Alliance).OrderBy(a => a.Id))
            { localFront[area.Id] = area.Id; queue.Enqueue(area.Id); }
            var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int previous in incoming[id])
                    if (board.Areas[previous] is { Enabled: true, Spectator: false, Sea: false }
                        && localFront[previous] < 0)
                    { localFront[previous] = localFront[id]; queue.Enqueue(previous); }
            }
        }
        return localFront[source];
    }

    private bool LocalMerge(AiForceCluster group, int source) =>
        guardRegions.At(source) == guardRegions.At(group.GuardAnchor >= 0 ? group.GuardAnchor : group.Anchor)
        && LocalFront(source) == LocalFront(group.Anchor)
        && LocalDistance(group.Anchor, source) <= board.Policy.ForceAssemblyRadius;

    private Task PreferredTask(Bundle bundle) => tasks.Values.Where(t => Fits(t, bundle))
        .OrderByDescending(t => TaskBid(t, bundle.Area)).ThenBy(t => TaskDistance(t, bundle.Area))
        .ThenBy(t => t.Key, StringComparer.Ordinal).FirstOrDefault();

    private double TaskBid(Task task, int source)
    {
        int distance = TaskDistance(task, source);
        if (distance >= TacticalLandingClusters.Far) return 0;
        // Pressure/progress/difficulty already contribute to Priority. Travel
        // discounts an offer for this army, rather than global first-come grabs.
        return Math.Max(0, task.Priority) / (1d + distance);
    }

    private int MemberDistance(AiForceCluster group, int source) => group.Units.Where(positions.ContainsKey)
        .Select(id => LocalDistance(source, positions[id])).DefaultIfEmpty(LocalDistance(source, group.Anchor)).Min();

    private AiForceCluster ClosestServing(string key, int source, IEnumerable<AiForceCluster> candidates) => candidates
        .Where(c => c.Task == key || c.SupportingTasks?.Contains(key) == true)
        .OrderBy(c => MemberDistance(c, source)).ThenBy(c => c.Id).FirstOrDefault();

    private Dictionary<long, int[]> StandingAreas(List<AiForceCluster> list)
    {
        var result = list.Where(c => c.Task.Length == 0).ToDictionary(c => c.Id, _ => new List<int>());
        foreach (var area in board.Areas.Where(a => a.Enabled && !a.Spectator && !a.Sea && a.Owner == board.Country))
        {
            var local = list.Where(c => result.ContainsKey(c.Id)
                    && guardRegions.At(c.GuardAnchor >= 0 ? c.GuardAnchor : c.Anchor) == guardRegions.At(area.Id))
                .OrderBy(c => LocalDistance(c.Anchor, area.Id)).ThenBy(c => c.Id).FirstOrDefault();
            if (local != null) result[local.Id].Add(area.Id);
        }
        return result.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }
}
