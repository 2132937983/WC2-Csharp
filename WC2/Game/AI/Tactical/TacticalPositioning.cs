namespace WC2.AI;

internal static class TacticalPositioning
{
    /// <summary>Only units unable to hit the actual adjacent enemy pay this
    /// exposure cost. A legal retreat-and-fire competes against firing behind it.</summary>
    internal static double ContactRisk(TacticalRules rules, TacticalArea position, TacticalUnit unit)
    {
        double threat = 0;
        var range = unit.Definition.combat.attack.range;
        foreach (int id in position.Neighbors)
        {
            var enemy = rules.ReadArea(id);
            if (!rules.Hostile(enemy) || enemy.Units.Length == 0) continue;
            double distance = range.shape == COMBAT_RANGE_CIRCLE
                ? Math.Sqrt(Math.Pow(position.X - enemy.X, 2) + Math.Pow(position.Y - enemy.Y, 2)) : 1000;
            double min = range.shape == COMBAT_RANGE_CIRCLE ? range.minRange / 10d : range.minRange;
            // This incentive exists only for a minimum-range blind spot, not for
            // every reason a unit might be unable to attack an adjacent enemy.
            if (distance < min) threat += enemy.Units.Sum(TacticalCombatPlanner.Strength);
        }
        return Math.Min(100, threat * unit.Value / Math.Max(1, unit.MaxHp) * .65);
    }

    internal static TacticalArea[] ContactEnemies(TacticalRules rules, TacticalArea area) =>
        area.Neighbors.Select(rules.ReadArea)
            .Where(a => a.Enabled && rules.Hostile(a) && a.Units.Length > 0).ToArray();

    /// <summary>A unit already in contact does not abandon its local engagement
    /// to fire at an unrelated cheap target. Blind-spot units may retreat and fire.</summary>
    internal static bool LocalAttack(TacticalArea[] enemies, int target) =>
        enemies.Length == 0 || enemies.Any(a => a.Id == target);

    /// <summary>Defensive front selection is separate from choosing an attacker.
    /// It is considered after this area's useful offensive/movement options run out.</summary>
    internal static TacticalProposal Guard(TacticalRules rules, TacticalArea area,
        IReadOnlyList<TacticalProposal> actions)
    {
        double rest = actions.Where(p => p.Source == area.Id && p.Action == AiAction.Hold)
            .Select(p => p.Score).DefaultIfEmpty(0).Max();
        if (area.Busy || area.Units.Length < 2 || actions.Any(p => p.Source == area.Id
            && p.Action is AiAction.Move or AiAction.Attack && p.Score > rest)) return null;
        // Absolute remaining HP dominates. Defence can decide a close contest,
        // but even extreme bonuses cannot hide a badly wounded unit behind its
        // counterattack output. Quiet and exhausted stacks need cleanup as well.
        var sorted = area.Units.OrderByDescending(u => u.Hp).ThenByDescending(u => u.Defence)
            .ThenBy(u => u.Slot).ToArray();
        if (area.Units.SequenceEqual(sorted)) return null;
        // Move-to-front in reverse order yields the complete desired stack,
        // including a misplaced second/third unit when the first is already right.
        var orders = sorted.Reverse().Select(u => new TacticalCommand(AiAction.Front,
            area.Id, area.Id, u.Key));
        return new(AiAction.Front, area.Id, area.Id, sorted[0].Slot, sorted[0].Key,
            10, "restore defensive stack order", Sequence: new(orders));
    }
}
