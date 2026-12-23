namespace WC2.AI;

/// <summary>Once a unit is being rested, finish weaker, no-more-exposed units
/// whose captured plan also contains no other task. Capability alone is never
/// proof: an attack, move, deployment or buff candidate keeps its unit awake.</summary>
internal static class TacticalIdleBatch
{
    internal static TacticalCommand[] Orders(TacticalPlan plan, TacticalProposal first, TacticalSnapshot board)
    {
        if (first.Action != AiAction.Hold || first.UnitKey < 0) return [];
        var source = board.Areas[first.Source];
        var reference = source.Units.FirstOrDefault(u => u.Key == first.UnitKey);
        if (reference == null) return [];
        var orders = new List<TacticalCommand> { new(AiAction.Hold, first.Source, first.Source, first.UnitKey) };
        var rules = new TacticalRules(board, CancellationToken.None, Math.Max(128, board.Policy.PlanningNodes / 4));
        var baseline = TacticalOccupation.Assess(rules, source, source, reference);
        if (!baseline.Complete) return orders.ToArray();
        var busy = plan.Proposals.Where(p => p.Action is not (AiAction.Hold or AiAction.Front))
            .SelectMany(p => (p.Sequence?.Commands.Select(c => c.UnitKey) ?? [p.UnitKey])
                .Concat(p.Card?.Improvement?.Units.Select(u => u.Key) ?? [])).ToHashSet();
        var seen = new HashSet<long> { reference.Key };
        foreach (var proposal in plan.Proposals.Where(p => p.Action == AiAction.Hold))
        {
            if (!seen.Add(proposal.UnitKey) || busy.Contains(proposal.UnitKey)) continue;
            var area = board.Areas[proposal.Source];
            var unit = area.Units.FirstOrDefault(u => u.Key == proposal.UnitKey);
            if (unit == null || unit.Definition.IsNavy() != reference.Definition.IsNavy()
                || TacticalUnitStrength.EvaluatePower(unit) > TacticalUnitStrength.EvaluatePower(reference)
                || unit.Hp > reference.Hp || TacticalUnitStrength.MaximumMovement(unit) > TacticalUnitStrength.MaximumMovement(reference)
                || board.Maritime?.Coasts.Count > 0) continue;
            var risk = TacticalOccupation.Assess(rules, area, area, unit);
            if (!risk.Complete) break;
            if (risk.Damage > baseline.Damage || risk.Power > baseline.Power) continue;
            // Reject even a currently unprofitable firing or foreign capture
            // opportunity, rather than equating weaker with having no duties.
            bool opportunity = false;
            foreach (var (id, path) in rules.Reachable(area, unit))
            {
                var destination = rules.ReadArea(id);
                if (id != area.Id && destination.Owner != board.Country) { opportunity = true; break; }
                if (ActionMovementRules.CanAttack(unit.Definition.combat.attack, path.Remaining)
                    && rules.Targets(id, unit).Any(target => rules.Hostile(rules.ReadArea(target))
                        && rules.ReadArea(target).Units.Length > 0)) { opportunity = true; break; }
            }
            if (rules.Exhausted) break;
            if (!opportunity) orders.Add(new(AiAction.Hold, area.Id, area.Id, unit.Key));
            if (orders.Count >= 128) break;
        }
        return orders.ToArray();
    }
}
