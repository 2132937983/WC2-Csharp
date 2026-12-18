namespace WC2.AI;

/// <summary>Priority of the protected unit, not the shield. Absolute remaining
/// survivability, wounds and actual local fire exposure determine escort need.
/// A large healthy stack does not outvote one fragile exposed unit by headcount.</summary>
internal static class TacticalEscortPriority
{
    internal static bool CanOperateUnescorted(TacticalUnit unit, TacticalUnit escort, double exposure) =>
        TacticalAmphibiousRoles.FireSupport(unit) && unit.Hp > 0 && escort.Hp > 0
        && exposure <= 0 && unit.Hp >= 120 && unit.Hp >= escort.Hp * .6;

    internal static double Need(TacticalUnit unit, double exposure = 0)
    {
        if (unit.Hp <= 0) return 0;
        double durability = Math.Max(1, TacticalUnitStrength.Evaluate(unit).Durability);
        double need = 1000 / (20 + unit.Hp)
            + (1 - Math.Clamp(unit.Hp / (double)Math.Max(1, unit.MaxHp), 0, 1)) * 3
            + Math.Clamp(exposure / durability, 0, 4) * 60;
        if (!HasCloseCounter(unit) && unit.Hp < 120) need += 80;
        return HasCloseCounter(unit) ? need : need * 1.5;
    }

    internal static bool HasCloseCounter(TacticalUnit unit) => CombatCounterRules.ContainsDistance(
        unit.Definition.combat.counter.range, 0, unit.AirRadius);

    internal static bool Vulnerable(TacticalUnit unit) => unit.Hp > 0
        && (unit.Hp < unit.MaxHp * .5 || !HasCloseCounter(unit));

    internal static double Area(TacticalArea area, double exposure = 0) => area.Units
        .Where(u => !u.Definition.IsNavy() || TacticalAmphibiousRoles.PreferStandoff(u))
        .Select(u => Need(u, exposure)).DefaultIfEmpty(0).Max();
}
