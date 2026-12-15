namespace WC2.AI;

internal readonly record struct SiegeForces(double OwnFront, double OwnRear, double EnemyFront,
    double EnemyRear, int ReadyAttackers, bool Overwhelming, double AlliedFront = 0, double AlliedRear = 0,
    bool Bottleneck = false, bool SupportedAssault = false)
{
    internal double FriendlyPower => OwnFront + OwnRear + AlliedFront + AlliedRear;
}

internal sealed record TacticalSiegeThreat(int Area, TacticalUnit Unit);
internal sealed record TacticalSiegeFacts(SiegeForces Baseline, double TargetPower, bool OwnReady,
    TacticalSiegeThreat[] FrontThreats, TacticalSiegeThreat[] RearThreats, int[] Approaches, bool Complete);

/// <summary>Preserve the original candidate neighborhood, rear assignment and
/// friendly force credit. The additional query may only remove enemy threat.</summary>
internal static class TacticalSiege
{
    internal static TacticalSiegeFacts BuildFacts(TacticalRules rules, TacticalArea target)
    {
        var board = rules.Snapshot;
        bool bottleneck = rules.SoleLandObjective(target);
        if ((!bottleneck && target.StrategicValue < board.Policy.GarrisonValueThreshold) || !rules.Hostile(target))
            return new(default, 0, false, [], [], [], true);
        var local = rules.Distances(target.Id, 2).Select(p => rules.ReadArea(p.Id)).ToArray();
        bool Front(TacticalArea area) => area.Neighbors.Select(rules.ReadArea).Any(n => n.Enabled && n.Units.Length > 0
            && (rules.Friendly(area) ? rules.Hostile(n) : rules.Friendly(n)));
        var enemyFront = local.Where(a => a.Units.Length > 0 && rules.Hostile(a) && Front(a))
            .Select(a => a.Id).Append(target.Id).ToHashSet();
        var approaches = target.Neighbors.Where(n => rules.Friendly(rules.ReadArea(n))).ToHashSet();
        var frontThreats = new List<TacticalSiegeThreat>();
        var rearThreats = new List<TacticalSiegeThreat>();
        double ownFront = 0, ownRear = 0, alliedFront = 0, alliedRear = 0;
        double targetPower = target.Units.Sum(TacticalUnitStrength.EvaluatePower);
        int ready = 0, ownReady = 0;
        foreach (var area in local)
        {
            if (rules.Exhausted) break;
            if (rules.Friendly(area) && !area.Busy)
            {
                bool front = Front(area);
                bool allied = area.Owner != board.Country;
                double weight = TacticalCoalition.Weight(board, area, target.Owner);
                if (weight <= 0) continue;
                foreach (var unit in area.Units.Where(u => TacticalCoalition.AvailableMovement(board, area, u) > 0
                    && !TacticalTransportPlanner.PassengerAtSea(area, u)
                    && (u.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
                        || u.Definition.combat.attack.attackCost <= TacticalCoalition.AvailableMovement(board, area, u))))
                {
                    // Keep original participation and raw force credit. Damage
                    // filtering belongs to enemy threats, never friendly support.
                    bool direct = rules.Targets(area.Id, unit).Contains(target.Id);
                    bool canLeave = area.Units.Length > 1 || area.StrategicValue < board.Policy.GarrisonValueThreshold;
                    bool canJoin = direct || !front && canLeave && rules.Reachable(area, unit, nextTurn: allied).Any(p => p.Value.Remaining > 0
                        && rules.Targets(p.Key, unit).Contains(target.Id));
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
                // An already engaged front contributes only its original direct
                // firing candidates; do not invent a new moving reserve here.
                foreach (var unit in area.Units)
                    if (rules.Targets(area.Id, unit).Any(approaches.Contains))
                        frontThreats.Add(new(area.Id, unit));
            }
            else if (rules.Hostile(area) && !enemyFront.Contains(area.Id) && !Front(area))
            {
                int assigned = rules.Distances(area.Id, 2).Where(p => enemyFront.Contains(p.Id))
                    .OrderBy(p => p.Depth).ThenBy(p => p.Id).Select(p => p.Id).DefaultIfEmpty(-1).First();
                if (assigned != target.Id) continue;
                foreach (var unit in area.Units)
                    if (rules.Reachable(area, unit, nextTurn: true).Any(p => p.Value.Remaining > 0
                        && rules.Targets(p.Key, unit).Any(approaches.Contains))) rearThreats.Add(new(area.Id, unit));
            }
        }
        bool complete = !rules.Exhausted;
        var baseline = Classify(board.Policy, ownFront, ownRear,
            targetPower + frontThreats.Sum(t => TacticalUnitStrength.EvaluatePower(t.Unit)),
            rearThreats.Sum(t => TacticalUnitStrength.EvaluatePower(t.Unit)), ready,
            alliedFront, alliedRear, ownReady > 0, bottleneck, complete);
        return new(baseline, targetPower, ownReady > 0, frontThreats.ToArray(), rearThreats.ToArray(), approaches.ToArray(), complete);
    }

    internal static SiegeForces Assess(TacticalRules rules, TacticalArea target, int attackingFrom = -1)
    {
        var facts = rules.SiegeFacts(target);
        if (!facts.Complete) return default;
        var baseline = facts.Baseline;
        if (facts.FrontThreats.Length + facts.RearThreats.Length == 0) return baseline;
        var board = rules.Snapshot;
        // Additional filtering cannot consume the original planning allowance or
        // turn an exhausted filter into a lost offensive/siege bonus.
        var filter = new TacticalRules(board, rules.Cancellation, board.Policy.ResponsePlanningNodes, reads: rules.Reads);
        int radius = board.Policy.OccupationThreatMode == 0 ? 2 : board.Policy.OccupationThreatRadius;
        var positions = attackingFrom >= 0 ? new HashSet<int> { attackingFrom } : facts.Approaches.ToHashSet();
        var scope = positions.SelectMany(id => filter.Distances(id, radius)).Select(p => p.Id).ToHashSet();
        if (filter.Exhausted) return baseline;
        double RetainedPower(TacticalSiegeThreat candidate)
        {
            double original = TacticalUnitStrength.EvaluatePower(candidate.Unit);
            if (!scope.Contains(candidate.Area)) return 0;
            if (filter.Exhausted) return original;
            double damage = TacticalThreatAssessment.BestDamage(filter, board.Areas[candidate.Area], candidate.Unit, positions, scope, true);
            return filter.Exhausted ? original : Math.Min(original, TacticalUnitStrength.EffectiveThreatPower(candidate.Unit, damage));
        }
        return Classify(board.Policy, baseline.OwnFront, baseline.OwnRear,
            facts.TargetPower + facts.FrontThreats.Sum(RetainedPower), facts.RearThreats.Sum(RetainedPower),
            baseline.ReadyAttackers, baseline.AlliedFront, baseline.AlliedRear, facts.OwnReady, baseline.Bottleneck, true);
    }

    private static SiegeForces Classify(AiPolicy policy, double ownFront, double ownRear, double enemyFront,
        double enemyRear, int ready, double alliedFront, double alliedRear, bool ownReady, bool bottleneck, bool complete)
    {
        double friendly = ownFront + ownRear + alliedFront + alliedRear;
        bool overwhelming = complete && ownReady && ready >= policy.SiegeMinimumAttackers
            && friendly >= Math.Max(1, enemyFront + enemyRear) * policy.SiegeAssaultRatio;
        bool supported = complete && ownReady && bottleneck
            && friendly >= Math.Max(1, enemyFront + enemyRear) * policy.BottleneckAssaultRatio;
        return new(ownFront, ownRear, enemyFront, enemyRear, ready, overwhelming, alliedFront, alliedRear, bottleneck, supported);
    }
}
