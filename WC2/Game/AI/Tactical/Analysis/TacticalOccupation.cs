namespace WC2.AI;

internal readonly record struct OccupationRisk(int Attackers, double Power, double Damage, bool Complete);

/// <summary>Bounded local assessment after occupation. Basic mode counts nearby
/// enemy strength; advanced mode tests next-turn move/range/cost and retaliation.</summary>
internal static class TacticalOccupation
{
    internal static OccupationRisk Assess(TacticalRules rules, TacticalArea source,
        TacticalArea destination, TacticalUnit unit)
    {
        var board = rules.Snapshot;
        int radius = board.Policy.OccupationThreatMode == 0 ? 2 : board.Policy.OccupationThreatRadius;
        var local = rules.Distances(destination.Id, radius, coastalRings: true).Select(p => p.Id).ToHashSet();
        if (rules.Exhausted || local.Count >= board.Policy.SearchNodes)
            return new(0, 0, 0, false);
        int attackers = 0;
        double power = 0, damage = 0;
        TacticalArea[] areas = null;
        TacticalRules projected = null;
        HashSet<int> target = null;
        bool forecast = board.Policy.OccupationThreatMode == 1 || board.PostAttackPlanning;
        void PrepareProjection()
        {
            areas = (TacticalArea[])board.Areas.Clone();
            areas[source.Id] = source with
            {
                Units = source.Units.Where(u => u.Key != unit.Key).ToArray()
            };
            var arriving = source.Id == destination.Id ? areas[destination.Id] : destination;
            areas[destination.Id] = arriving with
            {
                Owner = board.Country,
                Alliance = board.Alliance,
                Units = arriving.Units.Where(u => u.Key != unit.Key).Append(unit).ToArray()
            };
            projected = rules.Project(board with
            {
                Areas = areas
            });
            target = [destination.Id];
        }
        foreach (int id in local.Order())
        {
            var enemy = rules.ReadArea(id);
            if (!rules.Hostile(enemy))
                continue;
            foreach (var actor in enemy.Units)
            {
                if (!rules.TryWork())
                    return new(attackers, power, damage, false);
                double incoming = 0;
                if (forecast)
                {
                    if (projected == null)
                        PrepareProjection();
                    bool hits = false;
                    foreach (var shot in TacticalEngagement.FiringOrigins(projected, enemy, actor,
                        target, nextTurn: true, within: local))
                    {
                        double actual = projected.Forecast(areas[shot.Origin], areas[destination.Id],
                            actor with
                            {
                                Movement = shot.Remaining
                            }, unit).Damage;
                        if (actual <= 0)
                            continue;
                        hits = true;
                        if (board.Policy.OccupationThreatMode == 0)
                        {
                            incoming = TacticalUnitStrength.Evaluate(actor).Output;
                            break;
                        }
                        incoming = Math.Max(incoming, actual);
                    }
                    // FiringOrigins follows movement routes, but a ranged
                    // unit may already be in its firing position.  Preserve a
                    // direct geometry check for that case (notably rockets
                    // two land tiles away from a newly embarked passenger).
                    if (!hits && projected.CanTarget(enemy.Id, actor with
                    {
                        Movement = TacticalUnitStrength.MaximumMovement(actor),
                        Active = true
                    }, destination.Id))
                    {
                        var actual = projected.Forecast(areas[enemy.Id], areas[destination.Id], actor with
                        {
                            Movement = TacticalUnitStrength.MaximumMovement(actor),
                            Active = true
                        }, unit).Damage;
                        if (actual > 0)
                        {
                            hits = true;
                            incoming = actual;
                        }
                    }
                    if (projected.Exhausted)
                        return new(attackers, power, damage, false);
                    if (!hits)
                        continue;
                }
                attackers++;
                power += TacticalUnitStrength.Evaluate(actor).Power;
                damage += projected == null ? TacticalUnitStrength.Evaluate(actor).Output : incoming;
            }
        }
        return new(attackers, power, damage, !rules.Exhausted);
    }
}
