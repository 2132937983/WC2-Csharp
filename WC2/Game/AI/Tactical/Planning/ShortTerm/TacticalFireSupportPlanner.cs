namespace WC2.AI;

/// <summary>Role detection uses capabilities, never army names. A carrier's
/// country-defined strike radius and a rocket's minimum range both qualify.</summary>
internal static class TacticalAmphibiousRoles
{
    internal static bool PreferStandoff(TacticalUnit unit) => unit.Definition.combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE
        || unit.Definition.combat.attack.range.minRange > 0;
    internal static bool FireSupport(TacticalUnit unit)
    {
        var attack = unit.Definition.combat.attack;
        return attack.mode == COMBAT_ATTACK_AIRSTRIKE || attack.range.minRange > 0
            || attack.range.maxRange > 1000;
    }
}

/// <summary>Find legal standoff firing cells near the landing task, rank exposure
/// and travel together, and issue real reposition orders. A sea move consumes
/// this turn's AP: it never appends an impossible same-turn shot.</summary>
internal sealed class TacticalFireSupportPlanner
{
    private const double Far = double.PositiveInfinity;
    private sealed record Task(int Source, int Target, int Position, double[] Travel, HashSet<int> Origins);
    private readonly TacticalRules rules;
    private readonly TacticalSnapshot board;
    private readonly double[] pressure;
    private readonly Dictionary<long, Task> tasks = new();
    private readonly List<TacticalProposal> proposals = new();
    private readonly Dictionary<(long Unit, int Port), bool> portFire = new();
    internal IReadOnlyList<TacticalProposal> Proposals => proposals;

    internal TacticalFireSupportPlanner(TacticalRules rules, double[] pressure)
    {
        this.rules = rules; board = rules.Snapshot; this.pressure = pressure;
        if (!board.PersistentPlanning) return;
        var incoming = TacticalTopologyIndex.Resolve(board).Incoming;
        var exposureRules = new TacticalRules(board with { Policy = board.Policy with { OccupationThreatMode = 1 } },
            rules.Cancellation, board.Policy.SeaControlPlanningNodes);
        var exposure = new Dictionary<(long Key, int Position), OccupationRisk>();
        foreach (var source in board.Areas.Where(a => a.Enabled && a.Sea && !a.Busy && !a.Spectator && a.Owner == board.Country))
        foreach (var unit in source.Units.Where(u => u.Hp > 0 && TacticalAmphibiousRoles.FireSupport(u)
            && board.Campaign?.SeaControl?.Reserved(u.Key) != true))
        {
            if (!rules.TryWork()) return;
            var formation = board.LandingRegion?.ClusterAt(source.Id);
            int assaultDepth = formation?.Sea.Where(n => board.Areas[n].Units.Any(u => u.Hp > 0
                    && !u.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(u)))
                .Select(n => formation.FaceDepth[n]).DefaultIfEmpty(0).Min() ?? 0;
            var objectives = (board.Campaign?.Footholds.Select(o => o.Target) ?? [])
                .Concat(board.Campaign?.Landing?.Activity != AiPlanActivity.Suspended && board.Campaign?.FireSupportTarget is >= 0
                    ? [board.Campaign.FireSupportTarget] : [])
                .Concat(board.Campaign?.Bridgeheads.SelectMany(o => o.ExpansionRing ?? []) ?? []).ToHashSet();
            if (board.MaritimeFunding?.LandUrgent == true)
                objectives.UnionWith(board.Campaign?.SeaControl?.Missions.Where(m => m.Operation.SeaControl.Mode != AiSeaControlMode.Oceanic)
                    .SelectMany(m => m.Enemies.Select(a => a.Id)) ?? []);
            if (board.LandingRegion?.ClusterAt(source.Id) is { } cluster)
                objectives.UnionWith(cluster.Faces);
            var targets = objectives.Count > 0
                ? board.Areas.Where(a => objectives.Any(id => a.Id == id || board.Areas[id].Neighbors.Contains(a.Id)))
                : board.Areas.Where(a => a.Neighbors.Any(n => board.Areas[n].Sea))
                    .OrderBy(a => Math.Pow(a.X - source.X, 2) + Math.Pow(a.Y - source.Y, 2)).Take(8);
            foreach (var target in targets.Where(a => rules.Hostile(a) && a.Units.Length > 0)
                .OrderBy(a => a.Id == board.Campaign?.FireSupportTarget ? 0 : 1).ThenBy(a => a.Id))
            {
                var origins = rules.FiringOrigins(target.Id, unit).Where(id => board.Areas[id].Sea
                    && !board.Areas[id].Spectator && (id == source.Id || rules.CanEnter(board.Areas[id], unit, board.Country, board.Alliance)))
                    .ToHashSet();
                if (rules.Exhausted) return;
                if (origins.Count == 0) continue;
                var cost = Enumerable.Repeat(Far, board.Areas.Length).ToArray();
                var slots = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
                var queue = new PriorityQueue<int, double>();
                foreach (int id in origins.Order())
                {
                    bool cover = board.Areas[id].Owner == board.Country && board.Areas[id].Units.Any(u => u.Key != unit.Key
                        && u.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(u));
                    double positionCost = TacticalPreferences.FireSupportPositionCost(pressure[id], Math.Max(1, unit.Hp), id == source.Id, cover);
                    if (pressure[id] > 0 && !exposureRules.Exhausted)
                    {
                        if (!exposure.TryGetValue((unit.Key, id), out var risk))
                            exposure[(unit.Key, id)] = risk = TacticalOccupation.Assess(exposureRules, source, board.Areas[id], unit);
                        if (risk.Complete)
                        {
                            positionCost += risk.Damage / Math.Max(1, unit.Hp) * 40;
                            if (unit.Hp - risk.Damage <= unit.MaxHp * .1) positionCost += 80;
                        }
                    }
                    // A firing station should leave capacity for incoming
                    // assault troops, particularly at the front of a landing.
                    positionCost += board.Areas[id].Units.Count(u => u.Key != unit.Key) * 3;
                    if (formation != null
                        && formation.FaceDepth[id] < TacticalLandingClusters.Far)
                    {
                        positionCost += Math.Max(0, assaultDepth - formation.FaceDepth[id])
                            * Math.Clamp(120d / Math.Max(1, unit.Hp), .25, 3) * 4;
                    }
                    cost[id] = positionCost;
                    slots[id] = id; queue.Enqueue(id, cost[id]);
                }
                int visited = 0;
                while (queue.TryDequeue(out int id, out double priority))
                {
                    if (++visited > board.Policy.SearchNodes || !rules.TryWork()) return;
                    if (priority != cost[id]) continue;
                    foreach (int previous in incoming[id])
                    {
                        var area = rules.ReadArea(previous);
                        if (!area.Enabled || !area.Sea || area.Busy || area.Spectator
                            || previous != source.Id && !rules.CanEnter(area, unit, board.Country, board.Alliance)) continue;
                        double next = priority + 8;
                        if (next >= cost[previous]) continue;
                        cost[previous] = next; slots[previous] = slots[id]; queue.Enqueue(previous, next);
                    }
                }
                int position = slots[source.Id];
                if (position < 0) continue;
                // Validate actual useful fire, including radar/payload effects,
                // before assigning the role or holding this unit offshore.
                if (rules.Forecast(board.Areas[position], target, unit, target.Units[0]).Damage <= 0) continue;
                var task = new Task(source.Id, target.Id, position, cost, origins);
                tasks[unit.Key] = task;
                if (!unit.Active || unit.Movement <= 0 || position == source.Id) break;
                var reachable = rules.Reachable(source, unit);
                int nextMove = reachable.Keys.Where(id => id != source.Id && board.Areas[id].Sea
                    && cost[id] < cost[source.Id]).OrderBy(id => cost[id]).ThenBy(id => id).FirstOrDefault(-1);
                if (rules.Exhausted) { tasks.Remove(unit.Key); return; }
                if (nextMove >= 0)
                    proposals.Add(new(AiAction.Move, source.Id, reachable[nextMove].First, unit.Slot, unit.Key,
                        700, "position ranged amphibious fire with legal standoff", Destination: nextMove,
                        Sequence: new([new(AiAction.Move, source.Id, reachable[nextMove].First, unit.Key, nextMove)]),
                        OperationPriority: 1, ConvoyRendezvous: nextMove));
                break;
            }
        }
    }

