namespace WC2.AI;

/// <summary>Compare coastal access packages using ordinary moves and purchases.
/// Long sea voyages submit one real step per turn; no future income or ownership
/// is assumed by execution. The final port step can immediately purchase a ship.</summary>
internal sealed class TacticalExpeditionPlanner(TacticalSnapshot board, double[] pressure, CancellationToken token)
{
    private readonly TacticalRules rules = new(board, token, board.Policy.PlanningNodes / 4);
    private readonly TacticalOverseasSupport overseas = new(board, token);
    private readonly TacticalAirbornePlanner airborne = new(board, pressure, token);

    internal IEnumerable<TacticalProposal> Plan(AiBudgetState budget)
    {
        if (!board.PostAttackPlanning) yield break;
        var routes = new TacticalSeaRoutes(rules, pressure);
        var reserved = (board.GarrisonReserved ?? []).ToHashSet();
        foreach (var source in board.Areas.Where(a => a.Owner == board.Country && a.Enabled && !a.Busy))
        {
            if (!rules.TryWork()) yield break;
            // A passenger already holding a port should finish the naval foothold
            // before the generic landing planner sends it somewhere else.
            if (source.Sea && source.Type == PORT && source.Units.Any(u => !u.Definition.IsNavy())
                && !source.Units.Any(u => u.Definition.IsNavy()) && Ship(source.Id, null, budget) is { } ready
                && (rules.Targets(source.Id, ready.Recruit).Any(id => rules.Hostile(rules.ReadArea(id))
                    && rules.ReadArea(id).Units.Length > 0)
                    || source.Units.Where(u => !u.Definition.IsNavy()).Any(u => routes.FindPort(source, u).HasValue
                        || routes.Find(source, u) is { Friendly: false })))
                yield return new(AiAction.Card, source.Id, source.Id, 0, -1, 190 + ShipValue(ready),
                    "commission navy at captured transport port", ready);
            if (!source.Sea && TacticalFrontline.Contact(board, source)
                || TacticalEncirclement.HoldsSeaRing(rules, source)) continue;
            foreach (var unit in source.Units.Where(u => !u.Definition.IsNavy() && u.Active && u.Movement > 0))
            {
                if (!rules.TryWork()) yield break;
                if (!source.Sea && reserved.Contains(unit.Key)) continue;
                bool carrier = (unit.Cards & (1 << (int)CARRIER)) != 0;
                var transport = carrier ? null : (board.TransportCards ?? []).Concat(board.Cards)
                    .FirstOrDefault(c => c.Area == source.Id && c.UnitKey == unit.Key && c.Buff == (int)CARRIER);
                if (!carrier && (transport == null || source.Sea)) continue;
                bool clusterDeparture = !source.Sea && board.LandingRegion?.ClusterAt(source.Id) is { } localCluster
                    && localCluster.DepartureLand.Contains(source.Id)
                    && TacticalLandingAccess.Resolve(board).Departure?.Normal(source.Id, TacticalUnitStrength.MaximumMovement(unit)) == true;
                if (!source.Sea && board.AdaptivePlanning && TacticalLandingAccess.Resolve(board).Departure?.Normal(source.Id,
                    TacticalUnitStrength.MaximumMovement(unit)) != true) continue;
                if (!source.Sea && !clusterDeparture && TacticalTransportPlanner.HasLandObjective(rules, source, unit,
                    TacticalTransportPlanner.LandSearchHorizon(TacticalUnitStrength.MaximumMovement(unit),
                        board.Policy.TransportLandSearchOffset))) continue;
                var route = routes.FindPort(source, unit);
                if (route is not { } portRoute || transport != null && !Allows(budget, transport)) continue;
                var ship = Ship(portRoute.Landing, transport, budget);
                if (rules.Exhausted) yield break;
                var commands = new List<TacticalCommand>();
                if (transport != null) commands.Add(new(AiAction.Card, source.Id, source.Id, unit.Key, Card: transport));
                commands.Add(new(AiAction.Move, source.Id, portRoute.First, unit.Key, portRoute.First, Embarkation: !source.Sea,
                    LandingObjective: portRoute.Landing));
                if (portRoute.First == portRoute.Landing && ship != null)
                    commands.Add(new(AiAction.Card, portRoute.Landing, portRoute.Landing, -1, Card: ship));
                double score = TacticalPreferences.PortAccessValue(ship == null ? 0 : ShipValue(ship), ship != null,
                    board.Areas[portRoute.Landing].StrategicValue, portRoute.Steps, pressure[portRoute.First],
                    transport == null ? 0 : (transport.Money + transport.Industry * 2) * board.Policy.CostWeight);
                if (score <= 0) continue;
                var first = commands[0];
                yield return new(first.Action, first.Source, first.Target, unit.Slot, unit.Key, score,
                    "transport seize port and establish naval foothold", transport,
                    Destination: portRoute.First, Sequence: new(commands));
            }
        }
        var baseWork = new TacticalWorkBudget(Math.Max(128, board.Policy.PlanningNodes / 2));
        foreach (var site in (board.Expeditions?.Ground ?? new()).OrderByDescending(p => board.Areas[p.Key].StrategicValue).ThenBy(p => p.Key))
        foreach (var source in board.Areas[site.Key].Neighbors.Append(site.Key).Distinct().Select(id => board.Areas[id])
            .Where(a => a.Owner == board.Country && a.Enabled && !a.Busy && (!a.Sea || board.PersistentPlanning)))
        foreach (var unit in source.Units.Where(u => !u.Definition.IsNavy()
            && (source.Id == site.Key || u.Active && u.Movement > 0)))
        {
            if (baseWork.Exhausted) break;
            if (source.Id != site.Key && !source.Sea && (source.Units.Length <= 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
                || reserved.Contains(unit.Key))) continue;
            if (TacticalForwardBasePlanner.Capture(board, source, unit, site.Value, pressure, budget, token, baseWork) is { } expansion)
                yield return expansion;
        }
        var airportPlanners = new Dictionary<TacticalCard, TacticalExpeditionPlanner>();
        foreach (var option in board.Expeditions?.Airports ?? [])
        {
            if (!rules.TryWork()) yield break;
            var build = option.Build;
            var operation = option.Operation;
            if (!Allows(budget, build, operation)) continue;
            if (!overseas.Targets(build.Area).Any(a => a.Id == operation.Area)) continue;
            if (!airportPlanners.TryGetValue(build, out var airPlanner))
            {
                var remaining = board with { Money = board.Money - build.Money, Industry = board.Industry - build.Industry };
                airportPlanners.Add(build, airPlanner = new(remaining, pressure, token));
            }
            var deployment = operation.Deployment != null ? airPlanner.Deployment(operation, budget) : null;
            double value = deployment?.Score ?? (operation.Strike == null ? 0
                : TacticalStrikePlanner.Score(operation, board.Areas[operation.Area], rules) * 1.2
                    - (operation.Money + operation.Industry * 2) * board.Policy.CostWeight * budget.Pressure(operation, board.Policy));
            value -= (build.Money + build.Industry * 2) * board.Policy.CostWeight * budget.Pressure(build, board.Policy);
            if (value <= 0) continue;
            var orders = new List<TacticalCommand> { new(AiAction.Card, build.Area, build.Area, -1, Card: build) };
            orders.AddRange(deployment?.Sequence.Commands ?? [new(AiAction.Card, operation.Area, operation.Area, -1, Card: operation)]);
            yield return new(AiAction.Card, build.Area, build.Area, 0, -1, value,
                "build airfield for verified overseas operation", build, Sequence: new(orders), FootholdTarget: deployment?.FootholdTarget ?? -1);
        }
    }

