namespace WC2.AI;

/// <summary>Evaluate virtual deployments through the game's shared encirclement
/// rule. AI never hardcodes a separate "all neighbors" test.</summary>
internal static class TacticalEncirclement
{
    /// <summary>Sea flanks use the same rule as land flanks. This tests the
    /// resulting ring, not a map id, a particular city, or a separate coastal rule.</summary>
    internal static bool ClosesSeaGap(TacticalRules rules, TacticalArea gap)
    {
        if (!gap.Sea || gap.Units.Length > 0) return false;
        var board = rules.Snapshot;
        foreach (int id in gap.Neighbors)
        {
            var target = rules.ReadArea(id);
            if (!target.Enabled || target.Sea || !rules.Hostile(target) || target.Units.Length == 0) continue;
            if (EncirclementRules.Evaluate(target.Alliance, target.Neighbors.Select(n =>
            {
                var neighbor = rules.ReadArea(n);
                return n == gap.Id ? new EncirclementNeighbor(board.Alliance, true, false)
                    : new EncirclementNeighbor(neighbor.Owner < 0 ? null : neighbor.Alliance,
                        neighbor.Units.Length > 0, neighbor.Spectator);
            })).Encircled) return true;
        }
        return false;
    }

    internal static bool HoldsSeaRing(TacticalRules rules, TacticalArea source)
    {
        if (!source.Sea || source.Units.Length != 1) return false;
        return source.Neighbors.Select(rules.ReadArea).Any(target => rules.Hostile(target)
            && target.Units.Length > 0 && Evaluate(rules.ReadArea, target).Encircled);
    }

    private static EncirclementEvaluation Evaluate(Func<int, TacticalArea> read, TacticalArea area) =>
        EncirclementRules.Evaluate(area.Owner < 0 ? null : area.Alliance,
            area.Neighbors.Select(id => new EncirclementNeighbor(
                read(id).Owner < 0 ? null : read(id).Alliance, read(id).Units.Length > 0, read(id).Spectator)));

    internal static double Change(TacticalSnapshot before, TacticalArea[] after, params int[] changed) =>
        Change(before, id => after[id], changed);

    private static double Change(TacticalSnapshot before, Func<int, TacticalArea> after, params int[] changed)
    {
        double score = 0;
        foreach (int id in changed.SelectMany(n => before.Areas[n].Neighbors.Prepend(n)).Distinct())
        {
            var area = after(id);
            if (area.Units.Length == 0 || area.Owner < 0 || area.Alliance == (int)NEUTRAL || area.Spectator) continue;
            var was = Evaluate(id => before.Areas[id], before.Areas[id]);
            var now = Evaluate(after, area);
            double strength = area.Units.Sum(TacticalCombatPlanner.Strength);
            double Value(EncirclementEvaluation state) => Math.Pow(state.Progress, 4) * (6 + strength * .15)
                + (state.Encircled ? 20 + strength * .6 : 0);
            score += (Value(now) - Value(was)) * (area.Alliance == before.Alliance ? -1 : 1);
        }
        return score;
    }

    internal static double MoveValue(TacticalSnapshot before, TacticalArea source, TacticalArea target, TacticalUnit unit,
        TacticalReadSet reads = null)
    {
        reads?.Ring(before, source.Id, target.Id);
        var leaving = source with { Units = source.Units.Where(u => u.Key != unit.Key).ToArray() };
        var arriving = target with
        {
            Owner = before.Country, Alliance = before.Alliance, Units = target.Units.Append(unit).ToArray()
        };
        return Change(before, id => id == source.Id ? leaving : id == target.Id ? arriving : before.Areas[id],
            source.Id, target.Id);
    }

    /// <summary>Refresh affected virtual morale after a completed action. Captured
    /// attack bonuses include morale, so adjust only its changed contribution.</summary>
    internal static void Refresh(TacticalArea[] areas, params int[] changed)
    {
        foreach (int id in changed.SelectMany(n => areas[n].Neighbors.Prepend(n)).Distinct())
        {
            var area = areas[id];
            bool surrounded = Evaluate(id => areas[id], area).Encircled;
            areas[id] = area with
            {
                Units = area.Units.Select(unit =>
                {
                    int morale = surrounded ? (int)MORALE_UPSET
                        : unit.Morale == (int)MORALE_UPSET && unit.MoraleTurns < 1 ? (int)MORALE_NORMAL : unit.Morale;
                    int Bonus(int value) => value == (int)MORALE_HIGH ? 1 : value == (int)MORALE_UPSET ? -1 : 0;
                    return unit with
                    {
                        Morale = morale, MoraleTurns = morale == (int)MORALE_HIGH ? unit.MoraleTurns : 0,
                        AttackBonus = unit.AttackBonus + Bonus(morale) - Bonus(unit.Morale)
                    };
                }).ToArray()
            };
        }
    }
}
