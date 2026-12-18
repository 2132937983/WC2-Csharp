namespace WC2.AI;

internal static class TacticalCoastalDefensePlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.Campaign == null) yield break;
        if (board.Campaign.SeaControl != null)
        {
            foreach (var proposal in TacticalSeaControlPlanner.Plan(board, budget, token)) yield return proposal;
            yield break;
        }
        var rules = new TacticalRules(board, token, board.Policy.CoastalDefensePlanningNodes);
        var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
        foreach (var operation in board.Campaign.CoastalDefense)
        {
            var distance = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
            var queue = new Queue<int>(); distance[operation.Target] = 0; queue.Enqueue(operation.Target);
            while (queue.TryDequeue(out int id))
            {
                if (!rules.TryWork()) yield break;
                if (distance[id] >= board.Policy.CoastalDefenseRadius) continue;
                foreach (int next in incoming[id])
                {
                    var area = board.Areas[next];
                    if (!area.Enabled || !area.Sea || area.Spectator || distance[next] != int.MaxValue) continue;
                    distance[next] = distance[id] + 1; queue.Enqueue(next);
                }
            }
            double required = board.Areas[operation.ThreatArea].Units.Sum(TacticalUnitStrength.EvaluatePower)
                * board.Policy.CoastalDefenseStrengthRatio;
            double present = board.Areas.Where(a => a.Owner == board.Country && distance[a.Id] <= 1)
                .Sum(a => a.Units.Where(u => u.Definition.IsNavy()).Sum(TacticalUnitStrength.EvaluatePower));
            if (present >= required) continue;
            foreach (var source in board.Areas.Where(a => a.Owner == board.Country && a.Sea && !a.Busy && distance[a.Id] > 1))
            {
                // A sea stack containing passengers already has an escort job.
                if (source.Units.Any(u => !u.Definition.IsNavy())) continue;
                foreach (var unit in source.Units.Where(u => u.Definition.IsNavy() && u.Active && u.Movement > 0))
                {
                    var reachable = rules.Reachable(source, unit);
                    int destination = reachable.Keys.Where(id => board.Areas[id].Sea && distance[id] < distance[source.Id])
                        .OrderBy(id => distance[id]).ThenBy(id => id).FirstOrDefault(-1);
                    if (destination < 0 || destination == source.Id) continue;
                    yield return new(AiAction.Move, source.Id, reachable[destination].First, unit.Slot, unit.Key,
                        (TacticalUnitStrength.EvaluatePower(unit) + 30) * board.Policy.CoastalDefensePreference,
                        "intercept the offshore threat before it reaches our coast", Destination: destination, OperationPriority: 1);
                }
            }
            foreach (var card in board.Cards.Where(c => c.Recruit?.Definition.IsNavy() == true
                && board.Areas[c.Area].Owner == board.Country && distance[c.Area] < int.MaxValue))
            {
                if (!rules.TryWork()) yield break;
                if (!budget.Allows(card, board, true)) continue;
                double value = TacticalUnitStrength.EvaluatePower(card.Recruit)
                    - (card.Money + card.Industry * 2d) * board.Policy.CostWeight;
                if (value <= 0) continue;
                yield return new(AiAction.Card, card.Area, card.Area, card.Slot, -1,
                    value * board.Policy.CoastalDefensePreference, "recruit coastal interception navy", card, OperationPriority: 1);
            }
        }
    }
}
