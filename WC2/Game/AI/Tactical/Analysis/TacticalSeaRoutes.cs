namespace WC2.AI;

/// <summary>Reverse sea-distance fields shared by every passenger with the same
/// safety cutoff in this immutable sector plan. Land is a terminal, never transit.</summary>
internal sealed class TacticalSeaRoutes(TacticalRules rules, double[] pressure)
{
    private sealed record Field(Dictionary<int, (int Distance, int Landing)> Nodes, bool Complete);
    private readonly Dictionary<(int Hp, bool Friendly, bool Ring, bool Port, int Cover, bool Campaign, bool Staging, bool Bridgehead, int Goal, bool NewVoyage, int Avoid, TacticalLandingCluster Cluster), Field> fields = new();
    private TacticalLandingAccess access;
    private readonly TacticalVoyagePreferences voyage = new(rules.Snapshot, rules.Cancellation);
    private int[][] incoming;
    private bool topologyReady;
    private TacticalArea[] ringGoals;
    internal readonly record struct Route(int First, int Landing, int Steps, bool Friendly);

    internal Route? FindPort(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0) =>
        Choose(source, unit, Get(unit, false, port: true, coverHp: coverHp, newVoyage: !source.Sea), false, first, coverHp);

    internal Route? FindBridgehead(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0) => !rules.Snapshot.PostAttackPlanning ? null
        : Choose(source, unit, Get(unit, true, coverHp: coverHp, bridgehead: true), true, first, coverHp);

    // The transport and its escort must follow the same mission, including
    // reinforcement of a friendly coast when there is no locked landing.
    internal Route? FindTransport(TacticalArea source, TacticalUnit unit) =>
        rules.Snapshot.LandingRegion?.ClusterAt(source.Id) is { } cluster
            ? FindCluster(source, unit, cluster)
            :
        rules.Snapshot.Campaign?.LandingGoal is >= 0 || rules.Snapshot.LandingRegion?.Selected is not null
            ? SelectLandingRoute(source, unit, FindLocked(source, unit), FindOpen(source, unit))
            : FindBridgehead(source, unit) ?? FindOpen(source, unit);

    /// <summary>Return only a hostile coast route for comparing a friendly
    /// return. A farther friendly coast must not pull a voyage away from the
    /// shorter active landing direction.</summary>
    internal Route? FindHostile(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        var field = Get(unit, false, coverHp: coverHp,
            campaign: rules.Snapshot.Campaign?.LandingGoal is >= 0,
            goal: rules.Snapshot.Campaign?.LandingGoal ?? -1,
            cluster: rules.Snapshot.LandingRegion?.ClusterAt(source.Id));
        return Choose(source, unit, field, false, first, coverHp,
            campaign: rules.Snapshot.Campaign?.LandingGoal is >= 0);
    }

    /// <summary>Open landing search used as a fallback inside a committed landing
    /// region. A locked beach remains preferred while it is competitive; when a
    /// blocker makes it materially slower, another legal coast may establish the
    /// same land front. This keeps the operation identity without point fixation.</summary>
    private Route? SelectLandingRoute(TacticalArea source, TacticalUnit unit, Route? locked, Route? open)
    {
        if (!locked.HasValue)
            // During an active regional landing, a friendly fallback is a
            // return route, not progress.  Keep the formation offshore while
            // the candidate search is still viable; a friendly landing is
            // handled by the explicit return/staging planner.
            return open is { Friendly: true } && rules.Snapshot.LandingRegion?.Selected is not null
                && !OriginNeedsReinforcement(source) ? null : open;
        if (!open.HasValue) return locked;
        int slack = Math.Max(1, rules.Snapshot.Policy.LandingChoiceDistanceSlack);
        return open.Value.Steps + slack < locked.Value.Steps ? open : locked;
    }

