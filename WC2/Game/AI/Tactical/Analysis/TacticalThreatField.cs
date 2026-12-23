namespace WC2.AI;

internal readonly record struct TacticalThreatCell(double Probability, double Damage, int Attackers);

/// <summary>Sparse, snapshot-local threat field.  It indexes only the supplied
/// candidate areas, so a long-range missile does not trigger a full-map scan
/// for every moving unit.  Multiple friendly units in one attacker's envelope
/// dilute that attacker's expected damage instead of turning range into a
/// binary movement veto.</summary>
internal static class TacticalThreatField
{
    internal static TacticalThreatCell ForUnit(TacticalRules rules, int position, TacticalUnit unit)
        => rules.UnitThreat(position, unit);

    internal static TacticalThreatCell ForUnitUncached(TacticalRules rules, int position, TacticalUnit unit)
    {
        var board = rules.Snapshot;
        var areas = (TacticalArea[])board.Areas.Clone();
        var target = areas[position];
        areas[position] = target with
        {
            Owner = board.Country,
            Alliance = board.Alliance,
            Units = target.Units.Append(unit).ToArray()
        };
        var projected = rules.Project(board with { Areas = areas });
        return Build(projected, [position]).GetValueOrDefault(position);
    }

    internal static IReadOnlyDictionary<int, TacticalThreatCell> Build(TacticalRules rules,
        IEnumerable<int> candidateAreas, int radius = -1)
    {
        var board = rules.Snapshot;
        var candidates = candidateAreas.Where(id => id >= 0 && id < board.Areas.Length)
            .Distinct().ToArray();
        var result = candidates.ToDictionary(id => id, _ => new TacticalThreatCell(0, 0, 0));
        if (candidates.Length == 0) return result;
        var candidateSet = candidates.ToHashSet();
        var reverse = rules.ThreatReverseIndex(candidateSet);
        var targetsByAttacker = new Dictionary<long, int[]>();
        foreach (int target in candidates)
            foreach (long key in reverse.Attackers(target))
                targetsByAttacker[key] = targetsByAttacker.GetValueOrDefault(key, [])
                    .Append(target).ToArray();
        foreach (int target in candidates)
        {
            var area = rules.ReadArea(target);
            var defender = area.Units.FirstOrDefault(u => u.Hp > 0);
            if (defender == null) continue;
            foreach (long key in reverse.Attackers(target))
            {
                if (!reverse.TryUnit(key, out int sourceId, out var attacker)
                    || !targetsByAttacker.TryGetValue(key, out var hittable)) continue;
                double share = 1d / Math.Max(1, hittable.Length);
                double damage = rules.Forecast(rules.ReadArea(sourceId), area, attacker with
                {
                    Active = true,
                    Movement = TacticalUnitStrength.MaximumMovement(attacker)
                }, defender).Damage;
                if (damage <= 0) continue;
                var old = result[target];
                result[target] = old with
                {
                    Probability = old.Probability + share,
                    Damage = old.Damage + damage * share,
                    Attackers = old.Attackers + 1
                };
            }
        }
        return result;
    }

    private static bool CanHit(TacticalRules rules, TacticalArea source, TacticalUnit unit, int target)
    {
        if (!rules.CanTarget(source.Id, unit with
        {
            Active = true,
            Movement = TacticalUnitStrength.MaximumMovement(unit)
        }, target)) return false;
        return TacticalThreatAssessment.BestDamage(rules, source, unit,
            new[] { target }.ToHashSet(), new[] { source.Id, target }.ToHashSet(), true) > 0;
    }
}