    internal bool IsSupport(long key) => tasks.ContainsKey(key);
    internal bool CanMoveTo(TacticalUnit unit, int source, int destination, bool escorted = false)
    {
        if (!tasks.TryGetValue(unit.Key, out var task) || source == destination) return true;
        if (!board.Areas[destination].Sea) return false;
        if (escorted && unit.Definition.IsNavy() && !TacticalAmphibiousRoles.PreferStandoff(unit)
            && board.Areas[source].Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()
                && !TacticalAmphibiousRoles.FireSupport(u))) return true;
        if (escorted && unit.Definition.IsNavy() && !TacticalAmphibiousRoles.PreferStandoff(unit)
            && task.Origins.Contains(destination)) return true;
        return destination == task.Position || task.Travel[destination] < task.Travel[source];
    }
    internal int Position(long key, int fallback) => tasks.TryGetValue(key, out var task) ? task.Position : fallback;
    internal bool MayStay(long key, int area) => tasks.TryGetValue(key, out var task) && task.Position == area
        && pressure[area] < board.Areas[area].Units.First(u => u.Key == key).Hp * .4;

    internal bool Allows(TacticalProposal proposal) => TacticalPlanConstraints.AllowsFireSupport(board, IsSupport,
        (unit, source, destination, escorted) => CanMoveTo(unit, source, destination, escorted)
            || proposal.PortOccupation && escorted && SupportsFromPort(unit, destination), proposal);

    private bool SupportsFromPort(TacticalUnit unit, int destination)
    {
        if (portFire.TryGetValue((unit.Key, destination), out bool result)) return result;
        var port = board.Areas[destination];
        if (port.Type != PORT || port.Units.Length > 0 || port.Owner == board.Country
            || port.Owner >= 0 && port.Alliance == board.Alliance) return false;
        var query = new TacticalRules(board, rules.Cancellation, board.Policy.ProtectionPlanningNodes);
        foreach (int id in query.Targets(destination, unit))
        {
            var target = query.ReadArea(id);
            if (query.Hostile(target) && target.Units.Length > 0 && query.Forecast(port, target, unit, target.Units[0]).Damage > 0)
                return portFire[(unit.Key, destination)] = true;
        }
        if (!query.Exhausted) portFire[(unit.Key, destination)] = false;
        return false;
    }
}
