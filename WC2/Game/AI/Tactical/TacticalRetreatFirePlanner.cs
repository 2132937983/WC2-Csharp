namespace WC2.AI;

/// <summary>A minimum-range contact is a local combat task. Keep a complete,
/// useful retreat-and-fire alternative before optional occupation searches;
/// reserve only that unit, and only while such an alternative is actually safe.</summary>
internal static class TacticalRetreatFirePlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, int[] members)
    {
        var board = rules.Snapshot;
        if (!board.PostAttackPlanning) yield break;
        foreach (int id in members)
        {
            var source = rules.ReadArea(id);
            if (source.Busy || !source.Enabled || source.Owner != board.Country) continue;
            var contact = TacticalPositioning.ContactEnemies(rules, source);
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0))
            {
                if (!rules.TryWork()) yield break;
                var range = unit.Definition.combat.attack.range;
                var blind = contact.Where(enemy => range.minRange > (range.shape == COMBAT_RANGE_CIRCLE
                    ? Math.Sqrt(Math.Pow(source.X - enemy.X, 2) + Math.Pow(source.Y - enemy.Y, 2)) * 10 : 1000))
                    .Select(a => a.Id).ToHashSet();
                if (blind.Count == 0) continue;
                TacticalProposal best = null;
                double recovery = Math.Min(unit.MaxHp - unit.Hp, source.Recovery) * board.Policy.RecoveryWeight;
                foreach (var (destination, route) in rules.Reachable(source, unit))
                {
                    if (destination == id || !ActionMovementRules.CanAttack(unit.Definition.combat.attack, route.Remaining)) continue;
                    var position = rules.ReadArea(destination);
                    var areas = (TacticalArea[])board.Areas.Clone();
                    areas[id] = source with { Units = source.Units.Where(u => u.Key != unit.Key).ToArray() };
                    areas[destination] = position with { Owner = board.Country, Alliance = board.Alliance,
                        Units = position.Units.Append(unit with { Movement = route.Remaining }).ToArray() };
                    TacticalEncirclement.Refresh(areas, id, destination);
                    var mover = areas[destination].Units.Single(u => u.Key == unit.Key);
                    var projected = rules.Project(board with { Areas = areas });
                    if (TacticalPositioning.ContactRisk(projected, areas[destination], mover) > 0) continue;
                    foreach (int targetId in projected.Targets(destination, mover).Where(blind.Contains))
                    {
                        var target = projected.ReadArea(targetId);
                        if (target.Busy || target.Units.Length == 0) continue;
                        var forecast = projected.Forecast(areas[destination], target, mover, target.Units[0]);
                        if (forecast.Damage <= 0 || forecast.DeathChance > .2) continue;
                        var after = TacticalAttackAdvance.AfterShot(projected, areas[destination], areas[destination], target, mover, forecast);
                        if (!after.Complete || after.Damage >= Math.Max(1, mover.Hp - forecast.Counter) * board.Policy.AdvanceLossTolerance) continue;
                        double score = TacticalCombatPlanner.HitUtility(board, projected, areas[destination], target, mover, forecast)
                            - (unit.Movement - route.Remaining) * 4 - recovery * .5
                            - TacticalAttackAdvance.RiskCost(board, mover, forecast, after)
                            + Math.Min(40, TacticalPositioning.ContactRisk(rules, source, unit) * .5);
                        if (!TacticalUnitStrength.FavorableExchange(mover, forecast, score, 1 + recovery)) continue;
                        if (source.Units.Length == 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
                            && forecast.KillChance < .8) continue;
                        if (best != null && best.Score >= score) continue;
                        best = new(AiAction.Move, id, route.First, unit.Slot, unit.Key, score,
                            "retreat out of minimum range and fire on contact", Destination: destination,
                            Sequence: new([new(AiAction.Move, id, route.First, unit.Key, destination),
                                new(AiAction.Attack, destination, targetId, unit.Key,
                                    ExpectedCounter: forecast.Counter, ExpectedDeath: forecast.DeathChance)]), ResolvesBlindSpot: true);
                    }
                    if (rules.Exhausted)
                    {
                        if (best != null) yield return best;
                        yield break;
                    }
                }
                if (rules.Exhausted)
                {
                    if (best != null) yield return best;
                    yield break;
                }
                if (best != null) yield return best;
            }
        }
    }

    /// <summary>Do not let a raid/return, formation move or unrelated shot spend
    /// the AP needed by a verified local remedy. Other units remain free to act,
    /// and combat batches that include the same local shot remain candidates.</summary>
    internal static IEnumerable<TacticalProposal> Filter(IEnumerable<TacticalProposal> proposals, TacticalSnapshot board = null)
    {
        var all = proposals.ToArray();
        var remedies = all.Where(p => p.ResolvesBlindSpot).GroupBy(p => p.UnitKey)
            .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Sequence.Commands)
                .Where(c => c.Action == AiAction.Attack).Select(c => c.Target).ToHashSet());
        foreach (var proposal in all)
        {
            if (proposal.ResolvesBlindSpot) { yield return proposal; continue; }
            var commands = proposal.Sequence?.Commands
                ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination, Card: proposal.Card)];
            // An immediately legal country elimination is a decisive combat
            // objective, rather than the optional territory raid this guards.
            if (board != null && commands.Any(c => c.Action == AiAction.Move && c.Destination >= 0
                && c.Destination < board.Areas.Length && board.Areas[c.Destination].Owner != board.Country
                && board.Areas[c.Destination].Units.Length == 0
                && new TacticalRules(board, CancellationToken.None).WouldEliminate(board.Areas[c.Destination], true)))
            { yield return proposal; continue; }
            bool conflicts = commands.Where(c => c.Action is AiAction.Move or AiAction.Attack or AiAction.Hold)
                .Select(c => c.UnitKey).Distinct().Any(key => remedies.TryGetValue(key, out var targets)
                    && !commands.Any(c => c.UnitKey == key && c.Action == AiAction.Attack && targets.Contains(c.Target)));
            if (!conflicts) yield return proposal;
        }
    }
}
