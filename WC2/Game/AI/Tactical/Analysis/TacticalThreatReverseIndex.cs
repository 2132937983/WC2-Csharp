namespace WC2.AI;

/// <summary>Lazy reverse lookup for the forward attack bitsets.  It stores
/// only unit keys per queried area; unit snapshots remain owned by the board.
/// The index is intentionally candidate-scoped rather than a permanent map-wide
/// array, so empty and irrelevant terrain costs nothing.</summary>
internal sealed class TacticalThreatReverseIndex
{
    private readonly Dictionary<int, long[]> attackers;
    private readonly Dictionary<long, (int Area, TacticalUnit Unit)> units;

    private TacticalThreatReverseIndex(Dictionary<int, long[]> attackers,
        Dictionary<long, (int Area, TacticalUnit Unit)> units)
    {
        this.attackers = attackers;
        this.units = units;
    }

    internal IReadOnlyList<long> Attackers(int area) =>
        attackers.TryGetValue(area, out var keys) ? keys : Array.Empty<long>();

    internal bool TryUnit(long key, out int area, out TacticalUnit unit)
    {
        if (units.TryGetValue(key, out var value))
        {
            area = value.Area;
            unit = value.Unit;
            return true;
        }
        area = -1;
        unit = null;
        return false;
    }

    internal static TacticalThreatReverseIndex Build(TacticalRules rules,
        IEnumerable<int> candidateAreas)
    {
        var candidates = candidateAreas.Distinct().ToHashSet();
        var reverse = new Dictionary<int, List<long>>();
        var units = new Dictionary<long, (int Area, TacticalUnit Unit)>();
        foreach (var source in rules.Snapshot.Areas.Where(a => a.Enabled && !a.Spectator
            && rules.Hostile(a) && a.Units.Length > 0))
            foreach (var unit in source.Units.Where(u => u.Hp > 0))
            {
                if (!rules.TryWork()) break;
                var coverage = rules.AttackCoverage(source, unit, candidates);
                if (unit.Hp <= 0) continue;
                units[unit.Key] = (source.Id, unit);
                foreach (int area in candidates)
                    if (coverage.Contains(area))
                    {
                        if (!reverse.TryGetValue(area, out var list))
                            reverse[area] = list = new();
                        list.Add(unit.Key);
                    }
            }
        return new(reverse.ToDictionary(p => p.Key, p => p.Value.Distinct().ToArray()), units);
    }
}
