namespace WC2.AI;

/// <summary>Commit available coastal troops together when aggregate reachable
/// enemy coalition income permits an overseas campaign. Every entry uses projected capacity,
/// ordinary transport purchases and one real sea step; no free AP or income.</summary>
internal static class TacticalMaritimeOffensive
{
    internal static TacticalProposal Plan(TacticalRules rules, double[] pressure, AiBudgetState budget)
    {
        var board = rules.Snapshot;
        bool reinforceBridgehead = board.Maritime?.Coasts.Count > 0 && board.Campaign?.Footholds.Any() == true;
        if (board.Maritime?.Active != true && board.Campaign?.LandingGoal is not >= 0 && !reinforceBridgehead
            && board.LandingRegion?.Clusters?.Any(c => c.Faces.Length > 0) != true)
            return null;
        var areas = (TacticalArea[])board.Areas.Clone();
        var routes = new TacticalSeaRoutes(rules, pressure);
        var orders = new List<TacticalCommand>();
        var remaining = board;
        var reserved = (board.GarrisonReserved ?? []).ToHashSet();
        var landed = new Dictionary<int, int>();
        foreach (var source in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country
            && (a.Sea || board.Maritime?.Coasts.ContainsKey(a.Id) == true)).OrderByDescending(a => a.Sea).ThenBy(a => a.Id))
        {
            // Coasts also contains safe homeland assembly points after a
            // bridgehead creates the first land front. Keep feeding that front;
            // Assess still requires the coalition income threshold for Coasts.
            // A committed beach is a shared destination, not a single-wave lock.
            // Existing passengers must not strand the remaining army ashore;
            // real budgets, garrisons and projected sea capacity bound reinforcements.
            if (TacticalEncirclement.HoldsSeaRing(rules, source))
                continue;
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                .Where(u => !TacticalAmphibiousRoles.FireSupport(u))
                .OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).ThenBy(u => u.Key))
            {
                if (!rules.TryWork() || orders.Count >= 254)
                    return Proposal();
                var current = areas[source.Id];
                // A sea stack with a ready escort and multiple assault units is
                // owned by the convoy planner. Do not let the independent
                // maritime mobilizer peel off a heavy tank while the convoy
                // takes another passenger to a port or beach.
                if (source.Sea && source.Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy()
                        && !TacticalAmphibiousRoles.FireSupport(u)) > 1
                    && source.Units.Any(u => u.Hp > 0 && u.Definition.IsNavy()
                        && u.Active && u.Movement > 0))
                    continue;
                if (!source.Sea && (reserved.Contains(unit.Key) || current.Units.Length <= 1
                    && source.StrategicValue >= board.Policy.GarrisonValueThreshold))
                    continue;
                bool carrier = (unit.Cards & (1 << (int)CARRIER)) != 0;
                var card = carrier || source.Sea ? null : (board.TransportCards ?? []).Concat(board.Cards)
                    .FirstOrDefault(c => c.UnitKey == unit.Key && c.Area == source.Id && c.Buff == (int)CARRIER);
                if (!source.Sea && !carrier && (card == null || !budget.Allows(card, remaining, true)))
                    continue;
                TacticalSeaRoutes.Route? route = null;
                foreach (int entry in source.Neighbors)
                {
                    var target = areas[entry];
                    if (source.Sea && !target.Sea && board.AdaptivePlanning
                        && (landed.GetValueOrDefault(entry) >= board.Policy.LandingBatchSize
                            || !TacticalLandingBatches.HasRoom(remaining, target)
                            || !TacticalLandingBatches.CanLeaveSea(board, current, unit.Key)))
                        continue;
                    if (!source.Sea && !target.Sea || !rules.Project(board with
                    {
                        Areas = areas
                    })
                        .CanEnter(target, unit with
                        {
                            Cards = unit.Cards | (1 << (int)CARRIER)
                        }, board.Country, board.Alliance))
                        continue;
                    var candidate = reinforceBridgehead && board.Campaign?.LandingGoal is not >= 0
                        ? routes.FindBridgehead(source, unit, entry) ?? routes.FindCampaign(source, unit, entry)
                        : routes.FindCampaign(source, unit, entry);
                    if (candidate.HasValue && (!route.HasValue || candidate.Value.Steps < route.Value.Steps))
                        route = candidate;
                }
                if (rules.Exhausted)
                    return Proposal();
                if (route is not { } chosen)
                    continue;
                if (source.Sea && !areas[chosen.First].Sea)
                    landed[chosen.First] = landed.GetValueOrDefault(chosen.First) + 1;
                int bypass = TacticalLandingAccess.BypassTarget(board, board.Campaign?.LandingGoal is >= 0
                    ? board.Campaign.LandingGoal : chosen.Landing, source.Id);
                bool clusterDeparture = !source.Sea && board.LandingRegion?.ClusterAt(source.Id) is { } localCluster
                    && localCluster.DepartureLand.Contains(source.Id)
                    && TacticalLandingAccess.Resolve(board).Departure?.Normal(source.Id, TacticalUnitStrength.MaximumMovement(unit)) == true
                    && TacticalLandingAccess.Resolve(board).Departure.NormalTarget(source.Id, chosen.Landing);
                if (!source.Sea && board.AdaptivePlanning && !clusterDeparture && bypass < 0) continue;
                if (!source.Sea && !clusterDeparture && bypass < 0 && TacticalTransportPlanner.HasLandObjective(rules, source, unit,
                    TacticalTransportPlanner.LandSearchHorizon(TacticalUnitStrength.MaximumMovement(unit),
                        board.Policy.TransportLandSearchOffset)) && board.Maritime?.Active != true)
                    continue;
                if (card != null)
                {
                    orders.Add(new(AiAction.Card, source.Id, source.Id, unit.Key, Card: card));
                    remaining = remaining with
                    {
                        Money = remaining.Money - card.Money,
                        Industry = remaining.Industry - card.Industry
                    };
                }
                orders.Add(new(AiAction.Move, source.Id, chosen.First, unit.Key, chosen.First, Embarkation: !source.Sea,
                    LandingBypassTarget: bypass, LandingObjective: chosen.Landing));
                areas[source.Id] = current with
                {
                    Units = current.Units.Where(u => u.Key != unit.Key).ToArray()
                };
                var destination = areas[chosen.First];
                areas[chosen.First] = destination with
                {
                    Owner = board.Country,
                    Alliance = board.Alliance,
                    Units = destination.Units.Append(unit with
                    {
                        Movement = 0,
                        Cards = unit.Cards | (1 << (int)CARRIER)
                    }).ToArray()
                };
            }
        }
        return Proposal();

        TacticalProposal Proposal()
        {
            if (orders.Count == 0)
                return null;
            var first = orders[0];
            var actor = board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey);
            var departures = orders.Where(c => c.Embarkation).ToArray();
            var access = TacticalLandingAccess.Resolve(board);
            double willingness = departures.Length == 0 ? 1 : departures.Average(c => c.LandingBypassTarget >= 0 ? 1
                : access.Departure?.NormalLikelihood(c.Source) ?? 1);
            bool islandCommitment = departures.All(c => access.Departure?.NormalLikelihood(c.Source) is >= 1);
            return new(first.Action, first.Source, first.Target, actor.Slot, actor.Key,
                TacticalPreferences.MobilizationValue(orders.Count(c => c.Action == AiAction.Move)) * willingness,
                "income-backed overseas mobilization", first.Card, Destination: first.Destination, Sequence: new(orders),
                MaritimePriority: !board.AdaptivePlanning || islandCommitment,
                OperationPriority: islandCommitment && board.LandingRegion?.Clusters?.Any(c => c.Faces.Length > 0) == true ? 2 : 0);
        }
    }
}
