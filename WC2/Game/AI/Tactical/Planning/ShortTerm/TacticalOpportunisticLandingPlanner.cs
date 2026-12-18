namespace WC2.AI;

/// <summary>Actual adjacent vacant shores compete before more offshore waiting.
/// Project the arriving group and optional native development package together.</summary>
internal static class TacticalOpportunisticLandingPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, double[] pressure,
        AiBudgetState budget, CancellationToken token)
    {
        if (!board.AdaptivePlanning || !board.PersistentPlanning)
            yield break;
        var rules = new TacticalRules(board, token, board.Policy.LandingRoutePlanningNodes);
        foreach (var source in board.Areas.Where(a => a.Enabled && a.Sea && !a.Busy && !a.Spectator && a.Owner == board.Country))
            foreach (int id in source.Neighbors.OrderByDescending(id => board.Areas[id].StrategicValue).ThenBy(id => id))
            {
                if (!rules.TryWork())
                    yield break;
                var shore = rules.ReadArea(id);
                bool reinforcing = shore.Owner == board.Country && board.Campaign?.Footholds.Any(o => o.Target == id) == true;
                if (!shore.Enabled || shore.Sea || shore.Busy || shore.Spectator || !TacticalLandingBatches.HasRoom(board, shore)
                    || !reinforcing && (shore.Units.Length > 0 || shore.Owner == board.Country || shore.Owner >= 0 && shore.Alliance == board.Alliance))
                    continue;
                var troops = source.Units.Where(u => !u.Definition.IsNavy() && u.Hp > 0 && u.Active && u.Movement > 0
                    && !TacticalAmphibiousRoles.PreferStandoff(u)).OrderByDescending(u => u.Hp).ThenBy(u => u.Key).ToArray();
                var current = board;
                var orders = new List<TacticalCommand>();
                foreach (var unit in troops)
                {
                    if (orders.Count >= board.Policy.LandingBatchSize || !TacticalLandingBatches.HasRoom(current, current.Areas[id]))
                        break;
                    if (!TacticalLandingBatches.CanLeaveSea(current, current.Areas[source.Id], unit.Key))
                        continue;
                    var command = new TacticalCommand(AiAction.Move, source.Id, id, unit.Key, id);
                    var proposal = new TacticalProposal(AiAction.Move, source.Id, id, unit.Slot, unit.Key, 1,
                        "opportunistic shore entry", Destination: id, Sequence: new([command]));
                    var projected = TacticalProposalProjection.Apply(current, proposal, rules.Project(current));
                    if (projected == null)
                        continue;
                    orders.Add(command);
                    current = projected;
                }
                if (orders.Count == 0)
                    continue;
                var lead = current.Areas[id].Units[0];
                var risk = TacticalOccupation.Assess(rules.Project(current), current.Areas[id], current.Areas[id], lead);
                if (!risk.Complete || risk.Damage >= current.Areas[id].Units.Sum(u => u.Hp) * board.Policy.AdvanceLossTolerance)
                    continue;
                double score = board.Policy.OpportunisticLandingPreference + Math.Min(80, shore.StrategicValue * .3)
                    - risk.Damage / Math.Max(1, current.Areas[id].Units.Sum(u => u.Hp)) * 80;
                var options = board.Expeditions?.Ground?.GetValueOrDefault(id) ?? board.LocalProductionSites?.GetValueOrDefault(id);
                if (options != null)
                {
                    var development = TacticalForwardBasePlanner.Capture(current, current.Areas[id], lead, options,
                        pressure, budget, token, new TacticalWorkBudget(Math.Max(128, board.Policy.LandingRoutePlanningNodes / 2)));
                    if (development?.Sequence != null)
                    {
                        orders.AddRange(development.Sequence.Commands);
                        score += Math.Min(120, Math.Max(0, development.Score));
                    }
                }
                var first = orders[0];
                yield return new(AiAction.Move, source.Id, id, troops.First(u => u.Key == first.UnitKey).Slot, first.UnitKey,
                    score, "land on an available shore and establish a local development base", Destination: id,
                    Sequence: new(orders), OperationPriority: 3, FootholdTarget: id);
            }
    }
}
