namespace WC2.AI;

/// <summary>Snapshot-local geography, not a queue of forced group moves. Land
/// can connect departure coasts only while that land component has no enemy
/// land contact. Enemy sea stacks do not cut this land closure: embarked enemy
/// passengers are handled as landing threats by coastal defense, while enemy
/// navies remain in sea-control assessment. Sea passengers sustain the cluster
/// after that link is cut.</summary>
internal sealed class TacticalLandingCluster(int[] sea, int[] departureLand, int[] boundary,
    int[] innerDepth, int[] faces, int[] faceDepth, int[] captureDelays = null, int[] nextSteps = null, int[] launchLand = null)
{
    internal int[] Sea { get; } = sea;
    internal int[] DepartureLand { get; } = departureLand;
    // A contested coast may launch a justified land-blockade bypass without
    // joining the departure landmass to the offshore cluster.
    internal int[] LaunchLand { get; } = launchLand ?? [];
    internal int[] Boundary { get; } = boundary;
    internal int[] InnerDepth { get; } = innerDepth;
    internal int[] Faces { get; } = faces;
    internal int[] FaceDepth { get; } = faceDepth;
    internal int CaptureDelay(int face) => captureDelays?[face] ?? 0;
    internal int NextStep(int area) => nextSteps?[area] ?? -1;
    internal IEnumerable<int> Route(int source)
    {
        var seen = new HashSet<int>();
        for (int id = source; id >= 0 && seen.Add(id); id = NextStep(id)) yield return id;
    }
}

internal static class TacticalLandingClusters
{
    internal const int Far = int.MaxValue / 4;

