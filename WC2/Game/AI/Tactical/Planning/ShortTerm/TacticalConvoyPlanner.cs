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
    private readonly Dictionary<long, int> assignments = new();
    private readonly List<TacticalProposal> proposals = new();
    private readonly HashSet<long> usedShips = new();
    private TacticalVoyagePreferences voyage;
    private TacticalRules navigationRisk;
    private readonly Dictionary<(long Key, int Area), OccupationRisk> navalRisk = new();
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
            .Where(u => u.Definition.IsNavy() && u.Hp > 0 && !TacticalAmphibiousRoles.PreferStandoff(u)
                && board.Campaign?.SeaControl?.Reserved(u.Key) != true)
            .Select(u => (Area: a, Unit: u)))
            .OrderByDescending(p => TacticalUnitStrength.Evaluate(p.Unit).Durability).ThenBy(p => p.Unit.Key).ToArray();
        // A ship assigned to an ocean mission is normally unavailable.  Keep a
        // separate landing-transfer pool for ships whose mission is attached to
        // this landing operation; they may be sent toward the selected landing
        // region, but are still checked by SeaControlPlan.Allows at submission.
        var landingShips = board.Areas.Where(OwnSea).SelectMany(a => a.Units
            .Where(u => u.Definition.IsNavy() && u.Hp > 0 && !TacticalAmphibiousRoles.PreferStandoff(u)
                && board.Campaign?.SeaControl?.Reserved(u.Key) == true
                && board.Campaign.SeaControl.Missions.Any(m => m.Fleet.Any(p => p.Unit.Key == u.Key)
                    && m.Operation.SeaControl.LandingTarget == board.Campaign.Landing?.Target))
            .Select(u => (Area: a, Unit: u)))
            .OrderByDescending(p => TacticalUnitStrength.Evaluate(p.Unit).Durability).ThenBy(p => p.Unit.Key).ToArray();
        var cohorts = board.Areas.Where(a => OwnSea(a) && a.Units.Any(u => !u.Definition.IsNavy()
            || support?.IsSupport(u.Key) == true && TacticalAmphibiousRoles.PreferStandoff(u)))
            .OrderBy(a => board.LandingRegion?.ClusterAt(a.Id)?.FaceDepth[a.Id] ?? Far)
            .ThenByDescending(a => TacticalEscortPriority.Area(a, this.pressure[a.Id]))
            .ThenBy(a => board.Campaign?.LandingDistance(a.Id) ?? a.Id).ThenBy(a => a.Id).ToArray();
        if (ships.Length == 0 && !cohorts.Any(a => a.Units.Any(u => u.Definition.IsNavy()
            && !TacticalAmphibiousRoles.PreferStandoff(u)))) return;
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
        AdvanceRearShips(ships.Concat(landingShips).DistinctBy(p => p.Unit.Key).ToArray());
    }

    private bool OwnSea(TacticalArea area) => area.Enabled && area.Sea && !area.Busy
        && !area.Spectator && area.Owner == board.Country;
    private bool Ready(TacticalUnit unit) => unit.Active && unit.Movement > 0;
    private bool CanLand(TacticalArea source, TacticalUnit[] passengers)
    {
        if (source.Neighbors.Select(rules.ReadArea).Any(a => (!a.Sea && (a.Owner < 0 || a.Owner == board.Country || rules.Hostile(a))
                || a.Type == PORT && (a.Owner < 0 || rules.Hostile(a)))
            && passengers.Any(u => support?.IsSupport(u.Key) != true && Ready(u)
                && rules.CanEnter(a, u, board.Country, board.Alliance)))) return true;
        if (board.Campaign?.LandingGoal is >= 0 || !source.Neighbors.Select(rules.ReadArea)
            .Any(a => !a.Sea && a.Owner == board.Country)) return false;
        var routes = new TacticalSeaRoutes(rules, pressure);
        return passengers.Any(u => support?.IsSupport(u.Key) != true && Ready(u)
            && (board.Maritime?.Active == true
                ? routes.FindCampaign(source, u)
                : routes.FindTransport(source, u)) is { Friendly: true, Steps: 1 });
    }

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
        // A safe ordinary shore is the default landing choice. Port capture is
        // a fallback for cases where no usable land entry exists; checking it
        // first made a lone transport reverse toward an empty port while an
        // adjacent white shore was already safe.
        bool committedLanding = board.LandingRegion?.ClusterAt(source.Id) != null
            || board.Campaign?.LandingGoal is >= 0 || board.Maritime?.Active == true;
        bool friendlyLanding = source.Neighbors.Select(rules.ReadArea).Any(a =>
            !a.Sea && a.Owner == board.Country && a.Units.Length == 0);
        bool directLand = source.Neighbors.Select(rules.ReadArea).Any(a =>
            !a.Sea && (a.Owner < 0 || a.Owner == board.Country || rules.Hostile(a))
            && passengers.Any(u => support?.IsSupport(u.Key) != true && Ready(u)
                && rules.CanEnter(a, u, board.Country, board.Alliance)));
        if ((committedLanding || friendlyLanding) && directLand) return;
        if (Ready(screen) && passengers.Any(Ready))
            foreach (int id in source.Neighbors)
            {
                var port = rules.ReadArea(id);
                if (port.Type == PORT && port.Units.Length == 0 && port.Owner != board.Country
                    && (port.Owner < 0 || rules.Hostile(port))
                    // Fire-support units stay at their firing station.  Port
                    // occupation is an assault/escort action; carrying a
                    // rocket or other standoff unit into the port wastes its
                    // range and can fill the landing stack prematurely.
                    && TryAdvanceGroup(source, screen,
                        passengers.Where(u => support?.IsSupport(u.Key) != true).ToArray(),
                        new(id, id, 1, false), portOccupation: true)) return;
            }
        if (!Ready(screen))
        {
            var friendlyShore = source.Neighbors.Select(rules.ReadArea).FirstOrDefault(a =>
                !a.Sea && a.Owner == board.Country
                && passengers.Any(u => Ready(u) && rules.CanEnter(a, u, board.Country, board.Alliance)));
            if (friendlyShore != null)
            {
                var passenger = passengers.First(u => Ready(u) && rules.CanEnter(friendlyShore, u,
                    board.Country, board.Alliance));
                assignments[passenger.Key] = friendlyShore.Id;
                proposals.Add(new(AiAction.Move, source.Id, friendlyShore.Id, passenger.Slot, passenger.Key,
                    700, "return to a legal friendly coast", Destination: friendlyShore.Id,
                    Sequence: new([new TacticalCommand(AiAction.Move, source.Id, friendlyShore.Id,
                        passenger.Key, friendlyShore.Id)]), OperationPriority: 2,
                    ConvoyRendezvous: friendlyShore.Id, CoordinatedConvoy: true));
                return;
            }
            if (TrySafeAdvance(source, passengers)) return;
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
        IEnumerable<TacticalSeaRoutes.Route> candidates;
        // Assault troops choose the landing direction. A fire battery may
        // reposition separately instead of turning the entire convoy around.
        var assault = passengers.Where(u => !TacticalAmphibiousRoles.FireSupport(u)).ToArray();
        var ranged = assault.Length == 0 ? passengers.FirstOrDefault(u => support?.IsSupport(u.Key) == true) : null;
        if (ranged != null && support.Position(ranged.Key, source.Id) != source.Id)
        {
            var field = Field(support.Position(ranged.Key, source.Id), screen);
            if (field == null) return;
            candidates = rules.Reachable(source, screen).Keys.Where(id => id != source.Id
                && board.Areas[id].Sea && field[id] < field[source.Id]).OrderBy(id => field[id]).ThenBy(id => id)
                .Select(id => new TacticalSeaRoutes.Route(id, support.Position(ranged.Key, source.Id), field[id] + 1, false));
        }
        else
        {
            var leader = assault.FirstOrDefault() ?? passengers[0];
            var route = routes.FindCampaign(source, leader, coverHp: screen.Hp)
                ?? (board.Maritime?.Active != true ? routes.FindTransport(source, leader) : null);
            if (route is not { } mission || !board.Areas[mission.First].Sea) return;
            // A route that fits one passenger may not fit the convoy. Try other
            // first steps toward the same coast, without changing its objective.
            candidates = new[] { mission }.Concat(source.Neighbors.Where(id => id != mission.First && board.Areas[id].Sea)
                .Select(id => routes.FindAlternative(source, leader, mission, id, screen.Hp))
                .Where(r => r.HasValue).Select(r => r.Value).OrderBy(r => r.Steps).ThenBy(r => r.First));
        }
        foreach (var chosen in candidates)
        {
            if (!rules.TryWork()) return;
            if (TryAdvanceGroup(source, screen, passengers, chosen)) return;
            if (TrySafeAdvance(source, passengers, chosen)) return;
        }
    }

    private bool TryAdvanceGroup(TacticalArea source, TacticalUnit screen, TacticalUnit[] passengers, TacticalSeaRoutes.Route chosen,
        bool portOccupation = false)
    {
        var destination = board.Areas[chosen.First];
        var voyage = new TacticalVoyagePreferences(board, rules.Cancellation);
        // Reserve the shield's slot first, then fill available capacity with
        // ready, immediately useful troops. Spent rear units do not veto a wave.
        if (!Ready(screen) || !rules.CanEnter(destination, screen, board.Country, board.Alliance)) return false;
        var members = new List<TacticalUnit> { screen };
        var projected = destination with { Owner = board.Country, Alliance = board.Alliance,
            Units = destination.Units.Append(screen).ToArray() };
        foreach (var unit in AdvancePriority(passengers.Where(Ready)))
        {
            if (support?.CanMoveTo(unit, source.Id, chosen.First, escorted: true) == false
                || !rules.CanEnter(projected, unit, board.Country, board.Alliance)) continue;
            members.Add(unit);
            projected = projected with { Units = projected.Units.Append(unit).ToArray() };
        }
        if (members.Count < 2 && !destination.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy())) return false;
        if (!voyage.CanMoveGroup(members, source.Id, chosen.First,
            escorted: portOccupation || board.Areas[chosen.First].Units.Any(u => u.Definition.IsNavy()))) return false;
        var orders = new List<TacticalCommand>();
        foreach (var unit in members)
        {
            if (!rules.CanEnter(destination, unit, board.Country, board.Alliance)) return false;
            destination = destination with { Owner = board.Country, Alliance = board.Alliance,
                Units = destination.Units.Append(unit).ToArray() };
            orders.Add(new(AiAction.Move, source.Id, chosen.First, unit.Key, chosen.First));
        }
        orders.Add(new(AiAction.Front, chosen.First, chosen.First, screen.Key));
        var proposal = Move(source, screen, chosen.First, orders, "advance an assembled naval convoy");
        proposal = proposal with { Score = proposal.Score + passengers.Max(u => TacticalEscortPriority.Need(u, pressure[source.Id])) * 20,
            PortOccupation = portOccupation,
            NavalRegion = portOccupation ? board.Campaign?.SeaControl?.Missions.FirstOrDefault(m =>
                m.Fleet.Any(p => p.Unit.Key == screen.Key))?.Operation.SeaControl.Region ?? -1 : -1 };
        if (board.Campaign?.Allows(proposal) == false || support?.Allows(proposal) == false
            || board.Campaign?.SeaControl?.Allows(proposal) == false) return false;
        foreach (var unit in members) assignments[unit.Key] = chosen.First;
        proposals.Add(proposal);
        return true;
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
            // A rendezvous is still part of the landing route.  When the
            // region has candidates but no single LandingGoal has materialized
            // yet, reject a meeting point that is not a legal next step toward
            // the nearest candidate.  Without this check the escort search can
            // pull a coastal formation sideways for one turn, then reverse it
            // when the landing operation is published on the next snapshot.
                if ((board.LandingRegion?.ClusterAt(cohort.Id)?.Faces.Length > 0
                        || board.LandingRegion?.Selected is not null || board.Campaign?.LandingGoal is >= 0)
                && passengers.Any(u => support?.IsSupport(u.Key) != true)
                && !MeetingProgresses(cohort, passengers, meeting)) continue;
            foreach (var (source, ship) in ships)
            {
                if (!rules.TryWork()) return;
                if (usedShips.Contains(ship.Key) || source.Id != meeting && NeedsProtection(source, ship)) continue;
                var navalMission = board.Campaign?.SeaControl?.Missions
                    .FirstOrDefault(m => m.Fleet.Any(p => p.Unit.Key == ship.Key));
                if (navalMission != null
                    && board.Campaign.SeaControl.ApproachProgress(navalMission, meeting)
                        > board.Campaign.SeaControl.ApproachProgress(navalMission, source.Id))
                    continue;
                if (passengers.All(u => TacticalEscortPriority.CanOperateUnescorted(u, ship, pressure[cohort.Id]))) continue;
                if ((board.LandingRegion?.ClusterAt(cohort.Id)?.Faces.Length > 0 || board.Campaign?.LandingGoal is >= 0)
                    && passengers.All(u => support?.IsSupport(u.Key) != true)
                    && LandingTime(meeting, cohort.Id) > LandingTime(cohort.Id, cohort.Id)
                    && rules.CanEnter(cohort, ship, board.Country, board.Alliance)) continue;
                if (support?.CanMoveTo(ship, source.Id, meeting, escorted: true) == false) continue;
                // At the beach, the cover stays forward. Rear transports may
                // approach it but cannot recall it from its firing position.
                if (board.LandingRegion?.ClusterAt(source.Id) is { Faces.Length: > 0 } local
                    && local.FaceDepth[meeting] > local.FaceDepth[source.Id]) continue;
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
        // v5 already evaluates real next-turn exposure for an unescorted sea
        // stop. A distant or spent escort must not immobilize safe rear troops.
        // Keep established screens and assigned fire-support positions intact.
        if ((!shipArrives || !MeetingProgresses(cohort, passengers, match.Meeting))
            && TrySafeAdvance(cohort, passengers)) return;
        if (shipArrives && match.Meeting != cohort.Id)
        {
            var destination = board.Areas[match.Meeting];
            if (match.Area.Id != match.Meeting)
                destination = destination with { Owner = board.Country, Alliance = board.Alliance,
                    Units = destination.Units.Append(match.Unit).ToArray() };
            foreach (var passenger in AdvancePriority(passengers.Where(Ready)))
            {
                if (!rules.CanEnter(destination, passenger, board.Country, board.Alliance)) continue;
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
            Sequence: new(orders), OperationPriority: passengers.Any(u => TacticalCoverGuard.NeedsScreen(u, board.Policy)) ? 3 : 1,
            ConvoyRendezvous: match.Meeting, CoordinatedConvoy: true);
        if (board.Campaign?.Allows(proposal) == false || support?.Allows(proposal) == false) return;
        usedShips.Add(match.Unit.Key);
        assignments[match.Unit.Key] = match.Meeting;
        foreach (var passenger in passengers)
            if (shipArrives || support?.IsSupport(passenger.Key) != true || support.Position(passenger.Key, cohort.Id) == cohort.Id)
                assignments[passenger.Key] = match.Meeting;
        proposals.Add(proposal);
    }

    private bool MeetingProgresses(TacticalArea source, TacticalUnit[] passengers, int meeting)
    {
        if (!board.AdaptivePlanning || meeting == source.Id
            || passengers.All(u => support?.IsSupport(u.Key) == true)) return true;
        var actor = passengers.FirstOrDefault(Ready);
        if (actor == null) return true;
        var routes = new TacticalSeaRoutes(rules, pressure);
        var mission = board.Maritime?.Active == true
            ? routes.FindCampaign(source, actor)
            : routes.FindTransport(source, actor);
        if (mission is not { } missionRoute) return true;
        if (meeting == missionRoute.First) return true;
        return routes.FindAlternative(source, actor, missionRoute, meeting, 0) is { } alternative
            && alternative.Steps <= missionRoute.Steps;
    }

    private bool TrySafeAdvance(TacticalArea source, TacticalUnit[] passengers, TacticalSeaRoutes.Route? preferred = null)
    {
        if (!board.AdaptivePlanning) return false;
        var routes = new TacticalSeaRoutes(rules, pressure);
        var voyage = new TacticalVoyagePreferences(board, rules.Cancellation);
        var ready = AdvancePriority(passengers.Where(u => Ready(u) && support?.MayStay(u.Key, source.Id) != true)).ToArray();
        var route = ready.Length == 0 ? null : preferred ?? (
            board.Maritime?.Active == true
                ? routes.FindCampaign(source, ready[0])
                : routes.FindTransport(source, ready[0]));
        if (route is not { } selectedRoute
            || !board.Areas[selectedRoute.First].Sea) return false;
        if (selectedRoute.Friendly && board.LandingRegion?.Selected is not null)
            return false;
        var destination = board.Areas[selectedRoute.First];
        var orders = new List<TacticalCommand>();
        foreach (var unit in ready)
        {
            if (!rules.TryWork() || !rules.CanEnter(destination, unit, board.Country, board.Alliance)
                || support?.CanMoveTo(unit, source.Id, destination.Id) == false
                || !voyage.CanMove(unit, source.Id, destination.Id,
                    escorted: destination.Units.Any(u => u.Hp > 0 && u.Definition.IsNavy()))) continue;
            destination = destination with { Owner = board.Country, Alliance = board.Alliance,
                Units = destination.Units.Append(unit).ToArray() };
            orders.Add(new(AiAction.Move, source.Id, destination.Id, unit.Key, destination.Id));
        }
        if (orders.Count == 0) return false;
        var first = ready.First(u => u.Key == orders[0].UnitKey);
        var proposal = Move(source, first, destination.Id, orders, "advance safe rear transports without waiting for a distant escort");
        if (board.Campaign?.Allows(proposal) == false || board.Campaign?.SeaControl?.Allows(proposal) == false) return false;
        foreach (var command in orders) assignments[command.UnitKey] = destination.Id;
        proposals.Add(proposal);
        return true;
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
        bool coastalDefence = board.MaritimeFunding?.LandUrgent == true && board.Campaign?.Landing?.Activity == AiPlanActivity.Suspended;
        var landingSea = (board.LandingRegion?.Candidates ?? [])
            .SelectMany(c => board.Areas[c.Target].Neighbors.Where(id => board.Areas[id].Enabled && board.Areas[id].Sea))
            .ToHashSet();
        // A landing region can be an empty beach or an empty port.  Such a
        // target has no hostile unit for the old rear-ship search to anchor
        // on, so explicitly treat its adjacent sea as a deployment front.
        bool IsGoal(TacticalArea a) => coastalDefence
            ? a.Neighbors.Any(n => !board.Areas[n].Sea && board.Areas[n].Owner == board.Country)
            : board.Campaign?.FireSupportTarget is >= 0
                ? a.Neighbors.Contains(board.Campaign.FireSupportTarget)
                : landingSea.Contains(a.Id)
                    || a.Neighbors.Any(n => rules.Hostile(board.Areas[n])
                        && (!board.Areas[n].Sea || board.Areas[n].Units.Length > 0));
        var goals = board.Areas.Where(a => a.Enabled && a.Sea && !a.Busy && !a.Spectator && IsGoal(a))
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
            var cluster = board.LandingRegion?.ClusterAt(source.Id);
            int Time(int id) => cluster is { Faces.Length: > 0 } ? cluster.FaceDepth[id] : distance[id];
            if (Time(source.Id) == 0 || Time(source.Id) >= Far) continue;
            if (cluster?.Faces.Length is not > 0
                && rules.Targets(source.Id, ship).Any(id => rules.Hostile(board.Areas[id]) && board.Areas[id].Units.Length > 0)) continue;
            var reachable = rules.Reachable(source, ship);
            int next = reachable.Keys.Where(id => id != source.Id && board.Areas[id].Sea && Time(id) < Time(source.Id))
                .OrderBy(Time).ThenBy(id => id).FirstOrDefault(-1);
            if (next < 0 || rules.Exhausted) continue;
            var proposal = Move(source, ship, next, [new(AiAction.Move, source.Id, reachable[next].First, ship.Key, next)],
                "deploy a rear warship to the naval / landing front");
            if (board.Campaign?.Allows(proposal) != false) proposals.Add(proposal);
        }
    }

    private bool NeedsProtection(TacticalArea source, TacticalUnit ship) => source.Units.Any(u => u.Key != ship.Key
        && u.Hp > 0 && (!u.Definition.IsNavy() || support?.IsSupport(u.Key) == true
            && TacticalAmphibiousRoles.PreferStandoff(u))
        && !TacticalEscortPriority.CanOperateUnescorted(u, ship, pressure[source.Id])
        && !(u.Hp >= board.Policy.ProtectionAbsoluteCoverHp && pressure[source.Id] < u.Hp * .3
            && source.Neighbors.Select(rules.ReadArea).Any(a => a.Owner == board.Country && a.Sea
                && a.Units.Any(v => TacticalCoverGuard.NeedsScreen(v, board.Policy)))));

    private static TacticalProposal Move(TacticalArea source, TacticalUnit unit, int next,
        IEnumerable<TacticalCommand> orders, string reason) => new(AiAction.Move, source.Id, next, unit.Slot, unit.Key,
            750, reason, Destination: next, Sequence: new(orders), OperationPriority: 1, ConvoyRendezvous: next, CoordinatedConvoy: true);

    /// <summary>Once a pairing has real orders, unrelated movement cannot
    /// separate it again in the same plan. Landing and useful fire remain free.</summary>
    internal bool Allows(TacticalProposal proposal)
    {
        if (board.AdaptivePlanning)
            foreach (var move in TacticalCoverGuard.Commands(proposal).Where(c => c.Action == AiAction.Move && c.Destination >= 0))
            {
                var source = board.Areas[move.Source];
                var actor = source.Units.FirstOrDefault(u => u.Key == move.UnitKey);
                if (actor?.Definition.IsNavy() != true || !source.Sea || !board.Areas[move.Destination].Sea
                    || board.LandingRegion?.ClusterAt(source.Id) is not { Faces.Length: > 0 } cluster
                    || cluster.FaceDepth[source.Id] >= Far || cluster.FaceDepth[move.Destination] <= cluster.FaceDepth[source.Id]) continue;
                // Explicit regional sea combat and standoff fire may need a
                // different station. Ordinary deployment/rendezvous cannot
                // recall a landing escort without an actual reduction in danger.
                if (proposal.NavalRegion >= 0 || TacticalAmphibiousRoles.PreferStandoff(actor)
                    && support?.CanMoveTo(actor, source.Id, move.Destination) == true) continue;
                var before = NavalRisk(actor, source, source);
                var after = NavalRisk(actor, source, board.Areas[move.Destination]);
                if (!before.Complete || !after.Complete || after.Damage >= before.Damage) return false;
            }
        // A committed moving escort cannot spend its last action point on an
        // unrelated shot and leave its passengers behind. If no legal convoy
        // move exists, no such reservation is made and route-clearing fire is free.
        var balances = new Dictionary<long, int>();
        foreach (var attack in TacticalCoverGuard.Commands(proposal).Where(c => c.Action == AiAction.Attack))
            if (assignments.TryGetValue(attack.UnitKey, out int destination) && destination != attack.Source
                && board.Areas[attack.Source].Units.FirstOrDefault(u => u.Key == attack.UnitKey) is { } actor
                && actor.Definition.IsNavy())
            {
                int after = ActionMovementRules.AfterAttack(actor.Definition.combat.attack, actor.Definition.combat.traits,
                    board.Areas[attack.Target].Installation, balances.GetValueOrDefault(actor.Key, actor.Movement));
                if (after <= 0 && !SafeRouteClearance(proposal, attack)) return false;
                balances[actor.Key] = after;
            }
        if (TacticalPlanConstraints.AllowsConvoy(board, assignments, proposal)) return true;
        if (!board.AdaptivePlanning) return false;
        var moves = TacticalCoverGuard.Commands(proposal).Where(c => c.Action == AiAction.Move
            && c.Destination >= 0 && board.Areas[c.Destination].Sea && assignments.ContainsKey(c.UnitKey));
        foreach (var move in moves)
        {
            var unit = board.Areas[move.Source].Units.FirstOrDefault(u => u.Key == move.UnitKey);
            if (unit == null || unit.Definition.IsNavy()
                || !(voyage ??= new(board, rules.Cancellation)).CanMove(unit, move.Source, move.Destination, escorted: false)) return false;
        }
        return true;
    }

    private bool SafeRouteClearance(TacticalProposal proposal, TacticalCommand attack)
    {
        if (!board.AdaptivePlanning || !board.Areas[attack.Target].Sea
            || !TacticalLandingBreakthroughPlanner.ClearsRoute(board, attack.Source, attack.Target)) return false;
        var query = new TacticalRules(board, rules.Cancellation, board.Policy.ProtectionPlanningNodes);
        var projected = TacticalProposalProjection.Apply(board, proposal, query);
        if (projected == null || query.Exhausted || projected.Areas[attack.Target].Units.Any(u => u.Hp > 0)
            && projected.Areas[attack.Target].Alliance != board.Alliance) return false;
        if (!projected.Areas.Any(a => a.Units.Any(u => u.Key == attack.UnitKey && u.Hp > 0))) return false;
        var remaining = projected.Areas[attack.Source];
        var passengers = remaining.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy()).ToArray();
        // A normal kill can advance the escort automatically. Do not approve
        // that departure merely because its old tile was safe while screened.
        return passengers.Length == 0 || remaining.Units.Any(u => u.Hp > 0 && u.Definition.IsNavy())
            || new TacticalVoyagePreferences(projected, rules.Cancellation)
                .CanMoveGroup(passengers, remaining.Id, remaining.Id);
    }

    private static IOrderedEnumerable<TacticalUnit> AdvancePriority(IEnumerable<TacticalUnit> units) =>
        units.OrderByDescending(u => !TacticalAmphibiousRoles.FireSupport(u))
            .ThenByDescending(u => TacticalUnitStrength.EvaluatePower(u)).ThenByDescending(u => u.Hp).ThenBy(u => u.Key);

    private int LandingTime(int area, int source) => board.LandingRegion?.ClusterAt(source)?.FaceDepth[area]
        ?? board.Campaign?.LandingDistance(area) ?? Far;

    private OccupationRisk NavalRisk(TacticalUnit actor, TacticalArea source, TacticalArea destination)
    {
        if (navalRisk.TryGetValue((actor.Key, destination.Id), out var result)) return result;
        navigationRisk ??= new(board with { Policy = board.Policy with { OccupationThreatMode = 1 } },
            rules.Cancellation, board.Policy.ProtectionPlanningNodes);
        return navalRisk[(actor.Key, destination.Id)] = TacticalOccupation.Assess(navigationRisk, source, destination, actor);
    }
}
