namespace WC2.AI;

/// <summary>Compact next-turn attack coverage.  The bitset is the reusable
/// topology layer; HP, probability and damage remain in the dynamic threat
/// field and are never stored here.</summary>
internal sealed class TacticalAttackCoverage(int areaCount, ulong[] bits)
{
    internal int AreaCount => areaCount;
    internal bool Contains(int area)
        => area >= 0 && area < areaCount && (bits[area >> 6] & (1UL << (area & 63))) != 0;

    internal static TacticalAttackCoverage Build(TacticalRules rules, TacticalArea source,
        TacticalUnit unit, IReadOnlySet<int> candidates = null)
    {
        int count = rules.Snapshot.Areas.Length;
        var bits = new ulong[(count + 63) >> 6];
        var ready = unit with { Active = true, Movement = TacticalUnitStrength.MaximumMovement(unit) };
        if (candidates != null)
            foreach (int id in candidates)
                if (rules.CanTarget(source.Id, ready, id))
                    bits[id >> 6] |= 1UL << (id & 63);
        foreach (int id in rules.Reachable(source, ready, nextTurn: true).Keys)
        {
            if (candidates != null && !candidates.Contains(id)) continue;
            if (!rules.CanTarget(source.Id, ready, id)) continue;
            bits[id >> 6] |= 1UL << (id & 63);
        }
        return new(count, bits);
    }
}
