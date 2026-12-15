namespace WC2;

/// <summary>Pure damage arithmetic after the roll. Range queries and RNG stay
/// with their existing callers; previews use the same integer/radar ordering.</summary>
public static class CombatDamageRules
{
    public static int ResolveRoll(int rolledAttack, int defenderDice, int defence,
        float rate, bool radarHalve, int defenderHp)
    {
        int damage = rolledAttack - defence * defenderDice;
        if (radarHalve) damage /= 2;
        if (float.IsInfinity(rate)) return Math.Max(1, defenderHp);
        return Math.Max(1, (int)(damage * rate));
    }
}
