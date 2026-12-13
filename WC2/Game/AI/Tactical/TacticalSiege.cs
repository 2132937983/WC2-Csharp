namespace WC2.AI;

internal readonly record struct SiegeForces(double OwnFront, double OwnRear, double EnemyFront,
    double EnemyRear, int ReadyAttackers, bool Overwhelming, double AlliedFront = 0, double AlliedRear = 0,
    bool Bottleneck = false, bool SupportedAssault = false)
{
    internal double FriendlyPower => OwnFront + OwnRear + AlliedFront + AlliedRear;
}

/// <summary>Local situation awareness: contact troops are front-line troops,
/// never counted again as another front's reserves. Rear troops get one nearest
/// front assignment and must be able to participate, not merely stand nearby.</summary>
internal static class TacticalSiege
{
    internal static SiegeForces Assess(TacticalRules rules, TacticalArea target)
    {
        var board = rules.Snapshot;
        bool bottleneck = rules.SoleLandObjective(target);
        if ((!bottleneck && target.StrategicValue < board.Policy.GarrisonValueThreshold) || !rules.Hostile(target)) return default;
        var local = rules.Distances(target.Id, 2).Select(p => rules.ReadArea(p.Id)).ToArray();
        bool Front(TacticalArea area) => area.Neighbors.Select(rules.ReadArea).Any(n => n.Enabled && n.Units.Length > 0
            && (rules.Friendly(area) ? rules.Hostile(n) : rules.Friendly(n)));
        var enemyFront = local.Where(a => a.Units.Length > 0 && rules.Hostile(a) && Front(a))
            .Select(a => a.Id).Append(target.Id).ToHashSet();
        var approaches = target.Neighbors.Where(n => rules.Friendly(rules.ReadArea(n))).ToHashSet();
        double ownFront = 0, ownRear = 0, alliedFront = 0, alliedRear = 0, enemyRear = 0;
        double defenders = target.Units.Sum(TacticalUnitStrength.EvaluatePower);
        int ready = 0, ownReady = 0;
        foreach (var area in local)
        {
            if (rules.Exhausted) return default;
            if (rules.Friendly(area) && !area.Busy)
            {
                bool front = Front(area);
                bool allied = area.Owner != board.Country;
                double weight = TacticalCoalition.Weight(board, area);
                if (weight <= 0) continue;
                foreach (var unit in area.Units.Where(u => TacticalCoalition.AvailableMovement(board, area, u) > 0
                    && !TacticalTransportPlanner.PassengerAtSea(area, u)
                    && (u.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
                        || u.Definition.combat.attack.attackCost <= TacticalCoalition.AvailableMovement(board, area, u))))
                {
                    bool direct = rules.Targets(area.Id, unit).Contains(target.Id);
                    bool canLeave = area.Units.Length > 1 || area.StrategicValue < board.Policy.GarrisonValueThreshold;
                    bool canJoin = direct || !front && canLeave && rules.Reachable(area, unit, nextTurn: allied).Any(p => p.Value.Remaining > 0
                        && rules.Targets(p.Key, unit).Contains(target.Id));
                    // A full contact stack can be relieved before the reserve
                    // shoots. Do not discard the reserve simply because the
                    // current wounded screen temporarily fills every slot.
                    canJoin |= !allied && !front && canLeave && area.Neighbors.Any(id => target.Neighbors.Contains(id)
                        && rules.ReadArea(id).Owner == board.Country && !rules.ReadArea(id).Sea
                        && rules.ReadArea(id).Units.Any(u => u.Active && u.Movement > 0 && u.Hp < u.MaxHp * .4));
                    if (!canJoin) continue;
                    double power = TacticalUnitStrength.EvaluatePower(unit) * weight;
                    if (allied)
                    {
                        if (front) alliedFront += power;
                        else alliedRear += power;
                    }
                    else
                    {
                        if (front) ownFront += power;
                        else ownRear += power;
                        ownReady++;
                    }
                    ready++;
                }
            }
            else if (rules.Hostile(area) && area.Id != target.Id && enemyFront.Contains(area.Id))
            {
                // Another front does not become a rear reserve, but fire it can
                // already bring onto this assault's approaches still matters.
                foreach (var unit in area.Units)
                    if (rules.Targets(area.Id, unit).Any(approaches.Contains))
                        defenders += TacticalUnitStrength.EvaluatePower(unit);
            }
            else if (rules.Hostile(area) && !enemyFront.Contains(area.Id) && !Front(area))
            {
                int assigned = rules.Distances(area.Id, 2).Where(p => enemyFront.Contains(p.Id))
                    .OrderBy(p => p.Depth).ThenBy(p => p.Id).Select(p => p.Id).DefaultIfEmpty(-1).First();
                if (assigned == target.Id)
                {
                    foreach (var unit in area.Units)
                        if (rules.Reachable(area, unit, nextTurn: true).Any(p => p.Value.Remaining > 0
                            && rules.Targets(p.Key, unit).Any(approaches.Contains)))
                            enemyRear += TacticalUnitStrength.EvaluatePower(unit);
                }
            }
        }
        double friendly = ownFront + ownRear + alliedFront + alliedRear;
        bool overwhelming = !rules.Exhausted && ownReady > 0 && ready >= board.Policy.SiegeMinimumAttackers
            && friendly >= Math.Max(1, defenders + enemyRear) * board.Policy.SiegeAssaultRatio;
        bool supported = !rules.Exhausted && ownReady > 0 && bottleneck
            && friendly >= Math.Max(1, defenders + enemyRear) * board.Policy.BottleneckAssaultRatio;
        return new(ownFront, ownRear, defenders, enemyRear, ready, overwhelming,
            alliedFront, alliedRear, bottleneck, supported);
    }
}
