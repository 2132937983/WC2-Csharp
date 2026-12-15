namespace WC2.AI;

internal readonly record struct RearCountry(int Id, int Alliance, double Economy, int Units, bool Excluded = false);
internal readonly record struct RearArea(int Id, int Owner, int Alliance, bool Enabled, bool Excluded, int[] Neighbors);

/// <summary>Cheap coalition/economic gate and multi-source border distance.
/// Only decides command ownership; it never changes units or spends resources.</summary>
internal static class TacticalRearDelegation
{
    internal static HashSet<int> Assess(int owner, int alliance, AiPolicy policy, RearCountry[] countries, RearArea[] areas)
    {
        if (policy.RearCommandMode == 0) return [];
        var participants = countries.Where(c => !c.Excluded).ToArray();
        var allies = participants.Where(c => c.Alliance == alliance).ToArray();
        var enemies = participants.Where(c => c.Alliance != alliance).ToArray();
        long totalUnits = allies.Sum(c => (long)c.Units);
        if (enemies.Length == 0 || totalUnits == 0
            || allies.Sum(c => c.Economy) <= enemies.Sum(c => c.Economy) * policy.RearDominanceRatio
            || allies.Where(c => c.Id == owner).Sum(c => (long)c.Units) < totalUnits * policy.RearNationalUnitShare) return [];

        bool Friendly(RearArea a) => a.Enabled && !a.Excluded && a.Owner >= 0 && a.Alliance == alliance;
        var incoming = Enumerable.Range(0, areas.Length).Select(_ => new List<int>()).ToArray();
        foreach (var area in areas)
            foreach (int next in area.Neighbors) incoming[next].Add(area.Id);
        var depth = Enumerable.Repeat(int.MaxValue, areas.Length).ToArray();
        var queue = new Queue<int>();
        foreach (var area in areas.Where(Friendly))
            if (area.Neighbors.Any(id => areas[id].Enabled && !areas[id].Excluded
                && !Friendly(areas[id])))
            { depth[area.Id] = 0; queue.Enqueue(area.Id); }
        while (queue.TryDequeue(out int id))
            foreach (int previous in incoming[id])
                if (Friendly(areas[previous]) && depth[previous] > depth[id] + 1)
                { depth[previous] = depth[id] + 1; queue.Enqueue(previous); }
        int minimum = policy.RearCommandMode == 2 ? policy.RearHoldDepth : policy.RearLegacyDepth;
        return areas.Where(a => a.Owner == owner && Friendly(a) && depth[a.Id] >= minimum).Select(a => a.Id).ToHashSet();
    }
}
