namespace WC2.AI;

/// <summary>Explicit v4 escort work. Rear ships approach an assigned meeting
/// point over legal sea links; unescorted troops wait or join them. These tasks
/// precede unrelated movement, while actual landing and shore fire still win.
/// Unit keys are turn-local and rebuilt from real positions after every action.</summary>
internal sealed class TacticalConvoyPlanner
{
    private const int Far = int.MaxValue / 4;
    private readonly TacticalRules rules;
    private readonly TacticalSnapshot board;
    private readonly TacticalFireSupportPlanner support;
    private readonly double[] pressure;
    private readonly int[][] incoming;
    private readonly Dictionary<int, int[]> fields = new();
    private readonly Dictionary<int, int> assignments = new();
    private readonly List<TacticalProposal> proposals = new();
    private readonly HashSet<int> usedShips = new();
    internal IReadOnlyList<TacticalProposal> Proposals => proposals;

    internal TacticalConvoyPlanner(TacticalRules rules, TacticalFireSupportPlanner support = null, double[] pressure = null)
    {
        this.rules = rules;
        board = rules.Snapshot;
        this.support = support;
        this.pressure = pressure ?? new double[board.Areas.Length];
        incoming = TacticalTopologyIndex.Resolve(board).Incoming;
        if (!board.PersistentPlanning) return;
        var ships = board.Areas.Where(OwnSea).SelectMany(a => a.Units
            .Where(u => u.Definition.IsNavy() && u.Hp > 0 && !TacticalAmphibiousRoles.PreferStandoff(u))
            .Select(u => (Area: a, Unit: u)))
            .OrderByDescending(p => TacticalUnitStrength.Evaluate(p.Unit).Durability).ThenBy(p => p.Unit.Key).ToArray();
        if (ships.Length == 0) return;
        var cohorts = board.Areas.Where(a => OwnSea(a) && a.Units.Any(u => !u.Definition.IsNavy()
            || support?.IsSupport(u.Key) == true && TacticalAmphibiousRoles.PreferStandoff(u)))
            .OrderByDescending(a => TacticalEscortPriority.Area(a, this.pressure[a.Id]))
            .ThenBy(a => board.Campaign?.LandingDistance(a.Id) ?? a.Id).ThenBy(a => a.Id).ToArray();
        foreach (var cohort in cohorts)
        {
            if (!rules.TryWork()) break;
            var screen = cohort.Units.Where(u => u.Definition.IsNavy() && !TacticalAmphibiousRoles.PreferStandoff(u)
                && !usedShips.Contains(u.Key))
                .OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).FirstOrDefault();
            var candidateEscort = screen ?? ships.FirstOrDefault(p => !usedShips.Contains(p.Unit.Key)).Unit;
            if (candidateEscort == null) continue;
            var wanted = cohort.Units.Where(u => u.Hp > 0 && (!u.Definition.IsNavy()
                || support?.IsSupport(u.Key) == true && TacticalAmphibiousRoles.PreferStandoff(u)))
                .Where(u => !TacticalEscortPriority.CanOperateUnescorted(u, candidateEscort, this.pressure[cohort.Id]))
                .OrderByDescending(u => TacticalEscortPriority.Need(u, this.pressure[cohort.Id])).ThenBy(u => u.Key).ToArray();
            if (wanted.Length == 0) continue;
            // Standoff ships and assault troops may need different positions.
            // Prioritize the more vulnerable group, rather than always choosing
            // a high-HP carrier when fragile troops share its source.
            var passengers = wanted.Where(u => u.Definition.IsNavy() == wanted.First().Definition.IsNavy()).ToArray();
            if (screen != null)
            {
                usedShips.Add(screen.Key);
                AdvanceGroup(cohort, screen, passengers);
                continue;
            }
            if (passengers.Length == 0 || CanLand(cohort, passengers)) continue;
            Match(cohort, passengers, ships);
        }
        // A powerful fleet without a nearby transport is still military force.
        // Give it a real sea route to the landing coast / naval front rather than
        // hoping the land reinforcement gradient happens to move it.
        AdvanceRearShips(ships);
    }

    private bool OwnSea(TacticalArea area) => area.Enabled && area.Sea && !area.Busy
        && !area.Spectator && area.Owner == board.Country;
    private bool Ready(TacticalUnit unit) => unit.Active && unit.Movement > 0;
    private bool CanLand(TacticalArea source, TacticalUnit[] passengers) => source.Neighbors.Select(rules.ReadArea)
        .Any(a => !a.Sea && rules.Hostile(a) && passengers.Any(u => support?.IsSupport(u.Key) != true && Ready(u)
            && rules.CanEnter(a, u, board.Country, board.Alliance)));

    private void AdvanceGroup(TacticalArea source, TacticalUnit screen, TacticalUnit[] passengers)
    {
        passengers = passengers.Where(u => support?.MayStay(u.Key, source.Id) != true).ToArray();
        if (passengers.Length == 0)
        {
            // The fire battery is already in position: keep its cover, even
            // though neither member needs another move toward the beach.
            assignments[screen.Key] = source.Id;
            return;
        }
        if (CanLand(source, passengers)) return;
        if (!Ready(screen) || passengers.Any(u => !Ready(u)))
        {
            var waiting = passengers.FirstOrDefault(u => Ready(u) && (support?.IsSupport(u.Key) != true
                || support.Position(u.Key, source.Id) == source.Id));
            if (waiting == null) return;
            foreach (var u in passengers.Prepend(screen)) assignments[u.Key] = source.Id;
            proposals.Add(new(AiAction.Hold, source.Id, source.Id, waiting.Slot, waiting.Key, 800,
                "wait for the assigned convoy escort", Sequence: new([new(AiAction.Hold, source.Id, source.Id, waiting.Key)]),
                OperationPriority: 1, ConvoyRendezvous: source.Id, CoordinatedConvoy: true));
            return;
        }
        var routes = new TacticalSeaRoutes(rules, new double[board.Areas.Length]);
        TacticalSeaRoutes.Route? route;
        var ranged = passengers.FirstOrDefault(u => support?.IsSupport(u.Key) == true);
        if (ranged != null && support.Position(ranged.Key, source.Id) != source.Id)
        {
            var field = Field(support.Position(ranged.Key, source.Id), screen);
            if (field == null) return;
            int next = rules.Reachable(source, screen).Keys.Where(id => id != source.Id
                && board.Areas[id].Sea && field[id] < field[source.Id]).OrderBy(id => field[id]).ThenBy(id => id).FirstOrDefault(-1);
            route = next < 0 ? null : new TacticalSeaRoutes.Route(next, support.Position(ranged.Key, source.Id), field[next] + 1, false);
        }
        else route = board.Campaign?.LandingGoal is >= 0 ? routes.FindLocked(source, passengers[0]) : routes.Find(source, passengers[0]);
        if (route is not { } chosen || !board.Areas[chosen.First].Sea) return;
        var destination = board.Areas[chosen.First];
        var orders = new List<TacticalCommand>();
        foreach (var unit in passengers.Prepend(screen))
        {
            if (!rules.CanEnter(destination, unit, board.Country, board.Alliance)) return;
            destination = destination with { Owner = board.Country, Alliance = board.Alliance,
                Units = destination.Units.Append(unit).ToArray() };
            orders.Add(new(AiAction.Move, source.Id, chosen.First, unit.Key, chosen.First));
        }
        orders.Add(new(AiAction.Front, chosen.First, chosen.First, screen.Key));
        var proposal = Move(source, screen, chosen.First, orders, "advance an assembled naval convoy");
        proposal = proposal with { Score = proposal.Score + passengers.Max(u => TacticalEscortPriority.Need(u, pressure[source.Id])) * 20 };
        if (board.Campaign?.Allows(proposal) == false || support?.Allows(proposal) == false) return;
        foreach (var unit in passengers.Prepend(screen)) assignments[unit.Key] = chosen.First;
        proposals.Add(proposal);
    }

    private void Match(TacticalArea cohort, TacticalUnit[] passengers,
        (TacticalArea Area, TacticalUnit Unit)[] ships)
    {
        (TacticalArea Area, TacticalUnit Unit, int Meeting, int[] Field, double Score)? best = null;
        // Meeting at the current sea cell also permits a rear ship to catch up
        // across multiple turns. The troops must not run ahead again afterwards.
        foreach (int meeting in cohort.Neighbors.Prepend(cohort.Id).Distinct())
        {
            if (!rules.TryWork()) return;
            var area = rules.ReadArea(meeting);
            if (!area.Sea || !area.Enabled || area.Busy || area.Spectator) continue;
            if (passengers.Any(u => support?.CanMoveTo(u, cohort.Id, meeting, escorted: true) == false)) continue;
            if (meeting != cohort.Id && !passengers.Any(u => Ready(u)
                && rules.CanEnter(area, u, board.Country, board.Alliance))) continue;
            foreach (var (source, ship) in ships)
            {
                if (!rules.TryWork()) return;
                if (usedShips.Contains(ship.Key) || source.Id != meeting && NeedsProtection(source, ship)) continue;
                if (passengers.All(u => TacticalEscortPriority.CanOperateUnescorted(u, ship, pressure[cohort.Id]))) continue;
                if (board.Campaign?.LandingGoal is >= 0 && passengers.All(u => support?.IsSupport(u.Key) != true)
                    && board.Campaign.LandingDistance(meeting) > board.Campaign.LandingDistance(cohort.Id)
                    && rules.CanEnter(cohort, ship, board.Country, board.Alliance)) continue;
                if (support?.CanMoveTo(ship, source.Id, meeting, escorted: true) == false) continue;
                // At the beach, the cover stays forward. Rear transports may
                // approach it but cannot recall it from its firing position.
                if (board.Campaign?.LandingGoal is >= 0 && board.Campaign.LandingDistance(source.Id) <= 2
                    && board.Campaign.LandingDistance(meeting) > board.Campaign.LandingDistance(source.Id)) continue;
                if (!rules.CanEnter(area, ship, board.Country, board.Alliance) && source.Id != meeting) continue;
                var field = Field(meeting, ship);
                if (field == null || field[source.Id] >= Far) continue;
                var strength = TacticalUnitStrength.Evaluate(ship);
                double score = TacticalPreferences.ConvoyMatchValue(strength, field[source.Id], meeting != cohort.Id);
                if (best == null || score > best.Value.Score)
                    best = (source, ship, meeting, field, score);
            }
        }
        if (best is not { } match || rules.Exhausted) return;
        // A screened, safe landing always outranks assembly; this only commits
        // movement of this ship and these troops, not other sector combat.
        var orders = new List<TacticalCommand>();
        bool shipArrives = match.Area.Id == match.Meeting;
        if (Ready(match.Unit) && match.Area.Id != match.Meeting)
        {
            var reachable = rules.Reachable(match.Area, match.Unit);
            int next = reachable.Keys.Where(id => id != match.Area.Id && board.Areas[id].Sea
                && match.Field[id] < match.Field[match.Area.Id])
                .OrderBy(id => match.Field[id]).ThenBy(id => id).FirstOrDefault(-1);
            if (next < 0 || rules.Exhausted) return;
            orders.Add(new(AiAction.Move, match.Area.Id, reachable[next].First, match.Unit.Key, next));
            shipArrives = next == match.Meeting;
        }
        if (shipArrives && match.Meeting != cohort.Id)
        {
            var destination = board.Areas[match.Meeting];
            if (match.Area.Id != match.Meeting)
                destination = destination with { Owner = board.Country, Alliance = board.Alliance,
                    Units = destination.Units.Append(match.Unit).ToArray() };
            foreach (var passenger in passengers.Where(Ready))
            {
                if (!rules.CanEnter(destination, passenger, board.Country, board.Alliance)) break;
                destination = destination with { Units = destination.Units.Append(passenger).ToArray() };
                orders.Add(new(AiAction.Move, cohort.Id, match.Meeting, passenger.Key, match.Meeting));
            }
        }
        if (shipArrives) orders.Add(new(AiAction.Front, match.Meeting, match.Meeting, match.Unit.Key));
        if (orders.Count == 0)
        {
            var passenger = passengers.FirstOrDefault(u => Ready(u) && (support?.IsSupport(u.Key) != true
                || support.Position(u.Key, cohort.Id) == cohort.Id));
            if (passenger == null) return;
            orders.Add(new(AiAction.Hold, cohort.Id, cohort.Id, passenger.Key));
        }
        var first = orders[0];
        var actor = board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey);
        var proposal = new TacticalProposal(first.Action, first.Source, first.Target, actor.Slot, actor.Key,
            600 + Math.Max(0, match.Score) + passengers.Max(u => TacticalEscortPriority.Need(u, pressure[cohort.Id])) * 20,
            "rendezvous transports with assigned naval escort", Destination: first.Destination,
            Sequence: new(orders), OperationPriority: 1, ConvoyRendezvous: match.Meeting, CoordinatedConvoy: true);
        if (board.Campaign?.Allows(proposal) == false || support?.Allows(proposal) == false) return;
        usedShips.Add(match.Unit.Key);
        assignments[match.Unit.Key] = match.Meeting;
        foreach (var passenger in passengers)
            if (shipArrives || support?.IsSupport(passenger.Key) != true || support.Position(passenger.Key, cohort.Id) == cohort.Id)
                assignments[passenger.Key] = match.Meeting;
        proposals.Add(proposal);
    }

    /// <summary>Reverse legal sea graph. Full friendly cells may be starting
    /// positions but never transit cells. All navy definitions share the same
    /// entry/capacity rules, so one field serves every candidate escort.</summary>
    private int[] Field(int meeting, TacticalUnit ship)
    {
        if (fields.TryGetValue(meeting, out var saved)) return saved;
        var distance = Enumerable.Repeat(Far, board.Areas.Length).ToArray();
        var queue = new Queue<int>(); distance[meeting] = 0; queue.Enqueue(meeting);
        int visited = 0;
        while (queue.TryDequeue(out int id))
        {
            if (++visited > board.Policy.SearchNodes || !rules.TryWork()) return null;
            foreach (int previous in incoming[id])
            {
                var area = rules.ReadArea(previous);
                if (!area.Enabled || !area.Sea || area.Busy || area.Spectator || distance[previous] <= distance[id] + 1) continue;
                bool enter = rules.CanEnter(area, ship, board.Country, board.Alliance);
                if (!enter && area.Owner != board.Country) continue;
                distance[previous] = distance[id] + 1;
                if (enter) queue.Enqueue(previous);
            }
        }
        fields[meeting] = distance;
        return distance;
    }

    private void AdvanceRearShips((TacticalArea Area, TacticalUnit Unit)[] ships)
    {
        var goals = board.Areas.Where(a => a.Enabled && a.Sea && !a.Busy && !a.Spectator
            && (board.Campaign?.FireSupportTarget is >= 0 ? a.Neighbors.Contains(board.Campaign.FireSupportTarget)
                : a.Neighbors.Any(n => rules.Hostile(board.Areas[n])
                    && (!board.Areas[n].Sea || board.Areas[n].Units.Length > 0))))
            .OrderBy(a => a.Id).ToArray();
        if (goals.Length == 0) return;
        // One multi-source field rather than one pathfinder per rear ship.
        var distance = Enumerable.Repeat(Far, board.Areas.Length).ToArray();
        var queue = new Queue<int>();
        var sample = ships.FirstOrDefault().Unit;
        if (sample == null) return;
        foreach (var goal in goals.Where(a => rules.CanEnter(a, sample, board.Country, board.Alliance)))
        { distance[goal.Id] = 0; queue.Enqueue(goal.Id); }
        int visited = 0;
        while (queue.TryDequeue(out int id))
        {
            if (++visited > board.Policy.SearchNodes || !rules.TryWork()) return;
            foreach (int previous in incoming[id])
            {
                var area = rules.ReadArea(previous);
                if (!area.Enabled || !area.Sea || area.Busy || area.Spectator || distance[previous] <= distance[id] + 1) continue;
                bool enter = rules.CanEnter(area, sample, board.Country, board.Alliance);
                if (!enter && area.Owner != board.Country) continue;
                distance[previous] = distance[id] + 1;
                if (enter) queue.Enqueue(previous);
            }
        }
        foreach (var (source, ship) in ships.Where(p => Ready(p.Unit) && !usedShips.Contains(p.Unit.Key)
            && !NeedsProtection(p.Area, p.Unit)))
        {
            if (!rules.TryWork()) return;
            if (distance[source.Id] == 0 || distance[source.Id] >= Far) continue;
            if (rules.Targets(source.Id, ship).Any(id => rules.Hostile(board.Areas[id]) && board.Areas[id].Units.Length > 0)) continue;
            var reachable = rules.Reachable(source, ship);
            int next = reachable.Keys.Where(id => id != source.Id && board.Areas[id].Sea && distance[id] < distance[source.Id])
                .OrderBy(id => distance[id]).ThenBy(id => id).FirstOrDefault(-1);
            if (next < 0 || rules.Exhausted) continue;
            var proposal = Move(source, ship, next, [new(AiAction.Move, source.Id, reachable[next].First, ship.Key, next)],
                "deploy a rear warship to the naval / landing front");
            if (board.Campaign?.Allows(proposal) != false) proposals.Add(proposal);
        }
    }

    private bool NeedsProtection(TacticalArea source, TacticalUnit ship) => source.Units.Any(u => u.Key != ship.Key
        && u.Hp > 0 && (!u.Definition.IsNavy() || support?.IsSupport(u.Key) == true
            && TacticalAmphibiousRoles.PreferStandoff(u))
        && !TacticalEscortPriority.CanOperateUnescorted(u, ship, pressure[source.Id]));

    private static TacticalProposal Move(TacticalArea source, TacticalUnit unit, int next,
        IEnumerable<TacticalCommand> orders, string reason) => new(AiAction.Move, source.Id, next, unit.Slot, unit.Key,
            750, reason, Destination: next, Sequence: new(orders), OperationPriority: 1, ConvoyRendezvous: next, CoordinatedConvoy: true);

    /// <summary>Once a pairing has real orders, unrelated movement cannot
    /// separate it again in the same plan. Landing and useful fire remain free.</summary>
    internal bool Allows(TacticalProposal proposal) =>
        TacticalPlanConstraints.AllowsConvoy(board, assignments, proposal);
}
