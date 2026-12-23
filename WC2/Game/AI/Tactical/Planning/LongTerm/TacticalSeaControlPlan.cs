namespace WC2.AI;

/// <summary>Bounded regional naval commitments. Only genuine naval units enter
/// sea-power comparisons. Home safety is a separate land fact; passengers never
/// inflate a fleet and an assigned warship cannot be promised to another region.</summary>
internal sealed partial class TacticalSeaControlPlan
{
    private static long Identity(TacticalUnit unit) => unit.Key;
    internal sealed record Home(int Anchor, int[] Land, int[] Coasts, bool Quiet);
    internal sealed class Mission(AiOperation operation, Home home, HashSet<int> sea, TacticalArea[] enemies)
    {
        internal AiOperation Operation = operation;
        internal Home Home => home;
        internal HashSet<int> Sea => sea;
        internal TacticalArea[] Enemies => enemies;
        internal readonly List<(TacticalArea Area, TacticalUnit Unit)> Fleet = [];
        internal double Own, Committed, Enemy, Allied;
        internal bool Satisfied(double ratio) => Enemy <= 0 || Own + Allied >= Enemy * ratio;
    }

    private readonly TacticalSnapshot board;
    private readonly TacticalRules rules;
    private readonly AiOperation landing;
    private readonly List<Home> homes = [];
    private readonly List<Mission> all = [];
    private readonly Dictionary<long, Mission> assignments = new();
    private readonly Dictionary<long, int> assembly = new();
    private readonly Dictionary<long, int> shipHomes = new();
    private readonly Dictionary<string, int[]> seaFields = new();
    private readonly Dictionary<int, int> embarkApproaches = new();
    private readonly Dictionary<long, int> navalPositions;
    private bool frozen;
    private string signatureBody;
    private bool unsupportedWaveReady;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(long Unit, int Source, int Target), bool> staging = new();
    internal IReadOnlyList<Mission> Missions
    {
        get;
    }
    internal IReadOnlyDictionary<long, int> Assembly => assembly;
    internal AiOperation[] Operations
    {
        get;
    }
    internal bool Complete { get; private set; } = true;
    private bool HasVoyage => landing != null || board.LandingRegion?.Clusters?.Length > 0;
    private bool ServesVoyage(Mission mission) => mission.Operation.SeaControl.LandingTarget == landing?.Target
        || mission.Sea.Overlaps(embarkApproaches.Keys) || board.AdaptivePlanning
            && (board.LandingRegion?.Clusters ?? []).Any(c => c.Sea.Any(mission.Sea.Contains)
                || c.DepartureLand.Concat(c.LaunchLand).Any(mission.Home.Land.Contains));
    internal bool LandingReady => !HasVoyage || Complete && all.Where(ServesVoyage).All(m => m.Operation.Activity == AiPlanActivity.Suspended
            ? unsupportedWaveReady : m.Satisfied(board.Policy.SeaControlLandingRatio));
    internal string Signature => $"{Complete}/{LandingReady}:" + (signatureBody ?? DescribeSignatureBody());
    private string DescribeSignatureBody() => string.Join(';', all.Select(m =>
        $"{m.Operation.PlanKey}/{m.Operation.Activity}:{m.Own:R}/{m.Allied:R}/{m.Enemy:R}:" + string.Join(',', m.Sea.Order())))
        + ":ships=" + string.Join(',', assignments.OrderBy(p => p.Key).Select(p => $"{p.Key}/{p.Value.Operation.PlanKey}"))
        + ":assembly=" + string.Join(',', assembly.OrderBy(p => p.Key).Select(p => $"{p.Key}/{p.Value}"));

