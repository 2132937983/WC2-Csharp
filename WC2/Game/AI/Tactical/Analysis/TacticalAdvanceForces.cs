namespace WC2.AI;

internal readonly record struct AdvanceForces(double FriendlyPower, double FriendlyHp,
    double EnemyPower, double Incoming, int Participants, bool Complete);

/// <summary>Observe a proposed formation, then search around the enemies it
/// pressures. Opposite-side allies count once if they can actually participate;
/// enemy units count as threats only if they can fire on a proposed contact tile.</summary>
internal static class TacticalAdvanceForces
{
    internal static AdvanceForces Assess(TacticalRules rules, IEnumerable<int> targetIds,
        IEnumerable<int> positions, IReadOnlySet<long> deployed, IReadOnlySet<int> committedAreas = null)
    {
        var board = rules.Snapshot;
        var targets = targetIds.ToHashSet();
        var contact = positions.Where(id => rules.ReadArea(id).Units.Length > 0).ToHashSet();
        // Search outward from both sides of the proposed engagement. Merely
        // increasing a radius around our original foothold misses pincer allies.
        int radius = board.Policy.OccupationThreatMode == 0 ? 2 : board.Policy.OccupationThreatRadius;
        var danger = contact.SelectMany(id => rules.Distances(id, radius, coastalRings: true))
            .Select(p => p.Id).Concat(targets).ToHashSet();
        targets.UnionWith(danger.Where(id => !rules.ReadArea(id).Sea && rules.Hostile(rules.ReadArea(id))
            && rules.ReadArea(id).Units.Length > 0));
        var support = targets.SelectMany(id => rules.Distances(id, 2, coastalRings: true))
            .Select(p => p.Id).Concat(contact).ToHashSet();
        var scope = support.Concat(danger).ToHashSet();
        double friendlyPower = 0, friendlyHp = 0, enemyPower = 0, incoming = 0;
        int participants = 0;
        foreach (int id in support.Order())
        {
            var ally = rules.ReadArea(id);
            if (!rules.Friendly(ally) || ally.Busy) continue;
            // Regional plans may commit only their own assigned reserves. Allied
            // fire still counts when it can actually participate; these are not
            // units or treasury that this country can dispatch a second time.
            if (ally.Owner == board.Country && committedAreas != null && !committedAreas.Contains(id)) continue;
            foreach (var unit in ally.Units)
            {
                if (!rules.TryWork()) return Result(false);
                if (!deployed.Contains(unit.Key))
                {
                    if (TacticalTransportPlanner.PassengerAtSea(ally, unit)) continue;
                    bool direct = ActionMovementRules.CanAttack(unit.Definition.combat.attack,
                        TacticalUnitStrength.MaximumMovement(unit)) && rules.Targets(id, unit, scope).Any(targets.Contains);
                    if (!direct)
                    {
                        // A last guard may fire from home, but cannot be assumed
                        // to leave it. Nor may another engagement donate its screen.
                        if (ally.Units.Length <= 1 && ally.StrategicValue >= board.Policy.GarrisonValueThreshold
                            || TacticalPositioning.ContactEnemies(rules, ally).Any(e => !targets.Contains(e.Id))) continue;
                        int movement = TacticalCoalition.AvailableMovement(board, ally, unit);
                        if (movement <= 0 || !TacticalEngagement.FiringOrigins(rules, ally,
                            unit with { Movement = movement }, targets, within: scope).Any()) continue;
                    }
                }
                double weight = TacticalCoalition.WeightAgainst(board, ally, targets);
                if (weight <= 0) continue;
                friendlyPower += TacticalUnitStrength.EvaluatePower(unit) * weight;
                friendlyHp += unit.Hp * weight;
                participants++;
            }
        }
        foreach (int id in danger.Order())
        {
            var enemy = rules.ReadArea(id);
            if (!rules.Hostile(enemy)) continue;
            foreach (var unit in enemy.Units)
            {
                if (!rules.TryWork()) return Result(false);
                double damage = 0;
                bool hits = false;
                foreach (var shot in TacticalEngagement.FiringOrigins(rules, enemy, unit, contact,
                    nextTurn: true, within: scope))
                {
                    var origin = rules.ReadArea(shot.Origin);
                    var destination = rules.ReadArea(shot.Target);
                    double actual = rules.Forecast(origin, destination,
                        unit with { Movement = shot.Remaining }, destination.Units[0]).Damage;
                    if (actual <= 0) continue;
                    hits = true;
                    damage = Math.Max(damage, actual);
                    if (board.Policy.OccupationThreatMode == 0) break;
                }
                if (!hits) continue;
                var strength = TacticalUnitStrength.Evaluate(unit);
                enemyPower += TacticalUnitStrength.EffectiveThreatPower(unit, damage);
                incoming += board.Policy.OccupationThreatMode == 0 ? strength.Output : damage;
            }
        }
        return Result(!rules.Exhausted);

        AdvanceForces Result(bool complete) => new(friendlyPower, friendlyHp, enemyPower, incoming, participants, complete);
    }
}
