namespace WC2;

public readonly record struct CombatAttackImpact(int MaximumDamage, bool CouldKill, bool CouldLowerDice)
{
    /// <summary>Free fire need not suppress a dice tier. A risky forward reorder
    /// must be able to suppress; a finisher must be able to kill.</summary>
    public bool CouldMatterForReorder(bool hasCounter, bool finishing) =>
        finishing ? CouldKill : !hasCounter || CouldLowerDice;
}

public sealed partial class CFight
{
    /// <summary>Cheap, RNG-free normal-attack upper bound using live combat
    /// parameters. Unknown/airstrike modes defer to the full forecast.</summary>
    public bool TryGetAttackImpact(CArmy attacker, CArmy defender, CArea source, CArea target, out CombatAttackImpact impact)
    {
        impact = default;
        if (attacker?.basicAbilities == null || defender?.basicAbilities == null
            || attacker.basicAbilities.combat.attack.mode is not (COMBAT_ATTACK_DIRECT or COMBAT_ATTACK_PROJECTILE)) return false;
        var (extra, _, rate, radar) = GetAttackDmgParameters(attacker, defender, source, target);
        var (_, defence) = GetArmyExtraAttackDefence(target, defender);
        if (float.IsNaN(rate) || rate < 0) return false;
        long rolledMaximum = attacker.GetNumDices() * ((long)attacker.basicAbilities.maxAttack + extra);
        long rawMaximum = rolledMaximum - (long)defender.GetNumDices() * defence;
        if (rolledMaximum is < int.MinValue or > int.MaxValue || rawMaximum is < int.MinValue or > int.MaxValue) return false;
        int roll = (int)rolledMaximum;
        int raw = (int)rawMaximum;
        if (radar) raw /= 2;
        int maximum = !float.IsInfinity(rate) && raw * rate >= int.MaxValue
            ? int.MaxValue : CombatDamageRules.ResolveRoll(roll, defender.GetNumDices(), defence, rate, radar, defender.hp);
        impact = new(maximum, maximum >= defender.hp,
            CombatDiceRules.CouldLoseDice(defender.hp, defender.maxHp, maximum));
        return true;
    }
}