    internal TacticalSeaControlPlan(TacticalSnapshot board, AiOperation landing, CancellationToken token, int capacity)
    {
        this.board = board;
        this.landing = landing;
        rules = new(board, token, board.Policy.SeaControlPlanningNodes);
        BuildHomes();
        var candidates = new List<Mission>();
        foreach (var home in homes)
        {
            var sea = SeaNeighborhood(home.Coasts.SelectMany(id => board.Areas[id].Neighbors).Where(Sea), board.Policy.SeaControlCoastalRadius - 1);
            // Each coastal sea cell belongs to its closest domestic land region.
            // Neighboring coasts must not count the same enemy fleet twice.
            sea.RemoveWhere(id => homes.Where(h => h != home).Any(h =>
                SeaDistance(h.Coasts.SelectMany(c => board.Areas[c].Neighbors).Where(Sea), id)
                    < SeaDistance(home.Coasts.SelectMany(c => board.Areas[c].Neighbors).Where(Sea), id)
                || h.Anchor < home.Anchor && SeaDistance(h.Coasts.SelectMany(c => board.Areas[c].Neighbors).Where(Sea), id)
                    == SeaDistance(home.Coasts.SelectMany(c => board.Areas[c].Neighbors).Where(Sea), id)));
            var enemies = Enemies(sea);
            if (enemies.Length == 0)
                continue;
            int target = enemies.OrderBy(a => Distance(home.Anchor, a.Id)).ThenBy(a => a.Id).First().Id;
            var mode = LandThreat(home) ? AiSeaControlMode.CriticalCoastDefense : AiSeaControlMode.Nearshore;
            candidates.Add(Create(home, target, home.Anchor, mode, sea, [], -1, enemies));
        }
        foreach (var approach in LandingRoutes())
        {
            int[] route = approach.Route;
            int landingTarget = approach.Target;
            if (route.Length > 0)
            {
                foreach (int id in route)
                    embarkApproaches[id] = 0;
                var home = homes.FirstOrDefault(h => h.Quiet && h.Coasts.Any(id => board.Areas[id].Neighbors.Contains(route[0])))
                    ?? (board.AdaptivePlanning ? homes.OrderBy(h => SeaDistance(h.Coasts.SelectMany(id => board.Areas[id].Neighbors).Where(Sea), route[0]))
                        .ThenBy(h => h.Anchor).FirstOrDefault() : null);
                if (home != null)
                {
                    var covered = candidates.SelectMany(m => m.Sea).ToHashSet();
                    for (int offset = 0; offset < route.Length; offset += board.Policy.SeaControlBatchSpan)
                    {
                        var segment = route.Skip(offset).Take(board.Policy.SeaControlBatchSpan).ToArray();
                        var scope = SeaNeighborhood(segment, 1);
                        if (offset + board.Policy.SeaControlBatchSpan >= route.Length)
                            scope.UnionWith(SeaNeighborhood(board.Areas[landingTarget].Neighbors.Where(Sea), board.Policy.SeaControlLandingRadius - 1));
                        scope.ExceptWith(covered);
                        covered.UnionWith(scope);
                        var enemies = Enemies(scope);
                        if (enemies.Length > 0)
                            candidates.Add(Create(home, segment[^1], segment[0], AiSeaControlMode.Oceanic, scope, route,
                                landingTarget, enemies));
                    }
                    // Existing nearshore work on this route is also a landing
                    // prerequisite, rather than a second count of the same navy.
                    foreach (var task in candidates.Where(m => m.Operation.SeaControl.Mode != AiSeaControlMode.Oceanic
                        && m.Sea.Overlaps(route)))
                        task.Operation = task.Operation with
                        {
                            SeaControl = task.Operation.SeaControl with
                            {
                                LandingTarget = landingTarget
                            }
                        };
                }
            }
        }
        var ships = board.Areas.Where(a => Sea(a.Id) && a.Owner == board.Country && !a.Busy)
            .SelectMany(a => a.Units.Where(Navy).Select(u => (Area: a, Unit: u))).ToArray();
        navalPositions = board.Areas.Where(a => a.Owner == board.Country && a.Sea)
            .SelectMany(a => a.Units.Where(Navy).Select(u => (Key: u.Key, a.Id))).ToDictionary(p => p.Key, p => p.Id);
        foreach (var (area, unit) in ships)
        {
            var nearest = homes.Select(h => (Home: h, Distance: SeaDistance(h.Coasts.SelectMany(id => board.Areas[id].Neighbors).Where(Sea), area.Id)))
                .OrderBy(p => p.Distance).ThenBy(p => p.Home.Anchor).FirstOrDefault();
            if (nearest.Home != null && nearest.Distance < int.MaxValue)
                shipHomes[unit.Key] = nearest.Home.Anchor;
        }
        all.AddRange(candidates.OrderBy(m => m.Operation.SeaControl.Mode == AiSeaControlMode.CriticalCoastDefense ? 0
                : m.Operation.SeaControl.Mode == AiSeaControlMode.Nearshore ? 1 : 2)
            .ThenBy(m => Array.IndexOf(m.Operation.SeaControl.ApproachRoute, m.Operation.Target))
            .ThenBy(m => m.Operation.Origin).ThenBy(m => m.Operation.Target));
        int limit = Math.Min(capacity, board.Policy.SeaControlMaxPlans);
        var selected = new List<Mission>();
        int unresolved = 0;
        var borrowed = new Dictionary<int, double>();
        foreach (var mission in all)
        {
            var friendlyNavalTargets = board.Areas.Where(a => rules.Friendly(a) && a.Units.Any(Navy))
                .OrderBy(a => mission.Sea.Contains(a.Id) ? 0 : 1).ThenBy(a => a.Id).Take(4).ToArray();
            mission.Enemy = mission.Enemies.Sum(a => a.Units.Where(Navy).Sum(u => friendlyNavalTargets.Length == 0
                ? TacticalUnitStrength.EvaluatePower(u) : Power(a, u, friendlyNavalTargets)));
            mission.Allied = board.Areas.Where(a => mission.Sea.Contains(a.Id) && rules.Friendly(a) && a.Owner != board.Country)
                .Sum(a => a.Units.Where(Navy).Sum(u => Power(a, u, mission.Enemies))
                    * TacticalCoalition.WeightAgainst(board, a, mission.Enemies.Select(e => e.Id)));
            // An escort that cannot be reassigned still supplies real sea power
            // where it currently stands. Only the transported army is excluded.
            foreach (var guard in ships.Where(p => mission.Sea.Contains(p.Area.Id)
                && p.Area.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy())))
            {
                double power = Power(guard.Area, guard.Unit, mission.Enemies);
                mission.Own += power;
                mission.Committed += power;
            }
            bool financeHold = (landing?.Activity == AiPlanActivity.Suspended || board.AdaptivePlanning && HasVoyage)
                && board.MaritimeFunding?.LandUrgent == true
                && !board.MaritimeFunding.CanPrepare(board, 0, 0, landing?.Target ?? -1)
                && mission.Operation.SeaControl.Mode == AiSeaControlMode.Oceanic;
            bool canReinforce = unresolved < limit;
            var possible = ships.Where(p => !financeHold && !assignments.ContainsKey(Identity(p.Unit))
                    && !p.Area.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()))
                .Select(p => (p.Area, p.Unit, Distance: MissionDistance(mission, p.Area.Id)))
                .Where(p => mission.Sea.Contains(p.Area.Id) || canReinforce
                    && (p.Distance <= board.Policy.SeaControlReinforcementRadius
                        || mission.Operation.SeaControl.Mode == AiSeaControlMode.Oceanic
                            && shipHomes.GetValueOrDefault(Identity(p.Unit), -1) == mission.Home.Anchor))
                .OrderBy(p => p.Distance).ThenByDescending(p => Power(p.Area, p.Unit, mission.Enemies)).ThenBy(p => p.Unit.Key).ToArray();
            foreach (var candidate in possible)
            {
                if (!rules.TryWork())
                    break;
                if (mission.Committed + mission.Allied >= mission.Enemy * board.Policy.SeaControlStrengthRatio)
                    break;
                int donor = shipHomes.GetValueOrDefault(Identity(candidate.Unit), mission.Home.Anchor);
                double power = Power(candidate.Area, candidate.Unit, mission.Enemies);
                if (power <= 0)
                    continue;
                if (donor != mission.Home.Anchor)
                {
                    var donorHome = homes.First(h => h.Anchor == donor);
                    double total = ships.Where(p => shipHomes.GetValueOrDefault(Identity(p.Unit), -1) == donor)
                        .Sum(p => TacticalUnitStrength.EvaluatePower(p.Unit));
                    if (!donorHome.Quiet || all.Any(m => m.Home.Anchor == donor && m.Enemies.Length > 0)
                        || borrowed.GetValueOrDefault(donor) + TacticalUnitStrength.EvaluatePower(candidate.Unit)
                            > total * board.Policy.SeaControlBorrowShare)
                        continue;
                    borrowed[donor] = borrowed.GetValueOrDefault(donor) + TacticalUnitStrength.EvaluatePower(candidate.Unit);
                }
                assignments[Identity(candidate.Unit)] = mission;
                mission.Fleet.Add((candidate.Area, candidate.Unit));
                mission.Committed += power;
                if (mission.Sea.Contains(candidate.Area.Id))
                    mission.Own += power;
            }
            mission.Operation = mission.Operation with
            {
                SeaControl = mission.Operation.SeaControl with
                {
                    OwnPower = mission.Own + mission.Allied,
                    EnemyPower = mission.Enemy
                }
            };
            bool suspend = financeHold || !mission.Satisfied(board.Policy.SeaControlStrengthRatio) && !CanUndertake(mission);
            mission.Operation = AiLongTermLifecycle.SetActivity(mission.Operation,
                suspend ? AiPlanActivity.Suspended : AiPlanActivity.Active, board.Turn,
                financeHold ? "land defence funding takes precedence over an offensive oceanic operation"
                    : "no available regional fleet or own/capturable naval production site");
            // Established superiority still reserves its guarding ships, but
            // must not consume every active slot and starve later route batches.
            if (mission.Satisfied(board.Policy.SeaControlStrengthRatio))
                selected.Add(mission);
            else if (canReinforce)
            {
                selected.Add(mission);
                unresolved++;
            }
        }
        Complete &= !rules.Exhausted;
        unsupportedWaveReady = PrepareUnsupportedWave();
        Missions = selected;
        Operations = selected.Where(m => !m.Satisfied(board.Policy.SeaControlStrengthRatio)).Select(m => m.Operation).ToArray();
        if (LandingReady)
            PlanAssembly(ships);
        // Finish every shared geographic query before parallel sector workers
        // can read the campaign signature. Later lookups are read-only.
        foreach (var mission in selected)
        {
            SeaDistance(mission.Sea, mission.Operation.Target);
            if (mission.Operation.SeaControl.ApproachRoute.Length > 0)
                SeaDistance([mission.Operation.SeaControl.ApproachRoute[0]], mission.Operation.Target);
        }
        foreach (int meeting in assembly.Values.Distinct())
            SeaDistance([meeting], meeting);
        Complete &= !rules.Exhausted;
        frozen = true;
        signatureBody = DescribeSignatureBody();
    }

    private bool Sea(int id) => board.Areas[id] is { Enabled: true, Sea: true, Spectator: false };

    private bool CanUndertake(Mission mission)
    {
        if (mission.Fleet.Count > 0)
            return true;
        if (board.Areas.Any(a => a.Owner == board.Country && mission.Sea.Contains(a.Id) && a.Units.Any(Navy)))
            return true;
        if (TacticalSeaControlPlanner.Drafts(board).Any(c => HomePort(mission, c.Area)
            || MissionDistance(mission, c.Area) <= board.Policy.SeaControlReinforcementRadius))
            return true;
        if (!mission.Home.Quiet)
            return false;
        return (board.Expeditions?.Ports ?? new()).Where(p => board.Areas[p.Key].Owner < 0
                || board.Areas[p.Key].Alliance != board.Alliance)
            .Any(p => p.Value.Choices.Any(c => c.Recruit != null && Navy(c.Recruit))
                && mission.Sea.Contains(p.Key) && mission.Home.Coasts.Any(id => board.Areas[id].Neighbors.Contains(p.Key)
                    && board.Areas[id].Units.Any(u => !u.Definition.IsNavy() && u.Hp > 0
                        && ((u.Cards & (1 << (int)CARRIER)) != 0 || (board.TransportCards ?? []).Any(c => c.UnitKey == u.Key)))));
    }

    private bool PrepareUnsupportedWave()
    {
        var blocked = all.Where(m => m.Operation.Activity == AiPlanActivity.Suspended && ServesVoyage(m)).ToArray();
        if (!HasVoyage || blocked.Length == 0)
            return false;
        int target = landing?.Target ?? blocked[0].Operation.SeaControl.LandingTarget;
        if (target < 0) return false;
        int entry = embarkApproaches.Keys.FirstOrDefault(-1);
        if (entry < 0 || !blocked[0].Home.Quiet)
            return false;
        var gathered = blocked[0].Home.Coasts.Where(id => board.Areas[id].Neighbors.Contains(entry))
            .Concat(board.Areas.Where(a => a.Owner == board.Country && a.Sea && embarkApproaches.ContainsKey(a.Id)).Select(a => a.Id))
            .Distinct().SelectMany(id => board.Areas[id].Units.Select(u => (Area: id, Unit: u)))
            .Where(p => p.Unit.Hp > 0 && !p.Unit.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(p.Unit)
                && (board.Areas[p.Area].Sea || p.Unit.Active && p.Unit.Movement > 0)
                && !(board.GarrisonReserved ?? []).Contains(p.Unit.Key)).ToArray();
        var troops = gathered.Select(p => p.Unit).ToArray();
        if (troops.Length < board.Policy.UnsupportedLandingMinimumUnits)
            return false;
        long money = 0, industry = 0;
        foreach (var member in gathered.Where(p => !board.Areas[p.Area].Sea && (p.Unit.Cards & (1 << (int)CARRIER)) == 0))
        {
            var card = (board.TransportCards ?? []).Concat(board.Cards).FirstOrDefault(c => c.UnitKey == member.Unit.Key && c.Buff == (int)CARRIER);
            if (card == null)
                return false;
            money += card.Money;
            industry += card.Industry;
        }
        var seed = board.LandingCosts?.Where(c => c.Area == target).OrderBy(c => c.Money + c.Industry * 2d).FirstOrDefault();
        if (board.Money < money + (long)(seed?.Money ?? 0) + (board.MaritimeFunding?.Money ?? 0)
            || board.Industry < industry + (long)(seed?.Industry ?? 0) + (board.MaritimeFunding?.Industry ?? 0))
            return false;
        double damage = blocked.SelectMany(m => m.Enemies).DistinctBy(a => a.Id)
            .SelectMany(a => a.Units.Where(Navy)).Sum(u => TacticalUnitStrength.Evaluate(u).Output);
        double shore = board.Areas[target].Units.Sum(u => TacticalUnitStrength.EvaluatePower(u));
        return troops.Sum(u => (double)u.Hp) >= (damage + shore) * board.Policy.UnsupportedLandingStrengthRatio;
    }

    /// <summary>Read-only memoized staging check. No fleet superiority is claimed:
    /// passengers may use a route prefix when actual next-turn attacks stay
    /// within their voyage loss tolerance. Moving ashore remains independent.</summary>
    internal bool CanStage(TacticalUnit unit, int source, int destination) => staging.GetOrAdd((unit.Key, source, destination), _ =>
    {
        if (!HasVoyage || !embarkApproaches.ContainsKey(destination) || !board.Areas[destination].Sea)
            return false;
        var areas = (TacticalArea[])board.Areas.Clone();
        areas[source] = areas[source] with
        {
            Units = areas[source].Units.Where(u => u.Key != unit.Key).ToArray()
        };
        var arriving = unit with
        {
            Cards = unit.Cards | (1 << (int)CARRIER)
        };
        areas[destination] = areas[destination] with
        {
            Owner = board.Country,
            Alliance = board.Alliance,
            Units = areas[destination].Units.Where(u => u.Key != unit.Key).Append(arriving).ToArray()
        };
        var query = new TacticalRules(board with
        {
            Areas = areas
        }, rules.Cancellation, board.Policy.SeaControlPlanningNodes);
        var risk = TacticalOccupation.Assess(query, areas[destination], areas[destination], arriving);
        return risk.Complete && risk.Damage <= unit.Hp * board.Policy.UnsupportedVoyageLossTolerance;
    });
    internal static bool Navy(TacticalUnit unit) => unit.Hp > 0 && unit.Definition.IsNavy();
    private double Distance(int from, int to) => Math.Pow(board.Areas[from].X - board.Areas[to].X, 2) + Math.Pow(board.Areas[from].Y - board.Areas[to].Y, 2);
    private TacticalArea[] Enemies(HashSet<int> sea) => sea.Select(id => board.Areas[id])
        .Where(a => rules.Hostile(a) && a.Units.Any(Navy)).ToArray();

    private Mission Create(Home home, int target, int region, AiSeaControlMode mode, HashSet<int> sea, int[] route,
        int landingTarget, TacticalArea[] enemies)
    {
        var payload = new AiSeaControlObjective(region, mode, home.Land, sea.Order().ToArray(), route, landingTarget);
        var operation = new AiOperation(AiOperationKind.SeaControl, home.Anchor, target, board.Turn, board.Turn, 0,
            (int)Math.Min(int.MaxValue, enemies.Sum(a => a.Units.Where(Navy).Sum(u => (double)u.Hp))),
            ThreatArea: enemies[0].Id, SeaControl: payload);
        var prior = board.CampaignState?.Operations.FirstOrDefault(o => o.Kind == AiOperationKind.SeaControl
            && o.Origin == home.Anchor && o.SeaControl.Region == region && o.SeaControl.Mode == mode
            && (mode != AiSeaControlMode.Oceanic || o.SeaControl.LandingTarget == landingTarget));
        if (prior != null)
            operation = operation with
            {
                StartedTurn = prior.StartedTurn,
                Activity = prior.Activity,
                SuspensionReason = prior.SuspensionReason,
                SuspendedSinceTurn = prior.SuspendedSinceTurn,
                SuspendedTurns = prior.SuspendedTurns,
                LastProgressTurn = operation.TargetHp < prior.TargetHp ? board.Turn : prior.LastProgressTurn
            };
        return new(operation, home, sea, enemies);
    }

    private void BuildHomes()
    {
        var visited = new HashSet<int>();
        foreach (var start in board.Areas.Where(a => a.Enabled && !a.Sea && !a.Spectator && a.Owner == board.Country))
        {
            if (!visited.Add(start.Id))
                continue;
            var seen = new HashSet<int> { start.Id };
            var pending = new Queue<int>();
            pending.Enqueue(start.Id);
            var members = new List<int>();
            bool quiet = true;
            while (pending.TryDequeue(out int id))
            {
                if (!rules.TryWork())
                {
                    Complete = false;
                    return;
                }
                var area = board.Areas[id];
                if (area.Owner == board.Country)
                {
                    members.Add(id);
                    visited.Add(id);
                }
                foreach (int next in area.Neighbors)
                {
                    var neighbor = board.Areas[next];
                    if (!neighbor.Enabled || neighbor.Sea || neighbor.Spectator)
                        continue;
                    if (rules.Hostile(neighbor))
                    {
                        quiet = false;
                        continue;
                    }
                    if ((neighbor.Owner == board.Country || neighbor.Owner < 0) && seen.Add(next))
                        pending.Enqueue(next);
                }
            }
            int[] coast = members.Where(id => board.Areas[id].Neighbors.Any(Sea)).ToArray();
            if (coast.Length == 0)
                continue;
            int anchor = members.OrderByDescending(id => board.Areas[id].StrategicValue).ThenBy(id => id).First();
            homes.Add(new(anchor, members.Order().ToArray(), coast, quiet));
        }
    }

    private bool LandThreat(Home home)
    {
        if (home.Quiet)
            return false;
        var neighborhood = new HashSet<int>(home.Coasts);
        var frontier = neighborhood.ToHashSet();
        for (int ring = 0; ring < 3; ring++)
        {
            frontier = frontier.SelectMany(id => board.Areas[id].Neighbors).Where(id => board.Areas[id].Enabled
                && !board.Areas[id].Sea && !board.Areas[id].Spectator && !neighborhood.Contains(id)).ToHashSet();
            neighborhood.UnionWith(frontier);
        }
        double enemy = neighborhood.Select(id => board.Areas[id]).Where(rules.Hostile)
            .Sum(a => a.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy()).Sum(TacticalUnitStrength.EvaluatePower));
        double own = neighborhood.Select(id => board.Areas[id]).Where(rules.Friendly)
            .Sum(a => a.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy()).Sum(TacticalUnitStrength.EvaluatePower)
                * TacticalCoalition.Weight(board, a));
        return enemy > Math.Max(1, own) * board.Policy.SeaControlLandDefenseRatio;
    }

    internal HashSet<int> SeaNeighborhood(IEnumerable<int> starts, int radius)
    {
        var seen = starts.Where(Sea).ToHashSet();
        var pending = new Queue<(int Id, int Depth)>(seen.Order().Select(id => (id, 0)));
        while (pending.TryDequeue(out var node))
        {
            if (!rules.TryWork())
            {
                Complete = false;
                break;
            }
            if (node.Depth >= radius)
                continue;
            foreach (int next in board.Areas[node.Id].Neighbors)
                if (Sea(next) && seen.Add(next))
                    pending.Enqueue((next, node.Depth + 1));
        }
        return seen;
    }

    private int[] Approach()
    {
        var starts = homes.Where(h => h.Quiet).SelectMany(h => h.Coasts).SelectMany(id => board.Areas[id].Neighbors)
            .Where(Sea).Distinct().OrderByDescending(id => board.Areas[id].Owner == board.Country && board.Areas[id].Units.Any(Navy))
            .ThenBy(id => id).ToArray();
        var previous = Enumerable.Repeat(-2, board.Areas.Length).ToArray();
        var pending = new Queue<int>();
        foreach (int id in starts)
        {
            previous[id] = -1;
            pending.Enqueue(id);
        }
        while (pending.TryDequeue(out int id))
        {
            if (!rules.TryWork())
            {
                Complete = false;
                return [];
            }
            if (board.Areas[id].Neighbors.Contains(landing.Target))
            {
                var path = new List<int>();
                for (int node = id; node >= 0; node = previous[node])
                    path.Add(node);
                path.Reverse();
                return path.ToArray();
            }
            foreach (int next in board.Areas[id].Neighbors.Order())
                if (Sea(next) && previous[next] == -2)
                {
                    previous[next] = id;
                    pending.Enqueue(next);
                }
        }
        return [];
    }

    private IEnumerable<(int[] Route, int Target)> LandingRoutes()
    {
        if (landing != null) { yield return (Approach(), landing.Target); yield break; }
        if (!board.AdaptivePlanning) yield break;
        var seen = new HashSet<string>();
        foreach (var cluster in board.LandingRegion?.Clusters ?? [])
        {
            var starts = cluster.Sea.Where(id => board.Areas[id].Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()))
                .OrderBy(id => cluster.FaceDepth[id]).ThenBy(id => id).ToArray();
            if (starts.Length == 0 && cluster.DepartureLand.Length > 0)
                starts = cluster.Sea.Where(id => cluster.DepartureLand.Any(n => board.Areas[n].Neighbors.Contains(id)))
                    .OrderBy(id => cluster.FaceDepth[id]).ThenBy(id => id).Take(1).ToArray();
            foreach (int start in starts)
            {
                if (!rules.TryWork()) yield break;
                int[] path = cluster.Route(start).ToArray();
                if (path.Length < 2 || board.Areas[path[^1]].Sea || !seen.Add(string.Join(',', path))) continue;
                yield return (path.Take(path.Length - 1).ToArray(), path[^1]);
            }
        }
    }

    internal int MissionDistance(Mission mission, int source)
    {
        if (mission.Sea.Contains(source))
            return 0;
        int[] route = mission.Operation.SeaControl.ApproachRoute;
        if (route.Length > 0)
        {
            int first = Array.FindIndex(route, mission.Sea.Contains);
            int index = Array.IndexOf(route, source);
            if (first >= 0 && index >= 0)
                return Math.Abs(first - index);
            int toStart = SeaDistance([route[0]], source);
            if (first >= 0 && toStart < int.MaxValue)
                return toStart + first;
        }
        return SeaDistance(mission.Sea, source);
    }

    // Directional distance along the committed approach route. MissionDistance
    // intentionally treats the whole controlled sea region as equivalent for
    // strength accounting; convoy rendezvous needs the ordered route instead,
    // otherwise an assigned escort may move sideways/backward for one turn.
    internal int ApproachProgress(Mission mission, int source)
    {
        var route = mission.Operation.SeaControl.ApproachRoute ?? [];
        int index = Array.IndexOf(route, source);
        if (index >= 0) return index;
        return route.Length == 0 ? MissionDistance(mission, source) : route.Length + MissionDistance(mission, source);
    }

    internal bool HomePort(Mission mission, int port) => mission.Home.Coasts.Any(id => board.Areas[id].Neighbors.Contains(port));
    private int SeaDistance(IEnumerable<int> starts, int source)
    {
        // Topological distance is strategic arrival time, not permission to
        // enter occupied cells. Short-term orders recheck real navy capacity.
        var seeds = starts.Distinct().Where(Sea).Order().ToArray();
        string key = string.Join(',', seeds);
        if (seaFields.TryGetValue(key, out var saved))
            return saved[source];
        if (frozen)
            return int.MaxValue;
        var field = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
        var pending = new Queue<(int Id, int Depth)>();
        var seen = new HashSet<int>();
        foreach (int id in seeds)
            if (seen.Add(id))
                pending.Enqueue((id, 0));
        while (pending.TryDequeue(out var node))
        {
            if (!rules.TryWork())
            {
                Complete = false;
                return int.MaxValue;
            }
            field[node.Id] = node.Depth;
            if (node.Depth >= board.Policy.SeaControlReinforcementRadius)
                continue;
            foreach (int next in board.Areas[node.Id].Neighbors)
                if (Sea(next) && seen.Add(next))
                    pending.Enqueue((next, node.Depth + 1));
        }
        seaFields[key] = field;
        return field[source];
    }

    internal double Power(TacticalArea source, TacticalUnit unit, TacticalArea[] enemies)
    {
        if (!Navy(unit))
            return 0;
        if (enemies.Length == 0)
            return TacticalUnitStrength.EvaluatePower(unit);
        double best = 0;
        foreach (var target in enemies)
            foreach (var defender in target.Units.Where(Navy).Take(4))
            {
                if (!rules.TryWork())
                {
                    Complete = false;
                    return 0;
                }
                best = Math.Max(best, rules.Forecast(source, target, unit, defender).Damage);
            }
        return TacticalUnitStrength.EffectiveThreatPower(unit, best);
    }

    private void PlanAssembly((TacticalArea Area, TacticalUnit Unit)[] ships)
    {
        if (!HasVoyage)
            return;
        foreach (var home in homes.Where(h => h.Quiet))
        {
            var coast = home.Coasts.Where(id => board.Areas[id].Units.Any(u => !u.Definition.IsNavy() && u.Hp > 0))
                .OrderByDescending(id => board.Areas[id].Units.Length).ThenBy(id => id).FirstOrDefault(-1);
            if (coast < 0 || board.Areas[coast].Neighbors.Any(id => Sea(id) && board.Areas[id].Owner == board.Country
                && board.Areas[id].Units.Any(Navy)))
                continue;
            var choices = ships.Where(p => !assignments.ContainsKey(Identity(p.Unit)) && !assembly.ContainsKey(Identity(p.Unit))
                && !p.Area.Units.Any(u => !u.Definition.IsNavy()))
                .Select(p => (p.Unit, Destination: board.Areas[coast].Neighbors.Where(Sea).OrderBy(id => id).FirstOrDefault(-1),
                    Distance: SeaDistance(board.Areas[coast].Neighbors.Where(Sea), p.Area.Id)))
                .Where(p => p.Destination >= 0 && p.Distance <= board.Policy.SeaControlAssemblyRadius)
                .OrderBy(p => p.Distance).ThenByDescending(p => TacticalUnitStrength.EvaluatePower(p.Unit)).ThenBy(p => p.Unit.Key).FirstOrDefault();
            if (choices.Unit != null)
                assembly[Identity(choices.Unit)] = choices.Destination;
        }
    }

    internal bool UrgentEscortAvailable(long key) => navalPositions.TryGetValue(key, out int source)
        && !board.Areas[source].Units.Any(u => TacticalCoverGuard.NeedsScreen(u, board.Policy))
        && board.Areas[source].Neighbors.Any(id => board.Areas[id].Owner == board.Country && board.Areas[id].Sea
            && board.Areas[id].Units.Any(u => TacticalCoverGuard.NeedsScreen(u, board.Policy)));
    internal bool Reserved(long key) => (assignments.ContainsKey(key) || assembly.ContainsKey(key)) && !UrgentEscortAvailable(key);
    internal bool IsQuietLand(int id) => homes.Any(h => h.Quiet && h.Land.Contains(id));
    internal bool Matches(TacticalSnapshot current) => ReferenceEquals(board.Areas, current.Areas) && board.Country == current.Country
        && board.Policy == current.Policy && board.Turn == current.Turn;
    internal static TacticalSeaControlPlan Resolve(TacticalSnapshot board, CancellationToken token)
    {
        var saved = board.Campaign?.SeaControl;
        if (saved == null || saved.Matches(board))
            return saved;
        return new(board, board.Campaign.Landing, token, board.Policy.SeaControlMaxPlans);
    }
}