    /// <summary>A landing can bring an immediately affordable local recruit.
    /// Both purchases remain independently checked when the batch executes.</summary>
    internal TacticalProposal Deployment(TacticalCard card, AiBudgetState budget)
    {
        if (card.Deployment == null || !Allows(budget, card)) return null;
        double cost = (card.Money + card.Industry * 2) * board.Policy.CostWeight * budget.Pressure(card, board.Policy);
        double value = airborne.Value(card) - cost;
        var commands = new List<TacticalCommand> { new(AiAction.Card, card.Area, card.Area, -1, Card: card) };
        if (board.PostAttackPlanning && card.LandingRecruitments != null)
        {
            var target = board.Areas[card.Area];
            var areas = (TacticalArea[])board.Areas.Clone();
            areas[target.Id] = target with { Owner = board.Country, Alliance = board.Alliance,
                Units = target.Units.Append(card.Recruit with { Key = -2, Slot = target.Units.Length }).ToArray() };
            var projected = board with { Areas = areas };
            var procurement = new TacticalProcurement(projected, pressure, token);
            var recruit = Drafts(card.Area, card.LandingRecruitments).Where(c => Allows(budget, card, c))
                .Select(c => (Card: c, Gain: procurement.RecruitValue(c)
                    - (c.Money + c.Industry * 2) * board.Policy.CostWeight * budget.Pressure(c, board.Policy)))
                .OrderByDescending(p => p.Gain).ThenBy(p => p.Card.Id).FirstOrDefault();
            if (recruit.Card != null && recruit.Gain > 0)
            {
                double supportedLanding = airborne.Value(card, recruit.Card.Recruit);
                double supported = supportedLanding - cost + recruit.Gain;
                if (supportedLanding > 0 && supported > Math.Max(0, value))
                {
                    value = supported;
                    commands.Add(new(AiAction.Card, target.Id, target.Id, -1, Card: recruit.Card));
                }
            }
        }
        var forwardBase = TacticalForwardBasePlanner.Airborne(board, card, pressure, budget, token);
        if (forwardBase != null && forwardBase.Score > Math.Max(0, value)) return forwardBase;
        return value > 0 ? new(AiAction.Card, card.Area, card.Area, 0, -1, value,
            commands.Count > 1 ? "airborne foothold with immediate local reinforcement" : "remote deployment for access / encirclement / isolated defence",
            card, Sequence: new(commands), FootholdTarget: board.PersistentPlanning && card.Deployment.Capture
                && board.Areas[card.Area].Owner != board.Country ? card.Area : -1) : null;
    }


