namespace WC2.AI;

/// <summary>After a predicted shore clear, stage actual adjacent passengers into
/// the vacancy. If the real defender survives, ordinary move validation cancels
/// the landing commands; the plan never grants an attack an automatic sea crossing.</summary>
internal static class TacticalAmphibiousAdvance
{
    internal static TacticalArea[] Append(TacticalRules rules, TacticalArea[] afterHit,
        int targetId, List<TacticalCommand> orders)
    {
        var board = rules.Snapshot;
        var target = afterHit[targetId];
        if (!board.PostAttackPlanning || target.Sea || target.Units.Length > 0 || target.Owner == board.Country) return afterHit;
        var areas = (TacticalArea[])afterHit.Clone();
        var projected = rules.Project(board with { Areas = areas });
        var candidates = target.Neighbors.Select(id => areas[id])
            .Where(a => a.Enabled && a.Sea && !a.Busy && a.Owner == board.Country
                && !TacticalEncirclement.HoldsSeaRing(projected, a))
            .SelectMany(a => a.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()
                && (!board.PersistentPlanning || !TacticalAmphibiousRoles.PreferStandoff(u)))
                .Select(u => (Area: a.Id, Unit: u)))
            .OrderByDescending(p => TacticalUnitStrength.Evaluate(p.Unit).Durability).ThenBy(p => p.Unit.Key).ToArray();
        var landing = new List<TacticalCommand>();
        foreach (var candidate in candidates)
        {
            if (board.AdaptivePlanning && (landing.Count >= board.Policy.LandingBatchSize
                || !TacticalLandingBatches.HasRoom(board with { Areas = areas }, areas[targetId]))) break;
            if (!rules.TryWork()) return afterHit;
            if (!TacticalLandingBatches.CanLeaveSea(board, areas[candidate.Area], candidate.Unit.Key)) continue;
            projected = rules.Project(board with { Areas = areas });
            if (!areas[candidate.Area].Neighbors.Contains(targetId)
                || !projected.CanEnter(areas[targetId], candidate.Unit, board.Country, board.Alliance)) continue;
            var source = areas[candidate.Area];
            areas[source.Id] = source with { Units = source.Units.Where(u => u.Key != candidate.Unit.Key).ToArray() };
            var destination = areas[targetId];
            areas[targetId] = destination with { Owner = board.Country, Alliance = board.Alliance,
                Units = destination.Units.Append(candidate.Unit with { Movement = 0, Slot = destination.Units.Length }).ToArray() };
            landing.Add(new(AiAction.Move, source.Id, targetId, candidate.Unit.Key, targetId));
        }
        if (landing.Count == 0) return afterHit;
        if (board.AdaptivePlanning && target.Owner != board.Country)
            TacticalDefeatRules.Settle(board, areas, target.Owner, board.Country);
        var lead = areas[targetId].Units[0];
        var risk = TacticalOccupation.Assess(rules.Project(board with { Areas = areas }), areas[targetId], areas[targetId], lead);
        if (!risk.Complete || lead.Hp < lead.MaxHp * .4
            || risk.Damage >= areas[targetId].Units.Sum(u => u.Hp) * board.Policy.AdvanceLossTolerance) return afterHit;
        orders.AddRange(landing);
        return areas;
    }
}