    internal Route? FindOpen(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        var blockade = Choose(source, unit, Get(unit, false, ring: true, coverHp: coverHp,
            newVoyage: !source.Sea), false, first, coverHp);
        if (blockade.HasValue) return blockade;
        var enemy = Get(unit, false, coverHp: coverHp, newVoyage: !source.Sea);
        var route = Choose(source, unit, enemy, false, first, coverHp);
        if (route.HasValue || !source.Sea || !enemy.Complete) return route;
        if (rules.Snapshot.PostAttackPlanning && source.Neighbors.Any(id => !rules.ReadArea(id).Sea
            && rules.Hostile(rules.ReadArea(id)) && rules.ReadArea(id).Units.Length > 0)) return null;
        return Choose(source, unit, Get(unit, true, coverHp: coverHp), true, first, coverHp);
    }

    internal Route? FindAlternative(TacticalArea source, TacticalUnit unit, Route mission, int first, int coverHp) =>
        Choose(source, unit, Get(unit, mission.Friendly, coverHp: coverHp,
            campaign: rules.Snapshot.Campaign?.LandingGoal is >= 0, goal: mission.Landing, avoid: source.Id,
            cluster: rules.Snapshot.LandingRegion?.ClusterAt(source.Id)),
            mission.Friendly, first, coverHp, campaign: rules.Snapshot.Campaign?.LandingGoal is >= 0);

