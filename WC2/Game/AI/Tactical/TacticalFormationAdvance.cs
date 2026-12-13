namespace WC2.AI;

/// <summary>V3 local occupation is a formation task. Build a complete set of
/// legal moves into one foothold and its firing/support tiles before comparing
/// combined strength and exposure. No allied movement commands are invented.</summary>
internal static class TacticalFormationAdvance
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, int[] members)
    {
        var board = rules.Snapshot;
        if (!board.PostAttackPlanning) yield break;
        var candidates = members.SelectMany(id => rules.ReadArea(id).Neighbors.Prepend(id)).Distinct().Order();
        foreach (int id in candidates)
        {
            if (!rules.TryWork()) yield break;
            var foothold = rules.ReadArea(id);
            if (!foothold.Enabled || foothold.Busy || foothold.Sea || foothold.Spectator
                || foothold.Owner != board.Country && (foothold.Units.Length > 0
                    || foothold.Owner >= 0 && foothold.Alliance == board.Alliance)) continue;
            var local = rules.Distances(id, 2, coastalRings: true).Select(p => rules.ReadArea(p.Id)).ToArray();
            var enemies = local.Where(a => !a.Sea && rules.Hostile(a) && a.Units.Length > 0).ToArray();
            if (rules.Exhausted) yield break;
            if (enemies.Length == 0) continue;
            var enemyDistance = enemies.SelectMany(e => rules.Distances(e.Id, 4, coastalRings: true))
                .GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Min(p => p.Depth));
            var positions = foothold.Neighbors.Prepend(id).Select(rules.ReadArea)
                .Where(a => a.Enabled && !a.Busy && !a.Sea && !a.Spectator
                    && (a.Owner == board.Country || a.Units.Length == 0
                        && (a.Owner < 0 || rules.Hostile(a))))
                .Where(a => enemyDistance.GetValueOrDefault(a.Id, 99) is > 0 and <= 2)
                .OrderBy(a => a.Id == id ? 0 : 1).ThenBy(a => enemyDistance[a.Id]).ThenBy(a => a.Id).ToArray();
            var actors = local.Where(a => a.Owner == board.Country && !a.Busy && !a.Sea)
                // An existing contact engagement is handled by combat planning.
                .Where(a => TacticalPositioning.ContactEnemies(rules, a).Length == 0)
                .SelectMany(a => a.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                    .Select(u => (Area: a, Unit: u)))
                .OrderByDescending(p => p.Unit.Hp).ThenByDescending(p => p.Unit.Defence)
                .ThenByDescending(p => TacticalUnitStrength.EvaluatePower(p.Unit)).ThenBy(p => p.Unit.Key).ToArray();
            if (actors.Select(p => p.Area.Id).Distinct().Count() < 2) continue;
            var areas = (TacticalArea[])board.Areas.Clone();
            var orders = new List<TacticalCommand>();
            var deployed = new List<(int Position, TacticalUnit Unit)>();
            var sources = new HashSet<int>();
            foreach (var (original, unit) in actors)
            {
                if (!rules.TryWork()) yield break;
                var source = areas[original.Id];
                if (source.Units.Length <= 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold) continue;
                var projected = rules.Project(board with { Areas = areas });
                var routes = projected.Reachable(source, unit);
                if (projected.Exhausted) yield break;
                foreach (var position in positions)
                {
                    if (position.Id == source.Id || !routes.TryGetValue(position.Id, out var route)
                        || enemyDistance.GetValueOrDefault(position.Id, 99) >= enemyDistance.GetValueOrDefault(source.Id, 99)
                        || TacticalPositioning.ContactRisk(projected, areas[position.Id], unit) > 0) continue;
                    var target = areas[position.Id];
                    // Reachable already checked capacities on the projected board,
                    // after all earlier moves; transit congestion is not ignored.
                    areas[source.Id] = source with { Units = source.Units.Where(u => u.Key != unit.Key).ToArray() };
                    var moved = unit with { Movement = route.Remaining, Slot = target.Units.Length };
                    areas[target.Id] = target with { Owner = board.Country, Alliance = board.Alliance,
                        Units = target.Units.Append(moved).ToArray() };
                    orders.Add(new(AiAction.Move, source.Id, route.First, unit.Key, target.Id));
                    deployed.Add((target.Id, moved)); sources.Add(source.Id);
                    break;
                }
            }
            if (rules.Exhausted) yield break;
            if (sources.Count < 2 || deployed.Count < 3 || areas[id].Owner != board.Country
                || areas[id].Units.Length == 0) continue;
            var assessment = rules.Project(board with { Areas = areas });
            var movedKeys = deployed.Select(p => p.Unit.Key).ToHashSet();
            var forces = TacticalAdvanceForces.Assess(assessment, enemies.Select(e => e.Id),
                deployed.Select(p => p.Position), movedKeys);
            if (!forces.Complete) continue;
            double ownPower = forces.FriendlyPower, ownHp = forces.FriendlyHp;
            double enemyPower = forces.EnemyPower, incoming = forces.Incoming;
            if (ownPower < Math.Max(1, enemyPower) * board.Policy.AdvanceStrengthRatio
                || incoming >= ownHp * board.Policy.AdvanceLossTolerance) continue;
            // Even a large formation must not lead with a likely sacrifice.
            var lead = deployed[0];
            var risk = TacticalOccupation.Assess(assessment, areas[lead.Position], areas[lead.Position], lead.Unit);
            if (!risk.Complete) continue;
            if (lead.Unit.Hp < lead.Unit.MaxHp * .4
                || risk.Damage >= ownHp * board.Policy.AdvanceLossTolerance) continue;
            double score = 70 + Math.Min(50, ownPower / Math.Max(1, enemyPower) * 15)
                + (foothold.Owner != board.Country ? 40 + Math.Min(35, foothold.StrategicValue * .2) : 0)
                - orders.Count * 2 - Math.Min(30, risk.Damage / Math.Max(1, ownHp) * 30);
            var first = orders[0];
            var firstUnit = board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey);
            yield return new(AiAction.Move, first.Source, first.Target, firstUnit.Slot, first.UnitKey,
                score, "coordinated occupation with local formation", Destination: first.Destination, Sequence: new(orders));
        }
    }
}
