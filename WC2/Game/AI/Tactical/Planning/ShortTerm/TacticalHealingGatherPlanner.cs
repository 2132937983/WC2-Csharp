namespace WC2.AI;

/// <summary>Move severely wounded neighbors into an already legal group-heal
/// site, then use one ordinary card. Pay movement and lost fire opportunities;
/// no card ID or supply-line name participates in the capability query.</summary>
internal static class TacticalHealingGatherPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, double[] pressure, AiBudgetState budget,
        TacticalProcurement procurement, CancellationToken token)
    {
        if (!board.AdaptivePlanning)
            yield break;
        var rules = new TacticalRules(board, token, board.Policy.HealingGatherPlanningNodes);
        var recoveryUnits = board.Organization?.State.Clusters
            .Where(c => c.Role == AiForceRole.Recovery).SelectMany(c => c.Units).ToHashSet() ?? [];
        foreach (var card in board.Cards.Where(c => c.HealingProfile is { All: true, Amount: > 0 })
            .DistinctBy(c => (c.Id, c.Area)).OrderBy(c => c.Area).ThenBy(c => c.Id).Take(board.Policy.HealingGatherCandidates))
        {
            var site = rules.ReadArea(card.Area);
            if (site.Owner != board.Country || site.Busy || !budget.Allows(card, board, TacticalFrontline.Contact(board, site)))
                continue;
            var current = board;
            var orders = new List<TacticalCommand>();
            double extra = 0;
            var mission = procurement.Mission(site);
            var local = rules.Distances(site.Id, board.Policy.HealingGatherRadius).Select(p => p.Id).ToHashSet();
            var candidates = local.Select(id => rules.ReadArea(id)).Where(a => a.Id != site.Id && a.Owner == board.Country
                    && a.Sea == site.Sea && !a.Busy && (a.Units.Length > 1 || a.StrategicValue < board.Policy.GarrisonValueThreshold
                        && !TacticalFrontline.Contact(board, a)))
                .SelectMany(a => a.Units.Where(u => u.Active && u.Movement > 0 && u.Hp > 0
                    && !recoveryUnits.Contains(u.Key)
                    && u.Hp <= u.MaxHp * board.Policy.HealingGatherMaxHealthRatio && !(board.GarrisonReserved ?? []).Contains(u.Key))
                    .Select(u => (Source: a.Id, Unit: u)))
                .ToArray();
            // Combat-before-supply is selective. Prefer a valuable unit or a
            // wounded unit that can still contribute fire this turn. Do not
            // spend a group heal on every cheap rear survivor when the stack
            // can only afford a bounded package.
            double highValue = candidates.Length == 0 ? 0
                : candidates.Max(p => p.Unit.Value) * .7;
            candidates = candidates
                .Where(p => p.Unit.Value >= highValue
                    || FireValue(rules, rules.ReadArea(p.Source), p.Unit) > 0)
                .OrderByDescending(p => Gain(card.HealingProfile, p.Unit)
                    + FireValue(rules, rules.ReadArea(p.Source), p.Unit) * 2)
                .ThenByDescending(p => p.Unit.Value).ThenBy(p => p.Unit.Key).ToArray();
            foreach (var candidate in candidates)
            {
                if (!rules.TryWork())
                    yield break;
                var destination = current.Areas[site.Id];
                if (destination.Units.Length >= AREA_RENDER_ARMY_LIMIT)
                    break;
                if (board.Campaign?.Footholds.Any(o => o.Target == site.Id) == true && !TacticalLandingBatches.HasRoom(current, destination))
                    break;
                var source = current.Areas[candidate.Source];
                var unit = source.Units.FirstOrDefault(u => u.Key == candidate.Unit.Key);
                if (unit == null)
                    continue;
                var query = rules.Project(current);
                if (!query.Reachable(source, unit, within: local).TryGetValue(site.Id, out var route))
                    continue;
                var healed = card.HealingProfile.Apply(unit) with
                {
                    Movement = route.Remaining
                };
                double before = FireValue(query, source, unit);
                double after = FireValue(query, destination, healed);
                double gain = Gain(card.HealingProfile, unit) * (.2 + Math.Min(2, mission.Assault + mission.Defence) * .5)
                    - Math.Max(0, before - after) * board.Policy.HealingGatherOpportunityWeight
                    - (unit.Movement - route.Remaining) * board.Policy.HealingGatherMovementCost;
                if (gain <= 0)
                    continue;
                var command = new TacticalCommand(AiAction.Move, source.Id, route.First, unit.Key, site.Id);
                var proposal = new TacticalProposal(AiAction.Move, source.Id, route.First, unit.Slot, unit.Key, gain,
                    "gather wounded before a group heal", Destination: site.Id, Sequence: new([command]));
                if (!TacticalCoverGuard.Allows(current, proposal.Sequence.Commands, token))
                    continue;
                var projected = TacticalProposalProjection.Apply(current, proposal, query);
                if (projected == null)
                    continue;
                current = projected;
                orders.Add(command);
                extra += gain;
            }
            if (orders.Count == 0 || rules.Exhausted)
                continue;
            var healthy = current.Areas[site.Id] with
            {
                Units = current.Areas[site.Id].Units.Select(card.HealingProfile.Apply).ToArray()
            };
            var areas = (TacticalArea[])current.Areas.Clone();
            areas[site.Id] = healthy;
            var risk = TacticalOccupation.Assess(rules.Project(current with
            {
                Areas = areas
            }), healthy, healthy, healthy.Units[0]);
            if (!risk.Complete || risk.Damage >= healthy.Units.Sum(u => u.Hp) * board.Policy.AdvanceLossTolerance)
                continue;
            orders.Add(new(AiAction.Card, site.Id, site.Id, card.UnitKey, Card: card));
            var first = orders[0];
            double score = procurement.EnhancementValue(card) + extra
                - (card.Money + card.Industry * 2d) * board.Policy.CostWeight * budget.Pressure(card, board.Policy);
            if (score > 0)
                yield return new(AiAction.Move, first.Source, first.Target,
                board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey).Slot, first.UnitKey, score,
                "gather wounded neighbors and heal the whole stack once", Destination: first.Destination, Sequence: new(orders));
        }
    }

    private static double Gain(TacticalHealingProfile profile, TacticalUnit unit) =>
        (profile.Apply(unit).Hp - unit.Hp) * unit.Value / Math.Max(1, unit.MaxHp);

    private static double FireValue(TacticalRules rules, TacticalArea source, TacticalUnit unit)
    {
        if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, unit.Movement))
            return 0;
        double best = 0;
        foreach (int id in rules.Targets(source.Id, unit))
        {
            var target = rules.ReadArea(id);
            if (!rules.Hostile(target) || target.Units.Length == 0)
                continue;
            best = Math.Max(best, TacticalPreferences.DamageCapability(target.Units[0], rules.Forecast(source, target, unit, target.Units[0])));
        }
        return best;
    }
}