    internal Route? FindCampaign(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        if (rules.Snapshot.LandingRegion?.ClusterAt(source.Id) is { } cluster)
            return FindCluster(source, unit, cluster, first, coverHp);
        if (rules.Snapshot.Campaign?.LandingGoal is >= 0 || rules.Snapshot.LandingRegion?.Selected is not null)
            return FindLocked(source, unit, first, coverHp);
        if (rules.Snapshot.Maritime?.Active != true)
            return null;
        // Once regional sea control has published an ordered approach route,
        // use its next physical sea cell before rebuilding a generic hostile
        // field.  The generic field can change its nearest hostile shoreline
        // after every combat result, which caused the same transport to move
        // 600->601 and then 601->589 on the next turn.
        var directed = FindSeaControlStep(source, unit, first, coverHp);
        if (directed.HasValue)
            return directed;
        // Do not fall back to a fresh nearest-hostile search while a regional
        // sea-control route is active. That fallback is what can reverse a
        // convoy on the next turn after the local threat estimate changes.
        if (rules.Snapshot.Campaign?.SeaControl?.Missions.Any(m =>
                (m.Operation.SeaControl.ApproachRoute ?? []).Length > 0) == true)
            return null;
        // With no land front and sufficient relative income, exposure is no
        // longer a veto on embarking. Physical entry, occupancy and capacity
        // remain mandatory; ordinary optional sea missions retain their cutoff.
        if (CampaignStaging(source))
        {
            var landing = Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true), false, first, coverHp, campaign: true);
            // Staging is itself a valid operation. Do not require the source
            // to be one sea step from the beach: rear assault troops and
            // standoff fire should enter a verified safe route prefix now.
            return landing;
        }
        return Choose(source, unit, Get(unit, false, port: true, coverHp: coverHp, campaign: true), false, first, coverHp, campaign: true)
            ?? Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true), false, first, coverHp, campaign: true)
            ?? Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true, staging: true), false, first, coverHp, campaign: true);
    }

    private Route? FindSeaControlStep(TacticalArea source, TacticalUnit unit, int first, int coverHp)
    {
        var control = rules.Snapshot.Campaign?.SeaControl;
        if (control == null) return null;
        Route? best = null;
        foreach (var mission in control.Missions)
        {
            var route = mission.Operation.SeaControl.ApproachRoute ?? [];
            int index = Array.IndexOf(route, source.Id);
            if (index < 0 || index + 1 >= route.Length) continue;
            int next = route[index + 1];
            if (first >= 0 && next != first) continue;
            var area = rules.ReadArea(next);
            if (!area.Sea || !area.Enabled || area.Busy || area.Spectator
                || !rules.CanEnter(area, unit with { Cards = unit.Cards | (1 << (int)CARRIER) },
                    rules.Snapshot.Country, rules.Snapshot.Alliance)
                || !voyage.CanMove(unit, source.Id, next, escorted: area.Owner == rules.Snapshot.Country))
                continue;
            var candidate = new Route(next, mission.Operation.Target, 1, false);
            if (best == null || candidate.Landing == rules.Snapshot.Campaign.LandingGoal)
                best = candidate;
        }
        return best;
    }

    internal Route? FindLocked(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        if (rules.Snapshot.LandingRegion?.ClusterAt(source.Id) is { } cluster)
            return FindCluster(source, unit, cluster, first, coverHp);
        int goal = rules.Snapshot.Campaign?.LandingGoal ?? -1;
        // A landing campaign may now represent a region rather than one
        // permanently locked beach. Prefer the currently selected candidate
        // when the campaign has not materialized a concrete target yet.
        if (goal < 0)
            goal = rules.Snapshot.LandingRegion?.Selected?.Target ?? -1;
        if (goal < 0)
            return null;
        // Once offshore, stay to clear this beach instead of leaving to collect
        // another convoy or capture an unrelated port. Empty beaches are taken
        // immediately, irrespective of ownership changes by earlier landings.
        // The operation has already compared legal detours with its original
        // contact deadline. Stop at the enemy obstruction while the fleet clears
        // it; never reinterpret an allied obstruction as this staging target.
        if (rules.Snapshot.Campaign?.Landing is { RequiresBreakthrough: true, RouteBlocker: >= 0 } operation)
            return Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true,
                staging: true, goal: operation.RouteBlocker), false, first, coverHp, campaign: true);
        // Once the locked beach contains an enemy stack, it is an active
        // clearing operation. Do not pull transports toward another candidate
        // merely because that candidate is one sea step shorter.
        if (rules.Snapshot.Areas[goal].Units.Length > 0)
        {
            var occupiedPrimary = Choose(source, unit,
                Get(unit, false, coverHp: coverHp, campaign: true, goal: goal),
                false, first, coverHp, campaign: true);
            if (occupiedPrimary.HasValue || source.Neighbors.Contains(goal))
                return occupiedPrimary;
            // A rear transport may still advance toward the locked beach, but
            // a transport already adjacent to its occupied shore must wait for
            // clearing instead of switching to a different port.
            return Choose(source, unit, Get(unit, false, coverHp: coverHp,
                campaign: true, staging: true, goal: goal), false, first, coverHp, campaign: true);
        }
        // A region has one strategic identity but many physical shores.  Pick
        // the best candidate from this unit's actual source area, rather than
        // forcing every transport group to sail toward the same global edge.
        var targets = new[] { goal }
            .Concat(rules.Snapshot.LandingRegion?.Candidates
                .Where(c => c.Target != goal)
                .OrderBy(c => c.EstablishmentTime)
                .Select(c => c.Target) ?? [])
            .Distinct()
            .Where(id => id >= 0 && id < rules.Snapshot.Areas.Length)
            .ToArray();
        Route? best = null;
        foreach (int candidateTarget in targets)
        {
            var field = Get(unit, false, coverHp: coverHp, campaign: true, goal: candidateTarget);
            var candidate = Choose(source, unit, field, false, first, coverHp, campaign: true);
            if (candidate is not { } route)
                continue;
            if (best is not { } current || route.Steps < current.Steps
                || route.Steps == current.Steps && route.Landing == goal && current.Landing != goal)
                best = route;
        }
        return best ?? Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true,
            staging: true, goal: goal), false, first, coverHp, campaign: true);
    }

    internal bool OriginNeedsReinforcement(TacticalArea source)
    {
        var board = rules.Snapshot;
        if (board.LandingRegion?.ClusterAt(source.Id) is { } cluster)
            return cluster.DepartureLand.Length == 0;
        var starts = source.Neighbors.Where(id => board.Areas[id].Enabled && !board.Areas[id].Sea
            && board.Areas[id].Owner == board.Country).ToArray();
        if (starts.Length == 0) return false;
        var seen = starts.ToHashSet();
        var queue = new Queue<int>(starts);
        while (queue.TryDequeue(out int id))
        {
            var area = board.Areas[id];
            if (area.Neighbors.Any(n => board.Areas[n].Enabled && !board.Areas[n].Sea
                && board.Areas[n].Owner != board.Country && board.Areas[n].Alliance != board.Alliance))
                return true;
            foreach (int next in area.Neighbors)
                if (board.Areas[next].Enabled && !board.Areas[next].Sea
                    && board.Areas[next].Owner == board.Country && seen.Add(next))
                    queue.Enqueue(next);
        }
        return false;
    }

    private Route? FindCluster(TacticalArea source, TacticalUnit unit, TacticalLandingCluster cluster,
        int first = -1, int coverHp = 0)
    {
        Route? best = null;
        double bestLoss = double.PositiveInfinity;
        bool bestProgress = false, bestStaging = true;
        int bestTime = TacticalLandingClusters.Far;
        var board = rules.Snapshot;
        foreach (int face in cluster.Faces)
        {
            if (!rules.TryWork()) break;
            if (!source.Sea && !(cluster.DepartureLand.Contains(source.Id)
                    && TacticalLandingAccess.Resolve(board).Departure.NormalTarget(source.Id, face))
                && TacticalLandingAccess.BypassTarget(board, face, source.Id) < 0) continue;
            var target = rules.ReadArea(face);
            // Allied land remains subject to the ordinary no-annexation rule.
            // Friendly bridgeheads can still receive our own reinforcements.
            var field = Get(unit, false, coverHp: coverHp, campaign: true, goal: face, cluster: cluster);
            var candidate = Choose(source, unit, field, target.Owner == board.Country, first, coverHp, campaign: true);
            bool staging = false;
            if (candidate == null && target.Units.Length > 0 && !source.Neighbors.Contains(face))
            {
                candidate = Choose(source, unit, Get(unit, false, coverHp: coverHp, campaign: true,
                    staging: true, goal: face, cluster: cluster), false, first, coverHp, campaign: true);
                // Arriving beside a defended shore is not already a landing.
                // Count the remaining shore step when comparing with open beaches.
                if (candidate is { } approach) candidate = approach with { Landing = face, Steps = approach.Steps + 1 };
                staging = true;
            }
            if (candidate is not { } route) continue;
            double loss = 0;
            if (!board.Areas[route.First].Sea)
            {
                if (!TacticalLandingBatches.HasRoom(board, target)) continue;
                var risk = TacticalOccupation.Assess(rules, source, target, unit);
                if (!risk.Complete || risk.Damage > unit.Hp * board.Policy.AdvanceLossTolerance) continue;
                loss = risk.Damage;
            }
            bool progress = !board.Areas[route.First].Sea || cluster.FaceDepth[route.First] < cluster.FaceDepth[source.Id];
            int time = route.Steps + cluster.CaptureDelay(face);
            if (best == null || progress && !bestProgress
                || progress == bestProgress && (time < bestTime
                    || time == bestTime && (!staging && bestStaging
                        || staging == bestStaging && loss < bestLoss)))
            { best = route; bestLoss = loss; bestProgress = progress; bestStaging = staging; bestTime = time; }
        }
        return best;
    }

    private bool CampaignStaging(TacticalArea area) => area.Sea && area.Neighbors.Any(id =>
        !rules.ReadArea(id).Sea && rules.Snapshot.Maritime.TargetsCountry(rules.ReadArea(id).Owner));

    internal Route? Find(TacticalArea source, TacticalUnit unit, int first = -1, int coverHp = 0)
    {
        if (rules.Snapshot.Campaign?.LandingGoal is >= 0)
            return FindLocked(source, unit, first, coverHp);
        return FindOpen(source, unit, first, coverHp);
    }

    private Field Get(TacticalUnit unit, bool friendly, bool ring = false, bool port = false, int coverHp = 0,
        bool campaign = false, bool staging = false, bool bridgehead = false, int goal = -1, bool newVoyage = false, int avoid = -1,
        TacticalLandingCluster cluster = null)
    {
        var key = (unit.Hp, friendly, ring, port, coverHp, campaign, staging, bridgehead, goal, newVoyage, avoid, cluster);
        if (fields.TryGetValue(key, out var saved))
            return saved;
        var board = rules.Snapshot;
        incoming ??= TacticalTopologyIndex.Resolve(board).Incoming;
        if (!topologyReady)
        {
            foreach (var area in board.Areas)
            {
                rules.Reads?.Map(area.Id);
            }
            topologyReady = true;
        }
        var passenger = unit with
        {
            Cards = unit.Cards | (1 << (int)CARRIER)
        };
        var nodes = new Dictionary<int, (int Distance, int Landing)>();
        var queue = new Queue<int>();
        // Ring geometry is identical for every passenger in this snapshot;
        // only capacity and safety depend on the particular unit.
        // Port capture is an independent sea objective, even without a land
        // landing or a currently affordable/unlocked naval recruitment option.
        var goals = goal >= 0 ? board.Areas.Where(a => staging ? a.Sea && a.Neighbors.Contains(goal) : a.Id == goal)
            : staging ? board.Areas.Where(a => a.Sea && CampaignStaging(a))
            : port ? board.Areas.Where(a => a.Type == PORT && a.Sea && a.Units.Length == 0
                && (a.Owner < 0 || rules.Hostile(a)))
            : ring ? ringGoals ??= board.Areas.Where(a => TacticalEncirclement.ClosesSeaGap(rules, a)).ToArray()
            : board.Areas.Where(a => !a.Sea);
        foreach (var target in goals
            .OrderByDescending(a => a.StrategicValue).ThenBy(a => a.Id))
        {
            if (newVoyage && board.PostAttackPlanning && !friendly && !ring && !port && !staging
                && !TacticalLandingAccess.AllowsObjective(board, target.Id))
                continue;
            if (campaign && goal < 0 && !staging && !port && board.Maritime?.TargetsCountry(target.Owner) != true)
                continue;
            if (bridgehead && !target.Neighbors.Any(id => !rules.ReadArea(id).Sea && rules.Hostile(rules.ReadArea(id))))
                continue;
            if (!(port || ring || staging ? board.AdaptivePlanning || campaign || pressure[target.Id] < SafetyHp(target.Id, unit, coverHp) * .4
                    : friendly ? target.Owner == board.Country : rules.Hostile(target)
                        || goal >= 0 && (target.Owner == board.Country || target.Owner < 0))
                || !rules.CanEnter(target, passenger, board.Country, board.Alliance))
                continue;
            nodes[target.Id] = (0, target.Id);
            queue.Enqueue(target.Id);
        }
        int visited = 0;
        bool complete = true;
        if (cluster != null)
        {
            // Use the same enemy-clearance costs as the cluster time field.
            // Hostile occupied sea is a conceptual future edge; Choose still
            // requires the immediate step to be legal in the actual board.
            var front = new PriorityQueue<int, int>();
            foreach (int id in nodes.Keys) front.Enqueue(id, 0);
            while (front.TryDequeue(out int id, out int time))
            {
                if (time != nodes[id].Distance) continue;
                if (visited++ >= board.Policy.SearchNodes || !rules.TryWork()) { complete = false; break; }
                int entry = 1 + (board.Areas[id].Sea && board.Areas[id].Owner >= 0
                    && board.Areas[id].Alliance != board.Alliance && board.Areas[id].Units.Length > 0
                        ? cluster.CaptureDelay(id) : 0);
                foreach (int previous in incoming[id])
                {
                    if (previous == avoid) continue;
                    var sea = rules.ReadArea(previous);
                    bool blocker = sea.Owner >= 0 && sea.Alliance != board.Alliance && sea.Units.Length > 0
                        && cluster.CaptureDelay(previous) < TacticalLandingClusters.Far;
                    if (!sea.Sea || !sea.Enabled || sea.Busy || sea.Spectator
                        || !blocker && !rules.CanEnter(sea, passenger, board.Country, board.Alliance)) continue;
                    int next = time + entry;
                    if (nodes.TryGetValue(previous, out var old) && old.Distance <= next) continue;
                    nodes[previous] = (next, nodes[id].Landing); front.Enqueue(previous, next);
                }
            }
            var timedField = new Field(nodes, complete);
            fields[key] = timedField;
            return timedField;
        }
        while (queue.TryDequeue(out int id))
        {
            if (visited++ >= board.Policy.SearchNodes || !rules.TryWork())
            {
                complete = false;
                break;
            }
            foreach (int previous in incoming[id])
            {
                // A detour must reach the coast without immediately coming
                // back through its departure cell toward the blocked first step.
                if (previous == avoid) continue;
                var sea = rules.ReadArea(previous);
                if (!sea.Sea || nodes.ContainsKey(previous) || !board.AdaptivePlanning && !campaign && pressure[previous] >= SafetyHp(previous, unit, coverHp) * .4
                    || !rules.CanEnter(sea, passenger, board.Country, board.Alliance))
                    continue;
                nodes[previous] = (nodes[id].Distance + 1, nodes[id].Landing);
                queue.Enqueue(previous);
            }
        }
        var result = new Field(nodes, complete);
        fields[key] = result;
        return result;
    }

    private Route? Choose(TacticalArea source, TacticalUnit unit, Field field, bool friendly, int first = -1, int coverHp = 0,
        bool campaign = false)
    {
        var board = rules.Snapshot;
        var passenger = unit with
        {
            Cards = unit.Cards | (1 << (int)CARRIER)
        };
        Route? best = null;
        foreach (int id in source.Neighbors)
        {
            if (first >= 0 && id != first)
                continue;
            var next = rules.ReadArea(id);
            if (!source.Sea && !next.Sea || !field.Nodes.TryGetValue(id, out var node)
                || !board.AdaptivePlanning && !campaign && next.Sea && pressure[id] >= SafetyHp(id, unit, coverHp) * .4
                || !rules.CanEnter(next, passenger, board.Country, board.Alliance))
                continue;
            // Reverse fields contain the current source whenever it can be
            // traversed. Only decreasing distance is progress; choosing any
            // neighboring field node allowed a one-hop retreat on replanning.
            if (field.Nodes.TryGetValue(source.Id, out var current) && node.Distance >= current.Distance)
                continue;
            if (!voyage.CanMove(unit, source.Id, id, coverHp > 0 ? true : null))
                continue;
            var candidate = new Route(id, node.Landing, node.Distance + 1, friendly);
            if (!best.HasValue || candidate.Steps < best.Value.Steps
                || candidate.Steps == best.Value.Steps && (board.Areas[candidate.Landing].StrategicValue
                    > board.Areas[best.Value.Landing].StrategicValue
                    || candidate.Landing == best.Value.Landing && candidate.First < best.Value.First))
                best = candidate;
        }
        return best;
    }

    private double SafetyHp(int id, TacticalUnit unit, int coverHp)
    {
        var board = rules.Snapshot;
        if (!board.PostAttackPlanning)
            return unit.Hp;
        var area = rules.ReadArea(id);
        // Only an actual front defender, or an explicitly planned moving screen,
        // can absorb fire. A distant nominal fleet supplies no imaginary cover.
        double resident = area.Owner == board.Country && area.Units.Length > 0
            ? TacticalUnitStrength.Evaluate(area.Units[0]).Durability : 0;
        return Math.Max(unit.Hp, Math.Max(coverHp, resident));
    }
}