    private TacticalCard Ship(int port, TacticalCard transport, AiBudgetState budget)
    {
        if (board.Expeditions == null || !board.Expeditions.Ports.TryGetValue(port, out var choices)) return null;
        return Drafts(port, choices).Where(c => c.Recruit.Definition.IsNavy()
                && Allows(budget, transport == null ? [c] : [transport, c]))
            .OrderByDescending(ShipValue).ThenBy(c => c.Id).FirstOrDefault();
    }

    private double ShipValue(TacticalCard ship)
    {
        return TacticalPreferences.ShipValue(ship.Recruit, ship.Money, ship.Industry,
            board.Money + board.Industry * 2d, board.Policy);
    }

    private static IEnumerable<TacticalCard> Drafts(int area, TacticalRecruitmentOptions options) =>
        options.Choices.Where(c => c.Recruit != null).Select(c => new TacticalCard(c.CardId, area, 0, -1,
            AiSpend.Reinforcement, c.Money, c.Industry, c.ArmyId, c.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: c.Recruit));

    private bool Allows(AiBudgetState budget, params TacticalCard[] cards)
    {
        var remaining = board;
        foreach (var card in cards)
        {
            if (!budget.Allows(card, remaining, board.PersistentPlanning)) return false;
            remaining = remaining with { Money = remaining.Money - card.Money, Industry = remaining.Industry - card.Industry };
        }
        return true;
    }
}
