namespace WC2.AI;

internal readonly record struct TacticalStrength(double Output, double Durability, double Power);

/// <summary>Common target-independent strength estimate. Uses actual current
/// HP and bonuses, never unit age. Matchups still require the combat forecast.</summary>
internal static class TacticalUnitStrength
{
    /// <summary>Maximum action budget for strategic travel comparisons. Central
    /// entry point for future per-unit movement modifiers.</summary>
    internal static int MaximumMovement(TacticalUnit unit) => unit.Definition.movement;
    internal static double EvaluatePower(TacticalUnit unit) => Evaluate(unit).Power;
    internal static TacticalStrength Evaluate(TacticalUnit unit)
    {
        if (unit.Hp <= 0) return default;
        double output = TacticalRules.Dice(unit.Hp, unit.MaxHp)
            * Math.Max(1, (unit.Definition.minAttack + unit.Definition.maxAttack) * .5 + unit.AttackBonus);
        double protection = 1 + Math.Max(0, unit.Defence) * .12;
        double durability = unit.Hp * protection;
        // Preserve the former scale for a 100 HP unarmored unit while letting
        // absolute health distinguish equally armed but differently sized units.
        return new(output, durability, output * Math.Sqrt(unit.Hp / 100d) * protection);
    }

    internal static bool FavorableExchange(TacticalUnit unit, CombatForecast forecast,
        double utility, double restValue) => unit.Hp > 0 && forecast.Damage > 0
        && forecast.DeathChance <= .2 && utility > restValue;
}
