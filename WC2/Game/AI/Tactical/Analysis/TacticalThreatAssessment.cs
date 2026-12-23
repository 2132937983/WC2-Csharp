namespace WC2.AI;

internal readonly record struct TacticalLocalThreat(double Power, double Damage, int Attackers, int[] Origins, bool Complete);

/// <summary>Bounded next-turn threats to a concrete stack. Range alone is not
/// participation: AP, entry, sea/land rules and actual positive damage must fit.</summary>
internal static class TacticalThreatAssessment
{
    internal static TacticalThreatCell AgainstUnit(TacticalRules rules, int position, TacticalUnit unit)
        => TacticalThreatField.ForUnit(rules, position, unit);

    internal static double BestDamage(TacticalRules rules, TacticalArea enemy, TacticalUnit unit,
        IReadOnlySet<int> targets, IReadOnlySet<int> scope, bool nextTurn)
    {
        double damage = 0;
        var ready = nextTurn ? unit with { Active = true, Movement = TacticalUnitStrength.MaximumMovement(unit) } : unit;
        foreach (var shot in TacticalEngagement.FiringOrigins(rules, enemy, ready, targets, nextTurn, scope))
        {
            var target = rules.ReadArea(shot.Target);
            if (target.Units.Length == 0) continue;
            damage = Math.Max(damage, rules.Forecast(rules.ReadArea(shot.Origin), target,
                ready with { Movement = shot.Remaining }, target.Units[0]).Damage);
        }
        return damage;
    }

    internal static TacticalLocalThreat Against(TacticalRules rules, int position)
    {
        var board = rules.Snapshot;
        int radius = board.Policy.OccupationThreatMode == 0 ? 2 : board.Policy.OccupationThreatRadius;
        var scope = rules.Distances(position, radius).Select(p => p.Id).ToHashSet();
        var targets = new HashSet<int> { position };
        double power = 0, damage = 0;
        int count = 0;
        var origins = new List<int>();
        foreach (int id in scope.Order())
        {
            var enemy = rules.ReadArea(id);
            if (!rules.Hostile(enemy)) continue;
            foreach (var unit in enemy.Units)
            {
                if (!rules.TryWork()) return new(power, damage, count, origins.ToArray(), false);
                double incoming = BestDamage(rules, enemy, unit, targets, scope, true);
                if (incoming <= 0) continue;
                power += TacticalUnitStrength.EffectiveThreatPower(unit, incoming); damage += incoming; count++;
                origins.Add(id);
            }
        }
        return new(power, damage, count, origins.Distinct().ToArray(), !rules.Exhausted);
    }
}
