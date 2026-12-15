namespace WC2;

/// <summary>Shared HP/dice boundaries for live combat and detached analysis.
/// Exactly on 50/25/15/5 percent belongs to the lower dice tier.</summary>
public static class CombatDiceRules
{
    public static int Count(int hp, int maximum)
    {
        int percent = hp * 100 / Math.Max(1, maximum);
        return percent > 50 ? 5 : percent > 25 ? 4 : percent > 15 ? 3 : percent > 5 ? 2 : 1;
    }

    public static int AfterDamage(int hp, int maximum, int damage) =>
        damage >= hp ? 0 : Count(hp - damage, maximum);

    public static bool CouldLoseDice(int hp, int maximum, int maximumDamage) =>
        AfterDamage(hp, maximum, maximumDamage) < Count(hp, maximum);
}
