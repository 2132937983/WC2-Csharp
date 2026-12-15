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
    internal static double EffectiveThreatPower(TacticalUnit unit, double actualDamage)
    {
        var strength = Evaluate(unit);
        return strength.Power * Math.Clamp(actualDamage / Math.Max(1, strength.Output), 0, 1);
    }
    internal static TacticalStrength Evaluate(TacticalUnit unit) => Evaluate(unit.Hp, unit.MaxHp,
        unit.Definition.minAttack, unit.Definition.maxAttack, unit.AttackBonus, unit.Defence);

    internal static TacticalStrength Evaluate(int hp, int maximum, int minAttack, int maxAttack, int attackBonus, int defence)
    {
        if (hp <= 0) return default;
        double output = TacticalRules.Dice(hp, maximum) * Math.Max(1, (minAttack + maxAttack) * .5 + attackBonus);
        double protection = 1 + Math.Max(0, defence) * .12;
        double durability = hp * protection;
        // Preserve the former scale for a 100 HP unarmored unit while letting
        // absolute health distinguish equally armed but differently sized units.
        return new(output, durability, output * Math.Sqrt(hp / 100d) * protection);
    }

}
