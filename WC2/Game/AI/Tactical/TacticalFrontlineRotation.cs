namespace WC2.AI;

/// <summary>Open a second contact tile and feed reserves through the vacancies.
/// Each pair of moves uses successive projected boards, never a teleporting swap.</summary>
internal static class TacticalFrontlineRotation
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, int[] members)
    {
        var board = rules.Snapshot;
        if (!board.PostAttackPlanning) yield break;
        foreach (int id in members)
        {
            if (!rules.TryWork()) yield break;
            var front = rules.ReadArea(id);
            if (!front.Enabled || front.Busy || front.Sea || front.Owner != board.Country) continue;
            var enemies = TacticalPositioning.ContactEnemies(rules, front).Where(a => !a.Sea).ToArray();
            if (enemies.Length == 0) continue;
            var flanks = front.Neighbors.Select(rules.ReadArea).Where(a => a.Enabled && !a.Busy
                && !a.Sea && !a.Spectator && a.Units.Length == 0
                && (a.Owner < 0 || rules.Hostile(a))
                && enemies.Any(e => a.Neighbors.Contains(e.Id))).OrderByDescending(a => a.StrategicValue).ToArray();
            foreach (var flank in flanks)
            foreach (var rear in front.Neighbors.Select(rules.ReadArea).Where(a => a.Enabled && !a.Busy
                && !a.Sea && a.Owner == board.Country && TacticalPositioning.ContactEnemies(rules, a).Length == 0))
            {
                if (!rules.TryWork()) yield break;
                var reserves = rear.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                    .OrderByDescending(TacticalUnitStrength.EvaluatePower).ToArray();
                // If there is already room, normal advance can bring the reserve
                // up without spending an extra front-unit move to manufacture it.
                if (reserves.Length == 0 || rules.CanEnter(front, reserves[0], board.Country, board.Alliance)) continue;
                var areas = (TacticalArea[])board.Areas.Clone();
                var orders = new List<TacticalCommand>();
                int nextReserve = 0;
                // Only original front units rotate out; arriving reserves stay.
                foreach (var mover in front.Units.Where(u => u.Active && u.Movement > 0
                    && !u.Definition.IsNavy() && u.Hp >= u.MaxHp * .4).OrderByDescending(u => u.Hp))
                {
                    if (!rules.TryWork()) yield break;
                    if (nextReserve >= reserves.Length) break;
                    var reserve = reserves[nextReserve];
                    if (areas[rear.Id].Units.Length <= 1
                        && rear.StrategicValue >= board.Policy.GarrisonValueThreshold) break;
                    var outwardRules = rules.Project(board with { Areas = areas });
                    if (TacticalPositioning.ContactRisk(outwardRules, areas[flank.Id], mover) > 0) continue;
                    var outward = outwardRules.Reachable(areas[id], mover);
                    if (!outward.TryGetValue(flank.Id, out var outRoute)) continue;
                    var savedFront = areas[id];
                    var savedFlank = areas[flank.Id];
                    var moved = mover with { Movement = outRoute.Remaining, Slot = savedFlank.Units.Length };
                    areas[id] = savedFront with { Units = savedFront.Units.Where(u => u.Key != mover.Key).ToArray() };
                    areas[flank.Id] = savedFlank with { Owner = board.Country, Alliance = board.Alliance,
                        Units = savedFlank.Units.Append(moved).ToArray() };
                    var projected = rules.Project(board with { Areas = areas });
                    var inward = projected.Reachable(areas[rear.Id], reserve);
                    if (!inward.TryGetValue(id, out var inRoute))
                    {
                        areas[id] = savedFront;
                        areas[flank.Id] = savedFlank;
                        continue;
                    }
                    areas[rear.Id] = areas[rear.Id] with { Units = areas[rear.Id].Units.Where(u => u.Key != reserve.Key).ToArray() };
                    areas[id] = areas[id] with { Units = areas[id].Units.Append(reserve with
                        { Movement = inRoute.Remaining, Slot = areas[id].Units.Length }).ToArray() };
                    orders.Add(new(AiAction.Move, id, outRoute.First, mover.Key, flank.Id));
                    orders.Add(new(AiAction.Move, rear.Id, inRoute.First, reserve.Key, id));
                    nextReserve++;
                }
                if (rules.Exhausted) yield break;
                if (orders.Count == 0) continue;
                var assessment = rules.Project(board with { Areas = areas });
                var forces = TacticalAdvanceForces.Assess(assessment, enemies.Select(e => e.Id), [id, flank.Id],
                    orders.Select(c => c.UnitKey).ToHashSet());
                var risk = TacticalOccupation.Assess(assessment, areas[flank.Id], areas[flank.Id], areas[flank.Id].Units[0]);
                if (rules.Exhausted) yield break;
                if (!forces.Complete || !risk.Complete
                    || forces.FriendlyPower < Math.Max(1, forces.EnemyPower) * board.Policy.AdvanceStrengthRatio
                    || Math.Max(forces.Incoming, risk.Damage) >= forces.FriendlyHp * board.Policy.AdvanceLossTolerance) continue;
                var first = orders[0];
                var firstUnit = front.Units.Single(u => u.Key == first.UnitKey);
                yield return new(AiAction.Move, id, first.Target, firstUnit.Slot, first.UnitKey,
                    125 + Math.Min(35, flank.StrategicValue * .2)
                        + Math.Min(30, nextReserve * 8),
                    "rotate front into contact flank and feed reserve", Destination: flank.Id, Sequence: new(orders));
            }
        }
    }
}
