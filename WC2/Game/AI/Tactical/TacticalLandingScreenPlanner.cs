namespace WC2.AI;

/// <summary>A mobile screen is a capability, not a ship class. Move a stronger
/// defender first, bring the passenger to the same tile, then put the screen on
/// top. A transportable land unit may continue screening through the landing.</summary>
internal static class TacticalLandingScreenPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, double[] pressure, AiBudgetState budget)
    {
        var board = rules.Snapshot;
        if (!board.PostAttackPlanning) yield break;
        foreach (var source in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country
            && (a.Sea || !TacticalFrontline.Contact(board, a))))
        {
            if (!rules.TryWork()) yield break;
            if (TacticalEncirclement.HoldsSeaRing(rules, source)) continue;
            foreach (var passenger in source.Units.Where(u => !u.Definition.IsNavy() && u.Active && u.Movement > 0))
            {
                if (!source.Sea && (source.Units.Length <= 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
                    || (board.GarrisonReserved ?? []).Contains(passenger.Key)
                    || TacticalTransportPlanner.HasLandObjective(rules, source, passenger,
                        TacticalTransportPlanner.LandSearchHorizon(TacticalUnitStrength.MaximumMovement(passenger),
                            board.Policy.TransportLandSearchOffset)))) continue;
                var passengerCard = Transport(source, passenger);
                if (NeedsTransport(source, passenger) && passengerCard == null) continue;
                foreach (int entryId in source.Neighbors)
                {
                    if (!rules.TryWork()) yield break;
                    var entry = rules.ReadArea(entryId);
                    if (!source.Sea && !entry.Sea || !entry.Enabled || entry.Busy || entry.Spectator) continue;
                    var screens = rules.Distances(entry.Id, 2).Select(p => rules.ReadArea(p.Id))
                        .Where(a => a.Owner == board.Country && !a.Busy)
                        .SelectMany(a => a.Units.Where(u => u.Key != passenger.Key
                            && (a.Id == entry.Id || u.Active && u.Movement > 0))
                            .Select(u => (Area: a, Unit: u)))
                        .Where(p => TacticalUnitStrength.Evaluate(p.Unit).Durability
                            >= TacticalUnitStrength.Evaluate(passenger).Durability * 1.25)
                        .OrderByDescending(p => TacticalUnitStrength.Evaluate(p.Unit).Durability)
                        .ThenBy(p => p.Unit.Key).ToArray();
                    foreach (var (screenSource, screen) in screens)
                    {
                        if (!rules.TryWork()) yield break;
                        if (screenSource.Id != entry.Id && (!screenSource.Sea && screenSource.Units.Length <= 1
                                && screenSource.StrategicValue >= board.Policy.GarrisonValueThreshold
                            || (board.GarrisonReserved ?? []).Contains(screen.Key))) continue;
                        if (!source.Sea && screenSource.Id == source.Id && source.Units.Length <= 2
                            && source.StrategicValue >= board.Policy.GarrisonValueThreshold) continue;
                        if (screenSource.Id != entry.Id && !screenSource.Sea
                            && TacticalPositioning.ContactEnemies(rules, screenSource).Length > 0) continue;
                        var screenCard = screenSource.Id == entry.Id ? null : Transport(screenSource, screen);
                        if (screenSource.Id != entry.Id && NeedsTransport(screenSource, screen) && screenCard == null) continue;
                        var purchases = new[] { screenCard, passengerCard }.Where(c => c != null).ToArray();
                        var remaining = board;
                        bool affordable = true;
                        foreach (var card in purchases)
                        {
                            if (!budget.Allows(card, remaining, false)) { affordable = false; break; }
                            remaining = remaining with { Money = remaining.Money - card.Money, Industry = remaining.Industry - card.Industry };
                        }
                        if (!affordable) continue;
                        var areas = (TacticalArea[])board.Areas.Clone();
                        var orders = new List<TacticalCommand>();
                        var protectedScreen = screenCard == null ? screen : screen with { Cards = screen.Cards | (1 << (int)CARRIER) };
                        if (screenSource.Id != entry.Id)
                        {
                            if (!rules.Reachable(screenSource, protectedScreen).TryGetValue(entry.Id, out var route)) continue;
                            if (screenCard != null) orders.Add(new(AiAction.Card, screenSource.Id, screenSource.Id, screen.Key, Card: screenCard));
                            orders.Add(new(AiAction.Move, screenSource.Id, route.First, screen.Key, entry.Id, Embarkation: !screenSource.Sea));
                            areas[screenSource.Id] = screenSource with { Units = screenSource.Units.Where(u => u.Key != screen.Key).ToArray() };
                            protectedScreen = protectedScreen with { Movement = route.Remaining };
                        }
                        areas[entry.Id] = entry with { Owner = board.Country, Alliance = board.Alliance,
                            Units = entry.Units.Where(u => u.Key != screen.Key).Prepend(protectedScreen).ToArray() };
                        var protectedPassenger = passengerCard == null ? passenger : passenger with { Cards = passenger.Cards | (1 << (int)CARRIER) };
                        var projected = rules.Project(board with { Areas = areas });
                        if (!projected.CanEnter(areas[entry.Id], protectedPassenger, board.Country, board.Alliance)) continue;
                        var routes = new TacticalSeaRoutes(projected, pressure);
                        int coverHp = (int)Math.Min(int.MaxValue, TacticalUnitStrength.Evaluate(screen).Durability);
                        if (entry.Sea && pressure[entry.Id] >= coverHp * .4) continue;
                        var mission = routes.FindPort(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            ?? routes.FindCampaign(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            ?? routes.FindBridgehead(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            ?? routes.Find(areas[source.Id], protectedPassenger, entry.Id, coverHp);
                        // The goal must be chosen before the screen captures it;
                        // otherwise a legal shared landing disappears from the
                        // hostile-goal set when only its first unit arrives.
                        if (!entry.Sea && source.Sea && entry.Owner != board.Country && entry.Units.Length == 0
                            && rules.Hostile(entry))
                            mission = new TacticalSeaRoutes.Route(entry.Id, entry.Id, 1, false);
                        if (entry.Sea && entry.Type == PORT && entry.Units.Length == 0 && (entry.Owner < 0 || rules.Hostile(entry)))
                            mission = new TacticalSeaRoutes.Route(entry.Id, entry.Id, 1, false);
                        if (entry.Sea && entry.Neighbors.Any(id => !areas[id].Sea && rules.Hostile(areas[id]))
                            && !source.Neighbors.Any(id => !areas[id].Sea && rules.Hostile(areas[id])))
                            mission = new TacticalSeaRoutes.Route(entry.Id, entry.Id, 1, false);
                        if (rules.Exhausted) yield break;
                        if (!mission.HasValue || mission.Value.First != entry.Id
                            || mission.Value.Friendly && !areas[mission.Value.Landing].Neighbors
                                .Any(id => !areas[id].Sea && rules.Hostile(areas[id]))) continue;
                        if (!entry.Sea)
                        {
                            var risk = TacticalOccupation.Assess(projected, areas[entry.Id], areas[entry.Id], protectedScreen);
                            if (!risk.Complete || risk.Damage >= (screen.Hp + passenger.Hp) * board.Policy.AdvanceLossTolerance) continue;
                        }
                        if (passengerCard != null) orders.Add(new(AiAction.Card, source.Id, source.Id, passenger.Key, Card: passengerCard));
                        orders.Add(new(AiAction.Move, source.Id, entry.Id, passenger.Key, entry.Id, Embarkation: !source.Sea));
                        bool completeGroup = true;
                        if (source.Sea && screenSource.Id == source.Id)
                        {
                            var cohort = areas[entry.Id] with { Units = areas[entry.Id].Units.Append(protectedPassenger).ToArray() };
                            foreach (var follower in source.Units.Where(u => u.Key != screen.Key && u.Key != passenger.Key
                                && !u.Definition.IsNavy()).OrderByDescending(u => u.Hp))
                            {
                                if (!follower.Active || follower.Movement <= 0
                                    || !projected.CanEnter(cohort, follower, board.Country, board.Alliance))
                                { completeGroup = false; break; }
                                cohort = cohort with { Units = cohort.Units.Append(follower).ToArray() };
                                orders.Add(new(AiAction.Move, source.Id, entry.Id, follower.Key, entry.Id));
                            }
                        }
                        if (!completeGroup) continue;
                        orders.Add(new(AiAction.Front, entry.Id, entry.Id, screen.Key));
                        double score = 170 + Math.Min(50, (coverHp - passenger.Hp) * .15)
                            + (!entry.Sea ? 30 : 0) - mission.Value.Steps * 3
                            - purchases.Sum(c => c.Money + c.Industry * 2) * board.Policy.CostWeight;
                        if (source.Sea && screenSource.Id == source.Id) score += 100;
                        if (board.Maritime?.Active == true) score += 120;
                        if (score <= 0) continue;
                        var first = orders[0];
                        var firstUnit = board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey);
                        yield return new(first.Action, first.Source, first.Target, firstUnit.Slot, first.UnitKey, score,
                            "mobile screen leads a coordinated sea crossing / landing", first.Card,
                            Destination: first.Destination, Sequence: new(orders),
                            MaritimePriority: board.Maritime?.Active == true);
                        break;
                    }
                }
            }
        }

        bool NeedsTransport(TacticalArea area, TacticalUnit unit) => !area.Sea && !unit.Definition.IsNavy()
            && (unit.Cards & (1 << (int)CARRIER)) == 0;
        TacticalCard Transport(TacticalArea area, TacticalUnit unit) => NeedsTransport(area, unit)
            ? (board.TransportCards ?? []).Concat(board.Cards).FirstOrDefault(c => c.Area == area.Id
                && c.UnitKey == unit.Key && c.Buff == (int)CARRIER) : null;
    }

    internal static IEnumerable<TacticalProposal> FilterGroups(IEnumerable<TacticalProposal> proposals, TacticalSnapshot board)
    {
        foreach (var proposal in proposals)
        {
            if (!board.PostAttackPlanning) { yield return proposal; continue; }
            var commands = proposal.Sequence?.Commands
                ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination)];
            bool split = false;
            foreach (var move in commands.Where(c => c.Action == AiAction.Move && c.Destination >= 0))
            {
                var source = board.Areas[move.Source];
                if (!source.Sea || source.Owner != board.Country || source.Units.Length < 2) continue;
                var screen = source.Units.OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).First();
                var passengers = source.Units.Where(u => !u.Definition.IsNavy() && u.Key != screen.Key).ToArray();
                if (passengers.Length == 0 || TacticalUnitStrength.Evaluate(screen).Durability
                    < passengers.Max(u => TacticalUnitStrength.Evaluate(u).Durability) * 1.25) continue;
                bool needsGroup = move.UnitKey == screen.Key || board.Areas[move.Destination].Sea
                    && passengers.Any(u => u.Key == move.UnitKey);
                if (!needsGroup) continue;
                if (passengers.Append(screen).Any(u => !u.Active || u.Movement <= 0 || !commands.Any(c =>
                    c.Action == AiAction.Move && c.UnitKey == u.Key && c.Destination == move.Destination)))
                { split = true; break; }
            }
            if (!split) yield return proposal;
        }
    }
}
