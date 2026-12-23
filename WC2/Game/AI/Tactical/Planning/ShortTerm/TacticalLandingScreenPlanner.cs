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
        int bypass = TacticalLandingAccess.BypassTarget(board, board.Campaign?.LandingGoal ?? -1);
        foreach (var source in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country
            && (a.Sea || bypass >= 0 || !TacticalFrontline.Contact(board, a)))
            .OrderByDescending(a => board.PersistentPlanning ? TacticalEscortPriority.Area(a, pressure[a.Id]) : 0))
        {
            if (!rules.TryWork()) yield break;
            if (TacticalEncirclement.HoldsSeaRing(rules, source)) continue;
            foreach (var passenger in source.Units.Where(u => !u.Definition.IsNavy() && u.Active && u.Movement > 0)
                .OrderByDescending(u => board.PersistentPlanning ? TacticalEscortPriority.Need(u, pressure[source.Id]) : 0))
            {
                bool clusterDeparture = !source.Sea && board.LandingRegion?.ClusterAt(source.Id) is { } localCluster
                    && localCluster.DepartureLand.Contains(source.Id)
                    && TacticalLandingAccess.Resolve(board).Departure?.Normal(source.Id, TacticalUnitStrength.MaximumMovement(passenger)) == true;
                bool launchCandidate = !source.Sea && board.LandingRegion?.ClusterAt(source.Id)?.LaunchLand.Contains(source.Id) == true;
                if (!source.Sea && (source.Units.Length <= 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
                    || (board.GarrisonReserved ?? []).Contains(passenger.Key)
                    || !clusterDeparture && !launchCandidate && bypass < 0 && TacticalTransportPlanner.HasLandObjective(rules, source, passenger,
                        TacticalTransportPlanner.LandSearchHorizon(TacticalUnitStrength.MaximumMovement(passenger),
                            board.Policy.TransportLandSearchOffset)))) continue;
                var passengerCard = Transport(source, passenger);
                if (NeedsTransport(source, passenger) && passengerCard == null) continue;
                foreach (int entryId in source.Neighbors)
                {
                    if (!rules.TryWork()) yield break;
                    var entry = rules.ReadArea(entryId);
                    if (!source.Sea && !entry.Sea || !entry.Enabled || entry.Busy || entry.Spectator) continue;
                        if (source.Sea && !entry.Sea && !TacticalLandingBatches.HasRoom(board, entry)) continue;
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
                        if (board.PersistentPlanning && TacticalEscortPriority.CanOperateUnescorted(passenger, screen,
                            Math.Max(pressure[source.Id], pressure[entry.Id]))) continue;
                        if (screenSource.Id != entry.Id && (!screenSource.Sea && screenSource.Units.Length <= 1
                                && screenSource.StrategicValue >= board.Policy.GarrisonValueThreshold
                            || (board.GarrisonReserved ?? []).Contains(screen.Key))) continue;
                        if (!source.Sea && screenSource.Id == source.Id && source.Units.Length <= 2
                            && source.StrategicValue >= board.Policy.GarrisonValueThreshold) continue;
                        if (screenSource.Id != entry.Id && !screenSource.Sea
                            && TacticalPositioning.ContactEnemies(rules, screenSource).Length > 0) continue;
                        // The cover is already doing its job at the beach. A
                        // trailing convoy may join it; do not recall the cover
                        // offshore merely to form a new stack behind the front.
                        if (screenSource.Sea && entry.Sea
                            && board.LandingRegion?.ClusterAt(screenSource.Id) is { Faces.Length: > 0 } cluster
                            && cluster.FaceDepth[entry.Id] > cluster.FaceDepth[screenSource.Id]) continue;
                        if (board.Campaign?.LandingGoal is >= 0 && screenSource.Sea && entry.Sea
                            && board.Campaign.LandingDistance(entry.Id) > board.Campaign.LandingDistance(screenSource.Id)) continue;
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
                        if (source.Sea && !entry.Sea && !TacticalLandingBatches.HasRoom(board with { Areas = areas }, areas[entry.Id])) continue;
                        if (!projected.CanEnter(areas[entry.Id], protectedPassenger, board.Country, board.Alliance)) continue;
                        var routes = new TacticalSeaRoutes(projected, pressure);
                        int coverHp = (int)Math.Min(int.MaxValue, TacticalUnitStrength.Evaluate(screen).Durability);
                        if (board.Campaign?.LandingGoal is not >= 0 && entry.Sea && pressure[entry.Id] >= coverHp * .4) continue;
                        var mission = board.Campaign?.LandingGoal is >= 0
                            ? routes.FindLocked(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            : routes.FindPort(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            ?? routes.FindCampaign(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            ?? routes.FindBridgehead(areas[source.Id], protectedPassenger, entry.Id, coverHp)
                            ?? routes.Find(areas[source.Id], protectedPassenger, entry.Id, coverHp);
                        // The goal must be chosen before the screen captures it;
                        // otherwise a legal shared landing disappears from the
                        // hostile-goal set when only its first unit arrives.
                        if (board.Campaign?.LandingGoal is not >= 0 && !entry.Sea && source.Sea && entry.Owner != board.Country && entry.Units.Length == 0
                            && rules.Hostile(entry))
                            mission = new TacticalSeaRoutes.Route(entry.Id, entry.Id, 1, false);
                        if (board.Campaign?.LandingGoal is not >= 0 && entry.Sea && entry.Type == PORT && entry.Units.Length == 0 && (entry.Owner < 0 || rules.Hostile(entry)))
                            mission = new TacticalSeaRoutes.Route(entry.Id, entry.Id, 1, false);
                        if (board.Campaign?.LandingGoal is not >= 0 && entry.Sea && entry.Neighbors.Any(id => !areas[id].Sea && rules.Hostile(areas[id]))
                            && !source.Neighbors.Any(id => !areas[id].Sea && rules.Hostile(areas[id])))
                            mission = new TacticalSeaRoutes.Route(entry.Id, entry.Id, 1, false);
                        if (rules.Exhausted) yield break;
                        if (!mission.HasValue || mission.Value.First != entry.Id
                            || mission.Value.Friendly && (board.LandingRegion?.Selected is not null
                                || !areas[mission.Value.Landing].Neighbors
                                    .Any(id => !areas[id].Sea && rules.Hostile(areas[id])))) continue;
                        int actualBypass = !source.Sea ? TacticalLandingAccess.BypassTarget(board, mission.Value.Landing, source.Id) : -1;
                        if (!source.Sea && board.AdaptivePlanning && actualBypass < 0
                            && (!clusterDeparture || !TacticalLandingAccess.Resolve(board).Departure.NormalTarget(source.Id, mission.Value.Landing))) continue;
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
                                if (board.AdaptivePlanning && !entry.Sea && (orders.Count(c => c.Action == AiAction.Move
                                    && board.Areas[c.Source].Sea && c.Destination == entry.Id) >= board.Policy.LandingBatchSize
                                    || !TacticalLandingBatches.HasRoom(board with { Areas = areas }, cohort))) break;
                                if (!follower.Active || follower.Movement <= 0
                                    || !projected.CanEnter(cohort, follower, board.Country, board.Alliance))
                                { completeGroup = false; break; }
                                cohort = cohort with { Units = cohort.Units.Append(follower).ToArray() };
                                orders.Add(new(AiAction.Move, source.Id, entry.Id, follower.Key, entry.Id));
                            }
                        }
                        if (!completeGroup) continue;
                        orders.Add(new(AiAction.Front, entry.Id, entry.Id, screen.Key));
                        double score = TacticalPreferences.ScreeningValue(coverHp, passenger.Hp, entry.Sea, mission.Value.Steps,
                            purchases.Sum(c => c.Money + c.Industry * 2) * board.Policy.CostWeight);
                        if (source.Sea && screenSource.Id == source.Id) score += 100;
                        if (board.Maritime?.Active == true) score += 120;
                        if (board.PersistentPlanning) score += TacticalEscortPriority.Need(passenger, pressure[source.Id]) * 20;
                        double willingness = source.Sea || !board.AdaptivePlanning || actualBypass >= 0 ? 1
                            : TacticalLandingAccess.Resolve(board).Departure.NormalLikelihood(source.Id, TacticalUnitStrength.MaximumMovement(passenger));
                        score *= willingness;
                        if (score <= 0) continue;
                        if (actualBypass >= 0)
                            orders = orders.Select(c => c.Embarkation ? c with { LandingBypassTarget = actualBypass } : c).ToList();
                        orders = orders.Select(c => c.Embarkation ? c with { LandingObjective = mission.Value.Landing } : c).ToList();
                        var first = orders[0];
                        var firstUnit = board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey);
                        yield return new(first.Action, first.Source, first.Target, firstUnit.Slot, first.UnitKey, score,
                            "mobile screen leads a coordinated sea crossing / landing", first.Card,
                            Destination: first.Destination, Sequence: new(orders),
                            MaritimePriority: board.Maritime?.Active == true && willingness >= 1);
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

    internal static IEnumerable<TacticalProposal> FilterGroups(IEnumerable<TacticalProposal> proposals, TacticalSnapshot board,
        TacticalFireSupportPlanner support = null, double[] pressure = null) =>
        TacticalPlanConstraints.KeepScreenGroups(proposals, board, support, pressure);
}
