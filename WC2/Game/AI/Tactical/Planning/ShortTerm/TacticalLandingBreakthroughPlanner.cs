namespace WC2.AI;

/// <summary>Clear the next enemy on a selected cluster route. The legacy
/// overdue-goal entry remains only when no cluster route exists.</summary>
internal static class TacticalLandingBreakthroughPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        var routeTargets = (board.LandingRegion?.Clusters ?? []).SelectMany(cluster => RouteStarts(board, cluster)
            .Select(id => (Cluster: cluster, Target: FirstBlocker(board, cluster, id))))
            .Where(p => p.Target >= 0).GroupBy(p => p.Target)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Cluster).Distinct()
                .SelectMany(c => c.Sea.Concat(c.DepartureLand).Concat(c.LaunchLand)).Distinct().ToArray());
        var selected = routeTargets.Keys.Order().ToArray();
        if (selected.Length == 0 && board.LandingRegion?.Clusters?.Length is not > 0
            && board.Campaign?.Landing is { RequiresBreakthrough: true, RouteBlocker: >= 0 } operation)
            selected = [operation.RouteBlocker];
        foreach (int blocker in selected)
        {
            int quota = Math.Max(128, board.Policy.LandingRoutePlanningNodes / selected.Length);
            var rules = new TacticalRules(board, token, quota);
            var target = board.Areas[blocker];
            if (!rules.Hostile(target) || target.Units.Length == 0) continue;
            if (routeTargets.TryGetValue(blocker, out var sources) && board.Policy.CombatDepth > 0
                && TacticalCombatPlanner.Focus(board, sources, blocker, budget, quota, token) is { } coordinated)
            {
                yield return coordinated;
            }
            foreach (var proposal in DirectFireAndRecruitment(board, budget, rules, target)) yield return proposal;
        }
    }

    private static IEnumerable<int> RouteStarts(TacticalSnapshot board, TacticalLandingCluster cluster) =>
        cluster.Sea.Where(id => board.Areas[id].Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()))
            .Concat(cluster.DepartureLand.Concat(cluster.LaunchLand)
                .Where(id => board.Areas[id].Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy()))
                .SelectMany(id => board.Areas[id].Neighbors)
                .Where(id => board.Areas[id].Sea && cluster.NextStep(id) >= 0)).Distinct();

    private static int FirstBlocker(TacticalSnapshot board, TacticalLandingCluster cluster, int start) =>
        cluster.Route(start).FirstOrDefault(id => board.Areas[id].Owner >= 0
            && board.Areas[id].Alliance != board.Alliance && board.Areas[id].Units.Any(u => u.Hp > 0), -1);

    internal static bool ClearsRoute(TacticalSnapshot board, int source, int target) =>
        (board.LandingRegion?.Clusters ?? []).Any(c =>
            (c.Sea.Contains(source) || c.DepartureLand.Contains(source) || c.LaunchLand.Contains(source))
            && RouteStarts(board, c).Any(start => FirstBlocker(board, c, start) == target));

    private static IEnumerable<TacticalProposal> DirectFireAndRecruitment(TacticalSnapshot board,
        AiBudgetState budget, TacticalRules rules, TacticalArea target)
    {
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
