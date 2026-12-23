namespace WC2.AI;

internal sealed partial class TacticalForceOrganization
{
    private int Home(int area) => area >= 0 && area < home.Length && home[area] >= 0 ? home[area] : Math.Max(0, area);
    private double Power(AiForceCluster group) => group.Units.Where(liveUnits.ContainsKey)
        .Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
    // A domestic cluster has exactly one primary plan. Cross-plan support is a
    // turn-local borrowing decision and is deliberately not persisted as a
    // second duty or a second budget owner.
    private IEnumerable<Task> Duties(AiForceCluster group) => string.IsNullOrEmpty(group.Task)
        ? [] : tasks.TryGetValue(group.Task, out var task) ? [task] : [];
    private double Required(AiForceCluster group) => Duties(group).GroupBy(t => t.Target).Sum(g => g.Max(t =>
    {
        var peers = (groups?.Values.AsEnumerable() ?? workingGroups).Where(c => c.Task == t.Key
            || c.SupportingTasks?.Contains(t.Key) == true).ToArray();
        double total = peers.Sum(Power);
        return t.Need * (total > 0 ? Power(group) / total : 1);
    }));

    private void PartitionHomes()
    {
        var queue = new Queue<int>();
        bool Land(int id) => board.Areas[id] is { Enabled: true, Sea: false, Spectator: false } a && a.Owner == board.Country;
        foreach (var area in board.Areas.Where(a => Land(a.Id)))
        {
            if (home[area.Id] >= 0) continue;
            home[area.Id] = area.Id; queue.Enqueue(area.Id);
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                foreach (int next in board.Areas[id].Neighbors)
                    if (Land(next) && home[next] < 0) { home[next] = area.Id; queue.Enqueue(next); }
            }
        }
        // Only seas inherit the nearest departure home. Enemy land cannot join
        // two domestic commands into a single theater through a geometric shortcut.
        foreach (var area in board.Areas.Where(a => Land(a.Id))) queue.Enqueue(area.Id);
        while (queue.TryDequeue(out int id))
            foreach (int next in board.Areas[id].Neighbors)
                if (board.Areas[next] is { Enabled: true, Sea: true, Spectator: false } && home[next] < 0)
                { home[next] = home[id]; queue.Enqueue(next); }
    }

    private int[] Field(int target, bool sea)
    {
        if (fields.TryGetValue((target, sea), out var field)) return field;
        field = Enumerable.Repeat(int.MaxValue / 4, board.Areas.Length).ToArray();
        if (target < 0 || target >= field.Length) return field;
        var queue = new Queue<int>(); field[target] = 0; queue.Enqueue(target);
        var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int previous in incoming[id])
            {
                var a = board.Areas[previous];
                if (!a.Enabled || a.Spectator || !sea && (a.Sea || a.Owner >= 0 && a.Owner != board.Country && a.Alliance == board.Alliance)
                    || field[previous] <= field[id] + 1) continue;
                field[previous] = field[id] + 1; queue.Enqueue(previous);
            }
        }
        return fields[(target, sea)] = field;
    }
    private int SeaDistance(int target, int source)
    {
        if (target < 0 || target >= board.Areas.Length || source < 0 || source >= board.Areas.Length
            || !board.Areas[target].Sea || !board.Areas[source].Sea) return TacticalLandingClusters.Far;
        if (!seaFields.TryGetValue(target, out var distance))
        {
            distance = Enumerable.Repeat(TacticalLandingClusters.Far, board.Areas.Length).ToArray();
            var queue = new Queue<int>(); distance[target] = 0; queue.Enqueue(target);
            while (queue.TryDequeue(out int id))
            {
                token.ThrowIfCancellationRequested();
                if (distance[id] >= board.Policy.SeaControlReinforcementRadius) continue;
                foreach (int next in board.Areas[id].Neighbors)
                    if (board.Areas[next].Enabled && board.Areas[next].Sea
                        && distance[next] > distance[id] + 1)
                    { distance[next] = distance[id] + 1; queue.Enqueue(next); }
            }
            seaFields[target] = distance;
        }
        return distance[source];
    }

    private int Distance(int target, int source, bool sea) => sea ? SeaDistance(target, source) : Field(target, false)[source];

    private int TaskDistance(Task task, int source)
    {
        if (task.Travel == null) return Distance(task.Role == AiForceRole.Defense ? task.Anchor : task.Target,
            source, task.Role == AiForceRole.SeaControl);
        if (!landingFields.TryGetValue(task.Key, out var field))
        {
            // Reuse the landing algorithm's multi-face time field, including
            // route-clearance costs. Do not recreate a single-point voyage.
            field = (int[])task.Travel.Clone();
            var frontier = new PriorityQueue<int, int>();
            foreach (int id in task.Scope.Where(id => board.Areas[id].Sea)
                .Concat(task.Scope.Where(id => !board.Areas[id].Sea).SelectMany(id => board.Areas[id].Neighbors.Where(n => board.Areas[n].Sea)))
                .Distinct().Where(id => field[id] < TacticalLandingClusters.Far))
                frontier.Enqueue(id, field[id]);
            var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
            while (frontier.TryDequeue(out int id, out int time))
            {
                token.ThrowIfCancellationRequested();
                if (time != field[id]) continue;
                foreach (int previous in incoming[id])
                    if (task.Scope.Contains(previous) && !board.Areas[previous].Sea
                        && board.Areas[previous].Owner == board.Country && field[previous] > time + 1)
                    { field[previous] = time + 1; frontier.Enqueue(previous, time + 1); }
            }
            landingFields[task.Key] = field;
        }
        return field[source];
    }

    private IEnumerable<Task> Requests()
    {
        foreach (var p in board.CampaignState?.Plans ?? [])
        {
            if (p.Activity != AiPlanActivity.Active) continue;
            if (p is TacticalStrategicOperation { Maritime: false } land)
            {
                var scope = land.Members.ToHashSet();
                int frontDistance = land.Members.Select(id => Distance(land.Target, id, false))
                    .DefaultIfEmpty(board.Policy.ForceReinforcementRadius).Min();
                // Region partitions schedule evaluation; nearby real armies
                // are eligible even just outside a region's original Members.
                scope.UnionWith(board.Areas.Where(a => a.Enabled && !a.Spectator && !a.Sea && a.Owner == board.Country
                    && Distance(land.Target, a.Id, false) <= Math.Min(board.Policy.ForceReinforcementRadius,
                        frontDistance + board.Policy.ForceAssemblyRadius)
                    && Distance(land.Anchor, a.Id, false) <= board.Policy.ForceReinforcementRadius).Select(a => a.Id));
                double priority = land.Value * TacticalPlanBudgetPriority.Evaluate(board.Policy, new(
                    land.Threat / Math.Max(1, land.OwnPower + land.Threat), 1,
                    Math.Min(1, TacticalLandAttackProgress.IdleTurns(board, land) / 5d),
                    land.EnemyPower / Math.Max(1, land.OwnPower + land.EnemyPower),
                    Math.Min(1, land.OwnPower / Math.Max(1, land.EnemyPower)))).Multiplier;
                yield return new(land.PlanKey, land.Goal == StrategicGoal.Protect ? AiForceRole.Defense : AiForceRole.Attack,
                    land.Anchor, land.Target, scope, Math.Max(1, land.EnemyPower * board.Policy.ForceTaskPowerRatio), priority, land);
            }
            else if (p is AiOperation { Kind: AiOperationKind.BridgeheadExpansion or AiOperationKind.Foothold or AiOperationKind.Elimination } local)
            {
                var scope = board.Areas.Where(a => a.Owner == board.Country && !a.Sea
                    && Distance(local.Target, a.Id, false) <= board.Policy.ForceReinforcementRadius).Select(a => a.Id).ToHashSet();
                yield return new(local.PlanKey, AiForceRole.Attack, local.Origin, local.Target, scope,
                    Math.Max(1, board.Areas[local.Target].Units.Sum(TacticalUnitStrength.EvaluatePower) * board.Policy.ForceTaskPowerRatio),
                    board.Areas[local.Target].StrategicValue + 1, local);
            }
        }
        var voyages = new Dictionary<int, (HashSet<int> Sources, HashSet<TacticalLandingCluster> Geometries)>();
        var sailingOwners = (board.CampaignState?.Forces.Clusters ?? [])
            .Where(c => c.GuardAnchor >= 0 && c.Task == $"voyage/{c.GuardAnchor}")
            .SelectMany(c => c.Units.Select(id => (Unit: id, District: c.GuardAnchor)))
            .ToDictionary(p => p.Unit, p => p.District);
        foreach (var cluster in board.LandingRegion?.Clusters ?? [])
        {
            if (cluster.Faces.Length == 0) continue;
            foreach (int source in cluster.DepartureLand.Concat(cluster.LaunchLand).Concat(cluster.Sea).Distinct())
            {
                // Continental landing geometry is not a nationwide manpower
                // pool. Land recruits belong to one local source district;
                // an existing sea wave retains its source while it sails.
                int district = guardRegions.At(source);
                if (board.Areas[source].Sea)
                {
                    var original = board.Areas[source].Units.Where(u => sailingOwners.ContainsKey(u.Key))
                        .GroupBy(u => sailingOwners[u.Key]).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
                    if (original != null) district = original.Key;
                }
                if (!voyages.TryGetValue(district, out var voyage))
                    voyages[district] = voyage = ([], []);
                voyage.Sources.Add(source);
                voyage.Geometries.Add(cluster);
            }
        }
        foreach (var (district, voyage) in voyages.OrderBy(p => p.Key))
        {
            var sources = voyage.Sources;
            var faces = voyage.Geometries.SelectMany(c => c.Faces).Distinct().ToArray();
            var travel = Enumerable.Range(0, board.Areas.Length).Select(id => voyage.Geometries.Min(c => c.FaceDepth[id])).ToArray();
            // Inland districts can reinforce a coast outside their own district.
            // Keep eligibility local, but extend travel times through real own
            // land so a unified continent can mobilize its interior normally.
            var inland = new PriorityQueue<int, int>();
            foreach (var area in board.Areas.Where(a => a.Sea && travel[a.Id] < TacticalLandingClusters.Far))
                inland.Enqueue(area.Id, travel[area.Id]);
            var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
            while (inland.TryDequeue(out int id, out int time))
            {
                token.ThrowIfCancellationRequested();
                if (time != travel[id]) continue;
                foreach (int previous in incoming[id])
                    if (board.Areas[previous] is { Enabled: true, Sea: false, Spectator: false } land
                        && land.Owner == board.Country && travel[previous] > time + 1)
                    { travel[previous] = time + 1; inland.Enqueue(previous, time + 1); }
            }
            int anchor = sources.Where(id => !board.Areas[id].Sea && board.Areas[id].Neighbors.Any(n => board.Areas[n].Enabled
                    && board.Areas[n].Sea && travel[n] < TacticalLandingClusters.Far))
                .OrderBy(id => board.Areas[id].Neighbors.Where(n => board.Areas[n].Sea).Select(n => travel[n])
                    .DefaultIfEmpty(TacticalLandingClusters.Far).Min()).ThenBy(id => id).FirstOrDefault(-1);
            if (!sources.Any(id => board.Areas[id].Owner == board.Country && travel[id] < TacticalLandingClusters.Far
                && board.Areas[id].Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()))) continue;
            if (anchor < 0) anchor = sources.Where(id => board.Areas[id].Units.Any(u => u.Hp > 0))
                .OrderBy(id => travel[id]).ThenBy(id => id).FirstOrDefault(sources.Min());
            int coast = board.Areas[anchor].Sea ? -1 : voyage.Geometries.SelectMany(c => c.DepartureLand.Concat(c.LaunchLand))
                .Distinct().Where(id => board.Areas[id].Neighbors.Any(n => board.Areas[n].Sea
                    && travel[n] < TacticalLandingClusters.Far) && LocalDistance(id, anchor) < TacticalLandingClusters.Far)
                .OrderBy(id => LocalDistance(id, anchor) + board.Areas[id].Neighbors.Where(n => board.Areas[n].Sea)
                    .Min(n => travel[n])).ThenBy(id => id).FirstOrDefault(-1);
            if (!board.Areas[anchor].Sea && coast < 0) continue;
            int routeStart = board.Areas[anchor].Sea ? anchor : board.Areas[coast].Neighbors.Where(n => board.Areas[n].Sea)
                .OrderBy(n => travel[n]).ThenBy(n => n).FirstOrDefault(anchor);
            var geometry = voyage.Geometries.OrderBy(c => c.FaceDepth[routeStart]).First();
            // The command is a streaming landing task, but its first target
            // must be the nearest usable landing face for this departure. The
            // old route tail selected a distant strategic endpoint and could
            // send a local army past an immediately available island or shore.
            int target = geometry.Faces
                .Where(id => id >= 0 && id < board.Areas.Length)
                .OrderBy(id => geometry.FaceDepth[id])
                .ThenBy(id => board.Areas[id].StrategicValue)
                .FirstOrDefault(-1);
            if (!faces.Contains(target)) target = faces.OrderBy(id => travel[id]).ThenBy(id => id).First();
            double localPower = sources.Where(id => board.Areas[id].Owner == board.Country)
                .SelectMany(id => board.Areas[id].Units).Where(u => u.Hp > 0).Sum(TacticalUnitStrength.EvaluatePower);
            yield return new($"voyage/{district}", AiForceRole.Landing,
                anchor, target, sources, Math.Max(1, localPower), faces.Max(id => board.Areas[id].StrategicValue) + 1,
                board.Campaign?.Landing, travel, district, coast);
        }
        foreach (var mission in board.Campaign?.SeaControl?.Missions ?? [])
        {
            var scope = mission.Sea.Concat(mission.Home.Coasts).ToHashSet();
            yield return new(mission.Operation.PlanKey, AiForceRole.SeaControl, mission.Home.Anchor,
                mission.Operation.Target, scope, Math.Max(1, mission.Enemy * board.Policy.ForceTaskPowerRatio),
                board.Areas[mission.Operation.Target].StrategicValue + mission.Enemy + 1, mission.Operation);
        }
    }

    private bool Fits(Task task, Bundle bundle)
    {
        bool trace = Environment.GetEnvironmentVariable("WC2_AI_FORCE_TRACE") == "1"
            && bundle.Units.Any(u => u.Definition.name.Contains("heavytank", StringComparison.OrdinalIgnoreCase));
        bool Reject(string reason)
        {
            if (trace) Globals.Log($"FORCE FIT country={board.Country} unit={string.Join(',', bundle.Units.Select(u => u.Key))} area={bundle.Area} task={task.Key} role={task.Role} result=false reason={reason}");
            return false;
        }
        if (!task.Scope.Contains(bundle.Area)) return Reject("out-of-scope");
        if (task.Role == AiForceRole.Landing)
        {
            if (board.Areas[bundle.Area].Sea) return true;
            var departure = TacticalLandingAccess.Resolve(board, token).Departure;
            bool bypass = board.LandingRegion?.ClusterAt(bundle.Area)?.LaunchLand.Contains(bundle.Area) == true;
            if (!bypass && departure?.NearestEnemy(bundle.Area) <= board.Policy.LandingDepartureEnemyDistance) return Reject($"nearest-enemy={departure?.NearestEnemy(bundle.Area)}");
            if (task.DepartureCoast < 0) return Reject("no-departure-coast");
            int march = LocalDistance(task.DepartureCoast, bundle.Area), voyage = TaskDistance(task, bundle.Area);
            if (march >= TacticalLandingClusters.Far || voyage >= TacticalLandingClusters.Far) return Reject($"unreachable-march={march}/voyage={voyage}");
            if (!bypass && OwnFrontDistance(bundle.Area) < TacticalLandingClusters.Far)
            {
                int pace = Math.Max(1, bundle.Units.Min(TacticalUnitStrength.MaximumMovement));
                int landTurns = (OwnFrontDistance(bundle.Area) + pace - 1) / pace;
                int seaTurns = board.Areas[task.DepartureCoast].Neighbors.Where(id => board.Areas[id].Sea)
                    .Select(id => task.Travel?[id] ?? TacticalLandingClusters.Far)
                    .DefaultIfEmpty(TacticalLandingClusters.Far).Min();
                if (seaTurns >= TacticalLandingClusters.Far) return Reject($"unreachable-sea={seaTurns}");
                int landingTurns = (march + pace - 1) / pace + seaTurns + 1;
                if (landingTurns > Math.Max(1, landTurns) * board.Policy.ForceLandingTravelRatio)
                    return Reject($"travel-ratio={landingTurns}/{landTurns} pace={pace} sea={seaTurns} march={march}");
            }
            return true;
        }
        if (task.Role == AiForceRole.SeaControl) return bundle.Units.All(u => u.Definition.IsNavy());
        return !board.Areas[bundle.Area].Sea && bundle.Units.All(u => !u.Definition.IsNavy());
    }

    private bool CanRelease(AiForceCluster donor, Bundle bundle, Task task, List<AiForceCluster> all)
    {
        if (donor.Task == task.Key) return false; // Shared mission is not permission to remerge separated commands.
        if (donor.Role == AiForceRole.Garrison)
        {
            if (task.Role == AiForceRole.Defense) return true;
            double total = all.Where(c => c.Home == donor.Home).SelectMany(c => c.Units).Where(positions.ContainsKey)
                .Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
            double reserve = all.Where(c => c.Home == donor.Home && c.Role is AiForceRole.Garrison or AiForceRole.Defense)
                .SelectMany(c => c.Units).Except(bundle.Units.Select(u => u.Key)).Where(positions.ContainsKey)
                .Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
            // Nearby hostile pressure is represented by the existing defense
            // request. Do not duplicate its threat scan here.
            bool threatened = tasks.Values.Any(t => t.Role == AiForceRole.Defense && Home(t.Anchor) == donor.Home);
            // A safe rear guard only needs the configured reserve fraction. A
            // threatened home keeps a larger cadre, while a very strong guard
            // may still release surplus units after that cadre is covered.
            double reserveFraction = threatened
                ? Math.Max(board.Policy.ForceGarrisonPowerFraction, .35)
                : board.Policy.ForceGarrisonPowerFraction;
            return reserve >= total * reserveFraction;
        }
        if (!tasks.TryGetValue(donor.Task, out var old)) return true;
        // Delivery is complete for this stack, not for the whole streaming
        // voyage. Let the new land front take command while other waves sail.
        if (donor.Role == AiForceRole.Landing && task.Role is AiForceRole.Attack or AiForceRole.Defense
            && !board.Areas[bundle.Area].Sea && (!Fits(old, bundle) || !old.Scope.Contains(bundle.Area))) return true;
        if (board.Turn - donor.ChangedTurn < board.Policy.ForceCommitmentTurns) return false;
        double remaining = donor.Units.Except(bundle.Units.Select(u => u.Key)).Where(positions.ContainsKey)
            .Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
        // Splitting must leave the old task feasible and pay for lost cohesion.
        return remaining >= Required(donor) && task.Priority > Duties(donor).Sum(t => t.Priority) * board.Policy.ForceSplitCohesionWeight;
    }


    private double TransferCost(Bundle bundle, AiForceCluster[] donors, Task request)
        => TaskDistance(request, bundle.Area)
            + donors.Where(d => d.Role != AiForceRole.Garrison).Sum(d =>
                tasks.GetValueOrDefault(d.Task)?.Priority ?? 0) * board.Policy.ForceSplitCohesionWeight / Math.Max(1, request.Priority);

}
