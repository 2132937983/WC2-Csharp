namespace WC2.AI;

/// <summary>Conservative rearward movement for a wounded unit. This only
/// creates a proposal when a reachable friendly recovery site is safer and the
/// source retains another effective defender.</summary>
internal static class TacticalWoundedWithdrawalPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, double[] pressure, CancellationToken token)
    {
        if (!board.AdaptivePlanning) yield break;
        var rules = new TacticalRules(board, token, board.Policy.HealingGatherPlanningNodes);
        var unitsById = board.Areas.SelectMany(a => a.Units).ToDictionary(u => u.Key);
        // Ordinary rearward recovery is stricter than gathering for a ready
        // healing card. Keep the threshold at the requested three-dice band
        // while retaining the existing policy as an upper bound.
        double threshold = Math.Min(board.Policy.HealingGatherMaxHealthRatio, .25);
        foreach (var source in board.Areas.Where(a => a.Owner == board.Country && !a.Sea && !a.Busy))
        {
            // Rear recovery is a frontline relief action. Do not pull quiet
            // rear units out of their production or reserve clusters.
            if (!TacticalFrontline.Contact(board, source) && pressure[source.Id] <= 0
                && board.Organization?.State.Clusters.Any(c => c.Role == AiForceRole.Recovery
                    && c.Units.Any(u => source.Units.Any(live => live.Key == u))) != true)
                continue;
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0 && u.Hp > 0
                && !u.Definition.IsNavy()))
            {
                var cluster = board.Organization?.State.Clusters
                    .FirstOrDefault(c => c.Units.Contains(unit.Key));
                if (cluster == null || cluster.Role is not (AiForceRole.Attack or AiForceRole.Defense or AiForceRole.Landing or AiForceRole.Recovery))
                    continue;
                var clusterUnits = cluster.Units.Where(unitsById.ContainsKey)
                    .Select(id => unitsById[id]).Where(u => u.Hp > 0).ToArray();
                double clusterPower = clusterUnits.Sum(TacticalUnitStrength.EvaluatePower);
                double unitPower = TacticalUnitStrength.EvaluatePower(unit);
                double woundedFraction = clusterUnits.Length == 0 ? 0
                    : clusterUnits.Count(u => u.Hp <= u.MaxHp * threshold) / (double)clusterUnits.Length;
                // When many members are already wounded, tighten the cutoff
                // so the fallback does not evacuate the whole command. Only
                // the most damaged members qualify in that situation.
                double dynamicThreshold = Math.Max(.1, threshold - Math.Max(0, woundedFraction - .5) * .2);
                if (unit.Hp > unit.MaxHp * dynamicThreshold) continue;
                // The owning cluster must still be able to perform its task
                // after this unit leaves the front. A wounded unit that is a
                // meaningful share of the local force is kept in place.
                if (clusterPower <= 0 || unitPower >= clusterPower * .2 && woundedFraction < .75)
                    continue;
                if (source.Units.Count(u => u.Hp > 0) <= 1) continue;
                var safeSites = rules.Distances(source.Id, board.Policy.HealingGatherRadius)
                    .Select(p => rules.ReadArea(p.Id))
                    .Where(a => a.Id != source.Id && a.Owner == board.Country && !a.Sea && !a.Busy
                        && a.Units.Length < AREA_RENDER_ARMY_LIMIT
                        && pressure[a.Id] <= 0
                        && !a.Neighbors.Any(n => rules.Hostile(board.Areas[n]) && board.Areas[n].Units.Length > 0))
                    .ToArray();
                bool hasRecoverySite = safeSites.Any(a => rules.Recovery(a) > rules.Recovery(source));
                if (cluster.Role == AiForceRole.Recovery && !hasRecoverySite) continue;
                var destination = safeSites
                    .Where(a => !hasRecoverySite || rules.Recovery(a) > rules.Recovery(source))
                    .OrderByDescending(a => rules.Recovery(a) > rules.Recovery(source))
                    .ThenByDescending(a => a.Recovery - source.Recovery)
                    .ThenBy(a => a.Units.Length).ThenBy(a => a.Id)
                    .FirstOrDefault();
                if (destination == null) continue;
                if (!rules.Reachable(source, unit)
                    .TryGetValue(destination.Id, out var route)) continue;
                double recovery = Math.Min(unit.MaxHp - unit.Hp, Math.Max(0, destination.Recovery - source.Recovery))
                    * board.Policy.RecoveryWeight;
                double valuePriority = hasRecoverySite ? unit.Value * .15 : unit.Value * .4;
                double score = recovery + valuePriority
                    - (unit.Movement - route.Remaining) * board.Policy.HealingGatherMovementCost;
                if (score <= 0) continue;
                // Withdrawal is a turn-level decision.  The unit must not be
                // reused for an attack, reinforcement, or another movement
                // after reaching the recovery tile in this same turn.  Keep
                // the explicit inactivation in the executable sequence so
                // the live executor enforces that boundary as well as the
                // planner.
                var move = new TacticalCommand(AiAction.Move, source.Id, route.First,
                    unit.Key, destination.Id);
                var finish = new TacticalCommand(AiAction.Hold, destination.Id, destination.Id,
                    unit.Key);
                yield return new TacticalProposal(AiAction.Move, source.Id, route.First, unit.Slot, unit.Key,
                    score, "wounded recovery retreat to a safer rear site; unit rests until next turn",
                    Destination: destination.Id, Sequence: new TacticalSequence([move, finish]));
            }
        }
    }
}
