namespace WC2.AI;

/// <summary>Clear an overdue hostile sea obstruction using real attack/range
/// rules, or recruit useful support. Friendly cells never enter this planner.</summary>
internal static class TacticalLandingBreakthroughPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        if (board.Campaign?.Landing is not { RequiresBreakthrough: true, RouteBlocker: >= 0 } operation) yield break;
        var rules = new TacticalRules(board, token, board.Policy.LandingRoutePlanningNodes);
        var target = board.Areas[operation.RouteBlocker];
        if (!rules.Hostile(target) || target.Units.Length == 0) yield break;
        foreach (var source in board.Areas.Where(a => a.Enabled && a.Sea && !a.Busy && a.Owner == board.Country))
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0))
            {
                if (!rules.TryWork()) yield break;
                if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, unit.Movement)) continue;
                if (!rules.Targets(source.Id, unit).Contains(target.Id)) continue;
                var forecast = rules.Forecast(source, target, unit, target.Units[0]);
                if (forecast.Damage <= 0) continue;
                double score = TacticalCombatPlanner.HitUtility(board, rules, source, target, unit, forecast);
                // Breaking a deadline permits an exchange; it does not turn
                // zero-output attacks into useful work or skip real damage.
                if (score + forecast.Damage <= 0) continue;
                yield return new(AiAction.Attack, source.Id, target.Id, unit.Slot, unit.Key,
                    score + forecast.Damage, "clear the overdue landing sea route", OperationPriority: 3);
            }
        foreach (var card in board.Cards.Where(c => c.Recruit != null && c.Recruit.Definition.IsNavy()))
        {
            if (!rules.TryWork()) yield break;
            if (!budget.Allows(card, board, true)) continue;
            double output = 0;
            foreach (int id in rules.FiringOrigins(target.Id, card.Recruit).Where(id => board.Areas[id].Sea))
            {
                if (!rules.TryWork()) yield break;
                output = Math.Max(output, rules.Forecast(board.Areas[id], target, card.Recruit, target.Units[0]).Damage);
            }
            if (output <= 0) continue;
            double value = output * 3 + TacticalUnitStrength.EvaluatePower(card.Recruit)
                - (card.Money + card.Industry * 2d) * board.Policy.CostWeight;
            if (value > 0) yield return new(AiAction.Card, card.Area, card.Area, card.Slot, -1, value,
                "reinforce naval fire to clear the landing route", card, OperationPriority: 2);
        }
    }
}
