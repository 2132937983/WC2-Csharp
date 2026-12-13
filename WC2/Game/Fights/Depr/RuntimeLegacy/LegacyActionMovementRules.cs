namespace WC2.Depr;

/// <summary>Read-only action-point rules shared by execution, route search and UI previews.
/// A virtual movement balance may be supplied without mutating the unit.</summary>
public static class LegacyActionMovementRules
{
    public static int AfterMove(CArmy army, CArea source, CArea target, int movement)
    {
        if (movement <= 0 || source.info.sea || target.info.sea)
            return 0;
        return Math.Max(0, movement - 1);
    }

    public static bool CanAttack(CArmy army, int movement)
    {
        if (army?.basicAbilities == null || movement <= 0)
            return false;
        var attack = army.basicAbilities.combat.attack;
        return attack.mode != COMBAT_ATTACK_AIRSTRIKE || attack.attackCost <= 0 || movement >= attack.attackCost;
    }

    /// <summary>Normal attacks cost one point, except entrenchments exhaust units lacking
    /// cross-entrenchment. Unit air strikes use their configured cost (nonpositive means all).
    /// Preview omits kill-dependent refunds; settlement supplies the actual kill/stack outcome.</summary>
    public static int AfterAttack(CArmy army, CArea target, int movement,
        bool targetUnitKilled = false, int remainingTargetUnits = 0, int? airStrikeCost = null)
    {
        if (army?.basicAbilities == null || movement <= 0)
            return 0;
        var combat = army.basicAbilities.combat;
        if (airStrikeCost.HasValue || combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE)
        {
            int cost = airStrikeCost ?? combat.attack.attackCost;
            return cost <= 0 ? 0 : Math.Max(0, movement - cost);
        }
        if (target.installationType == ENTRENCHMENT && (combat.traits & ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT) == 0)
            return 0;
        int remaining = Math.Max(0, movement - 1);
        if (combat.movementRestoreAfterKill > 0 && targetUnitKilled && remainingTargetUnits > 0)
            remaining = Math.Min(army.basicAbilities.movement, remaining + combat.movementRestoreAfterKill);
        return remaining;
    }
}
