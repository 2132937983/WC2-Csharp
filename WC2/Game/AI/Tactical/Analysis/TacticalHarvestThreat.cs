namespace WC2.AI;

/// <summary>Local, capability-based harvest threat. It measures how much
/// movement can be recycled by enemy harvesters next turn, rather than counting
/// a named unit class or treating every enemy as equally dangerous.</summary>
internal static class TacticalHarvestThreat
{
    internal static double For(TacticalRules rules, TacticalArea defended)
    {
        var scope = rules.Distances(defended.Id, 3, coastalRings: true).Select(p => p.Id).ToHashSet();
        double total = 0;
        foreach (var area in scope.Select(rules.ReadArea).Where(a => rules.Hostile(a) && !a.Busy))
        foreach (var unit in area.Units.Where(u => u.Hp > 0 && u.Definition.combat.movementRestoreAfterKill > 0))
        {
            if (!rules.TryWork()) return total;
            int movement = TacticalUnitStrength.MaximumMovement(unit);
            if (movement <= 0 || !ActionMovementRules.CanAttack(unit.Definition.combat.attack, movement)) continue;
            var ready = unit with { Movement = movement, Active = true };
            bool canReach = rules.Reachable(area, ready, nextTurn: true, within: scope)
                .Any(p => rules.Targets(p.Key, ready).Contains(defended.Id));
            if (!canReach) continue;
            var strength = TacticalUnitStrength.Evaluate(unit);
            total += movement * (strength.Power + strength.Output * .5);
        }
        return total;
    }
}
