namespace WC2.AI;

/// <summary>Build and act locally until the first land ring is secured. Uses
/// native production previews and the shared newborn action evaluator.</summary>
internal static class TacticalBridgeheadPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.Campaign == null || board.Policy.BridgeheadExpansionPreference <= 0) yield break;
        var rules = new TacticalRules(board, token, board.Policy.BridgeheadPlanningNodes);
        foreach (var operation in board.Campaign.Bridgeheads.Where(o => o.RingSecuredTurn < 0))
        {
            var ring = (operation.ExpansionRing ?? []).Append(operation.Target).ToHashSet();
            var anchor = board.Areas[operation.Target];
            foreach (var source in board.Areas.Where(a => ring.Contains(a.Id) && a.Owner == board.Country && !a.Busy))
                foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()))
                {
                    var action = TacticalForwardBasePlanner.FreshAction(rules, source.Id, unit, ring);
                    if (action.Orders.Length == 0) continue;
                    var first = action.Orders[0];
                    yield return new(first.Action, first.Source, first.Target, unit.Slot, unit.Key, action.Value * board.Policy.BridgeheadExpansionPreference,
                        "expand the landed bridgehead ring", Destination: first.Destination,
                        Sequence: new(action.Orders), OperationPriority: 2);
                }
            if (board.Expeditions?.Ground?.TryGetValue(anchor.Id, out var options) != true) continue;
            foreach (var option in TacticalProductionOptions.MinimalRecruitChains(options).Where(o => o.Site == anchor.Id && o.MoveDestination == anchor.Id))
                foreach (var choice in option.Recruits.Choices.Where(c => c.Recruit != null && !c.Recruit.Definition.IsNavy()))
                {
                    if (!rules.TryWork()) yield break;
                    const long key = -3100000;
                    var draft = new TacticalCard(choice.CardId, anchor.Id, 0, -1, AiSpend.Reinforcement,
                        choice.Money, choice.Industry, choice.ArmyId, choice.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: choice.Recruit);
                    var orders = option.Builds.Select(c => new TacticalCommand(AiAction.Card, anchor.Id, anchor.Id, -1, Card: c)).ToList();
                    orders.Add(new(AiAction.Card, anchor.Id, anchor.Id, -1, Card: draft, ProducesUnitKey: key));
                    var treasury = board;
                    bool affordable = true;
                    foreach (var order in orders)
                    {
                        if (!budget.Allows(order.Card, treasury, true)) { affordable = false; break; }
                        treasury = treasury with { Money = treasury.Money - order.Card.Money, Industry = treasury.Industry - order.Card.Industry };
                    }
                    if (!affordable) continue;
                    var first = orders[0];
                    var proposal = new TacticalProposal(first.Action, anchor.Id, anchor.Id, 0, -1, 0,
                        "build recruit and expand bridgehead", first.Card, Sequence: new(orders), OperationPriority: 2);
                    var projected = TacticalProposalProjection.Apply(board, proposal, rules);
                    if (projected == null) continue;
                    var newborn = projected.Areas[anchor.Id].Units.First(u => u.Key == key);
                    var action = TacticalForwardBasePlanner.FreshAction(rules.Project(projected), anchor.Id, newborn, ring);
                    bool needsHoldingForce = anchor.Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy()) < 2
                        || TacticalGarrison.NearbyThreat(board, anchor) > anchor.Units.Sum(TacticalUnitStrength.EvaluatePower);
                    if (action.Orders.Length == 0 && !needsHoldingForce) continue;
                    double cost = orders.Sum(c => c.Card.Money + c.Card.Industry * 2d) * board.Policy.CostWeight;
                    double value = action.Value + TacticalUnitStrength.EvaluatePower(newborn) - cost;
                    if (value <= 0) continue;
                    yield return proposal with { Score = value * board.Policy.BridgeheadExpansionPreference,
                        Sequence = new(orders.Concat(action.Orders)) };
                }
        }
    }
}
