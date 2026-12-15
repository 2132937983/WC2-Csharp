namespace WC2.AI;

/// <summary>A locally outmatched stack may occupy foreign land to reduce its
/// next-turn exposure. This is capture, not generic retreat or rear redeployment.</summary>
internal static class TacticalBreakoutCapture
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, CancellationToken token, AiBudgetState budget = null)
    {
        if (!board.AdaptivePlanning) yield break;
        var rules = new TacticalRules(board, token, board.Policy.BreakoutPlanningNodes);
        foreach (var source in board.Areas.Where(a => a.Enabled && !a.Sea && !a.Busy && a.Owner == board.Country
            && a.Units.Any(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())))
        {
            if (!rules.TryWork()) yield break;
            var before = TacticalThreatAssessment.Against(rules, source.Id);
            if (!before.Complete) yield break;
            if (before.Damage <= 0 || before.Power <= 0) continue;
            var enemies = before.Origins.ToHashSet();
            int radius = board.Policy.OccupationThreatMode == 0 ? 2 : board.Policy.OccupationThreatRadius;
            var neighborhood = rules.Distances(source.Id, radius).Select(p => p.Id).ToHashSet();
            double friendly = source.Units.Sum(TacticalUnitStrength.EvaluatePower);
            foreach (int id in neighborhood.Where(id => id != source.Id))
            {
                var ally = rules.ReadArea(id);
                if (!rules.Friendly(ally)) continue;
                foreach (var unit in ally.Units)
                    if (TacticalThreatAssessment.BestDamage(rules, ally, unit, enemies, neighborhood, true) > 0)
                        friendly += TacticalUnitStrength.EvaluatePower(unit) * TacticalCoalition.WeightAgainst(board, ally, enemies);
            }
            if (rules.Exhausted) yield break;
            if (before.Power <= friendly * board.Policy.BreakoutWeaknessRatio) continue;

            var ledger = budget ?? new AiBudgetState { Turn = board.Turn,
                OpeningMoney = board.Money, OpeningIndustry = board.Industry };
            if (TacticalLocalCounterattack.Plan(board, source.Id, neighborhood, enemies, ledger, token) is { } counter)
            {
                yield return counter;
                continue;
            }

            var ready = source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                .OrderByDescending(u => u.Hp).ThenBy(u => u.Key).ToArray();
            var groups = ready.Select(u => new[] { u }).ToList();
            if (ready.Length > 1 && ready.Length == source.Units.Length) groups.Insert(0, ready);
            TacticalProposal best = null;
            foreach (var group in groups)
            {
                var routes = rules.Reachable(source, group[0]);
                foreach (int destination in routes.Keys.Order())
                {
                    if (!rules.TryWork()) yield break;
                    var target = rules.ReadArea(destination);
                    // Unowned empty land and friendly land do not satisfy this
                    // ability's purpose. Neutral foreign territory is eligible.
                    if (destination == source.Id || target.Sea || target.Units.Length > 0 || !rules.Hostile(target)) continue;
                    var current = board with { Areas = (TacticalArea[])board.Areas.Clone() };
                    var orders = new List<TacticalCommand>();
                    bool legal = true;
                    foreach (var unit in group)
                    {
                        var query = rules.Project(current);
                        if (!query.Reachable(current.Areas[source.Id], unit).TryGetValue(destination, out var route))
                        { legal = false; break; }
                        orders.Add(new(AiAction.Move, source.Id, route.First, unit.Key, destination));
                        var origin = current.Areas[source.Id];
                        var receiving = current.Areas[destination];
                        current.Areas[source.Id] = origin with { Units = origin.Units.Where(u => u.Key != unit.Key).ToArray() };
                        current.Areas[destination] = receiving with { Owner = board.Country, Alliance = board.Alliance,
                            Units = receiving.Units.Append(unit with { Movement = route.Remaining }).ToArray() };
                    }
                    if (!legal || rules.Exhausted) continue;
                    // The actual leading defender must match the risk estimate.
                    orders.Add(new(AiAction.Front, destination, destination, group[0].Key));
                    current.Areas[destination] = current.Areas[destination] with { Units = current.Areas[destination].Units
                        .OrderBy(u => u.Key == group[0].Key ? 0 : 1).ToArray() };
                    var after = TacticalThreatAssessment.Against(rules.Project(current), destination);
                    if (!after.Complete) continue;
                    if (after.Damage >= before.Damage * board.Policy.BreakoutThreatReduction) continue;
                    double score = 100 + (before.Damage - after.Damage) / Math.Max(1, before.Damage) * 100
                        + Math.Min(25, target.StrategicValue * .1) + group.Length * 2 - orders.Count;
                    if (best != null && best.Score >= score) continue;
                    var first = orders[0];
                    best = new(AiAction.Move, source.Id, first.Target, group[0].Slot, group[0].Key, score,
                        "outmatched local force captures lower-threat foreign land", Destination: destination,
                        Sequence: new(orders), OperationPriority: 1);
                }
            }
            if (best != null) yield return best;
        }
    }
}