    internal static TacticalLandingCluster[] Build(TacticalSnapshot board, CancellationToken token)
    {
        if (!board.AdaptivePlanning) return [];
        var areas = board.Areas;
        var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
        bool Valid(int id) => areas[id].Enabled && !areas[id].Spectator;
        bool Own(int id) => Valid(id) && areas[id].Owner == board.Country;
        bool Passenger(TacticalUnit u) => u.Hp > 0 && !u.Definition.IsNavy();
        var safeLand = new HashSet<int>();
        var access = TacticalLandingAccess.Resolve(board, token);
        var seenLand = new HashSet<int>();
        foreach (var start in areas.Where(a => Own(a.Id) && !a.Sea))
        {
            if (!seenLand.Add(start.Id)) continue;
            var land = new List<int>();
            var pending = new Queue<int>(); pending.Enqueue(start.Id);
            while (pending.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested(); land.Add(id);
                foreach (int next in areas[id].Neighbors)
                {
                    if (!Valid(next) || areas[next].Sea) continue;
                    if (Own(next) && seenLand.Add(next)) pending.Enqueue(next);
                }
            }
            safeLand.UnionWith(land.Where(id => access.Departure?.Normal(id) == true));
        }
        // Departure coasts bootstrap a cluster before its first embarkation.
        // These empty adjacent sea cells are planning geography, not ownership.
        var bypassTargets = areas.Where(a => !a.Sea && access.Allows(a.Id) && double.IsFinite(access.BarrierHp(a.Id))
            && a.Neighbors.Any(id => Valid(id) && areas[id].Sea)).Select(a => a.Id).ToArray();
        var launchSites = areas.Where(a => Own(a.Id) && !a.Sea
            && a.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy())
            && access.Departure?.Staging(board, a.Id) == true
            && bypassTargets.Any(target => access.Departure.Bypass(board, access, a.Id, target)))
            .Select(a => a.Id).ToHashSet();
        var departureSea = safeLand.Concat(launchSites).SelectMany(id => areas[id].Neighbors)
            .Where(id => Valid(id) && areas[id].Sea && !areas[id].Busy
                && (Own(id) || areas[id].Units.Length == 0)).ToHashSet();
        bool Member(int id) => Own(id) && (areas[id].Sea || safeLand.Contains(id)) || departureSea.Contains(id);
        bool SeaTransit(int id) => Valid(id) && areas[id].Sea && !areas[id].Busy
            && (areas[id].Owner == board.Country || areas[id].Units.Length == 0);
        bool HostileBlocker(int id) => Valid(id) && areas[id].Sea && !areas[id].Busy
            && areas[id].Owner >= 0 && areas[id].Alliance != board.Alliance && areas[id].Units.Length > 0;
        var seen = new HashSet<int>();
        var result = new List<TacticalLandingCluster>();
        foreach (var start in areas.Where(a => a.Sea && Member(a.Id)))
        {
            if (!seen.Add(start.Id)) continue;
            var members = new HashSet<int>();
            var queue = new Queue<int>(); queue.Enqueue(start.Id);
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested(); members.Add(id);
                foreach (int next in areas[id].Neighbors.Concat(incoming[id]))
                    if (Member(next) && seen.Add(next)) queue.Enqueue(next);
            }
            int[] sea = members.Where(id => areas[id].Sea).Order().ToArray();
            int[] land = members.Where(id => !areas[id].Sea).Order().ToArray();
            int[] launch = launchSites.Where(id => areas[id].Neighbors.Any(sea.Contains)).Order().ToArray();
            bool passengers = sea.Any(id => areas[id].Units.Any(Passenger));
            // No passengers and no attached departure region: return the navy
            // to sea control. A partially landed wave still has passengers.
            if (!passengers && land.Length == 0 && launch.Length == 0) continue;
            int[] boundary = sea.Where(id => areas[id].Neighbors.Any(n => Valid(n) && !members.Contains(n)))
                .ToArray();
            if (boundary.Length == 0) boundary = sea;
            int[] inner = Enumerable.Repeat(Far, areas.Length).ToArray();
            foreach (int id in boundary) { inner[id] = 0; queue.Enqueue(id); }
            while (queue.TryDequeue(out int id))
                foreach (int next in areas[id].Neighbors.Concat(incoming[id]))
                    if (members.Contains(next) && inner[next] > inner[id] + 1)
                    { inner[next] = inner[id] + 1; queue.Enqueue(next); }
            int[] occupied = sea.Where(id => areas[id].Units.Any(Passenger)).ToArray();
            int minDepth = occupied.Select(id => inner[id]).DefaultIfEmpty(0).Min();
            int[] shallow = occupied.Where(id => inner[id] == minDepth).ToArray();
            if (shallow.Length == 0) shallow = boundary;
            int[] travel = Enumerable.Repeat(Far, areas.Length).ToArray();
            foreach (int id in shallow) { travel[id] = 0; queue.Enqueue(id); }
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int next in areas[id].Neighbors)
                {
                    if (!Valid(next) || areas[next].Busy || travel[next] <= travel[id] + 1) continue;
                    if (areas[next].Sea && !SeaTransit(next) && !HostileBlocker(next)) continue;
                    travel[next] = travel[id] + 1;
                    if (areas[next].Sea) queue.Enqueue(next);
                }
            }
            bool NeedsSupport(TacticalArea a) => a.Neighbors.Any(n => Valid(n) && !areas[n].Sea
                && areas[n].Owner >= 0 && areas[n].Alliance != board.Alliance);
            var targets = areas.Where(a => Valid(a.Id) && !a.Sea && !a.Busy && !members.Contains(a.Id) && !launch.Contains(a.Id)
                && a.Neighbors.Any(n => Valid(n) && areas[n].Sea) && travel[a.Id] < Far
                && (a.Owner < 0 || a.Alliance != board.Alliance || NeedsSupport(a))).ToArray();
            if (!passengers)
                targets = targets.Where(a => land.Any(source => access.Departure.NormalTarget(source, a.Id))
                    || launch.Any(source => access.Departure.Bypass(board, access, source, a.Id))).ToArray();
            var estimates = new TacticalLandingTimeEstimator(board, sea.Concat(land).Concat(launch).ToArray(), token);
            int[] delays = Enumerable.Repeat(Far, areas.Length).ToArray();
            bool[] estimated = new bool[areas.Length];
            int defended = Math.Max(1, targets.Count(a => a.Owner != board.Country && a.Units.Length > 0)
                + areas.Count(a => HostileBlocker(a.Id) && travel[a.Id] < Far));
            int Delay(int id)
            {
                if (estimated[id]) return delays[id];
                estimated[id] = true;
                var estimate = estimates.Estimate(areas[id], travel[id],
                    Math.Max(128, board.Policy.LandingRoutePlanningNodes / defended));
                return delays[id] = estimate.Complete ? estimate.ExtraTurns : Far;
            }
            // Forward time search pays only for enemies on the chosen path.
            // A longer empty corridor can beat a short route through a fleet.
            var timed = Enumerable.Repeat(Far, areas.Length).ToArray();
            var frontier = new PriorityQueue<int, int>();
            foreach (int id in shallow) { timed[id] = 0; frontier.Enqueue(id, 0); }
            int minTime = Far;
            var targetIds = targets.Select(a => a.Id).ToHashSet();
            while (frontier.TryDequeue(out int id, out int time))
            {
                token.ThrowIfCancellationRequested();
                if (time != timed[id] || time > minTime + 2) continue;
                foreach (int next in areas[id].Neighbors)
                {
                    if (!Valid(next) || areas[next].Busy) continue;
                    bool seaNext = areas[next].Sea;
                    if (seaNext ? !SeaTransit(next) && !HostileBlocker(next) : !targetIds.Contains(next)) continue;
                    int delay = seaNext && !HostileBlocker(next) ? 0 : Delay(next);
                    int arrival = time + 1 + delay;
                    if (delay >= Far || arrival >= timed[next] || arrival > minTime + 2) continue;
                    timed[next] = arrival;
                    if (seaNext) frontier.Enqueue(next, arrival);
                    else minTime = Math.Min(minTime, arrival);
                }
            }
            int[] faces = targets.Where(a => timed[a.Id] < Far && timed[a.Id] <= minTime + 2)
                .Select(a => a.Id).Order().ToArray();
            launch = launch.Where(source => faces.Any(target => access.Departure.Bypass(board, access, source, target))).ToArray();
            land = land.Where(source => faces.Any(target => access.Departure.NormalTarget(source, target))).ToArray();
            if (!passengers && land.Length == 0 && launch.Length == 0) continue;
            int[] outward = Enumerable.Repeat(Far, areas.Length).ToArray();
            int[] nextSteps = Enumerable.Repeat(-1, areas.Length).ToArray();
            var front = new PriorityQueue<int, int>();
            foreach (int id in faces) { outward[id] = delays[id]; front.Enqueue(id, outward[id]); }
            while (front.TryDequeue(out int id, out int time))
            {
                token.ThrowIfCancellationRequested();
                if (time != outward[id]) continue;
                int entry = 1 + (areas[id].Sea && HostileBlocker(id) ? delays[id] : 0);
                foreach (int previous in incoming[id])
                    if ((SeaTransit(previous) || HostileBlocker(previous) && delays[previous] < Far)
                        && outward[previous] > outward[id] + entry)
                    { outward[previous] = outward[id] + entry; nextSteps[previous] = id; front.Enqueue(previous, outward[previous]); }
            }
            result.Add(new(sea, land, boundary, inner, faces, outward, delays, nextSteps, launch));
        }
        return result.ToArray();
    }
}
