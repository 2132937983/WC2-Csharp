namespace WC2;

/// <summary>Read-only action-point rules shared by execution, route search and UI previews.
/// A virtual movement balance may be supplied without mutating the unit.</summary>
public static class ActionMovementRules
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
        return CanAttack(army.basicAbilities.combat.attack, movement);
    }

    /// <summary>Detached planners use the same action-cost gate as live units.</summary>
    public static bool CanAttack(ArmyCombatProfile attack, int movement) => movement > 0 && attack != null
        && (attack.mode != COMBAT_ATTACK_AIRSTRIKE || attack.attackCost <= 0 || movement >= attack.attackCost);

    /// <summary>Normal attacks cost one point, except entrenchments exhaust units lacking
    /// cross-entrenchment. Unit air strikes use their configured cost (nonpositive means all).
    /// Kill refunds and occupation costs are settled separately by SettleNormalBattle.</summary>
    public static int AfterAttack(CArmy army, CArea target, int movement, int? airStrikeCost = null)
    {
        if (army?.basicAbilities == null || movement <= 0)
            return 0;
        var combat = army.basicAbilities.combat;
        if (airStrikeCost.HasValue || combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE)
        {
            int cost = airStrikeCost ?? combat.attack.attackCost;
            return cost <= 0 ? 0 : Math.Max(0, movement - cost);
        }
        return AfterAttack(combat.attack, combat.traits, target.installationType, movement);
    }

    /// <summary>Detached form of the same attack cost, excluding kill refunds
    /// and occupation. Planners must not assume repeated fire through a trench.</summary>
    public static int AfterAttack(ArmyCombatProfile attack, uint traits, INSTALLATION_TYPE installation, int movement)
    {
        if (attack == null || movement <= 0) return 0;
        if (attack.mode == COMBAT_ATTACK_AIRSTRIKE)
            return attack.attackCost <= 0 ? 0 : Math.Max(0, movement - attack.attackCost);
        return AfterNormalAttack(movement, ExhaustsNormalAttack(installation, traits));
    }

    /// <summary>Stationary attacks affordable from AP alone; no kill refunds,
    /// survival or future damage are promised by this upper-bound query.</summary>
    public static int AttackOpportunities(ArmyCombatProfile attack, uint traits, INSTALLATION_TYPE installation, int movement)
    {
        int count = 0;
        while (CanAttack(attack, movement))
        {
            count++;
            int after = AfterAttack(attack, traits, installation, movement);
            if (after >= movement) break;
            movement = after;
        }
        return count;
    }

    public static bool ExhaustsNormalAttack(INSTALLATION_TYPE installation, uint traits) => installation == ENTRENCHMENT
        && (traits & ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT) == 0;

    public static int AfterNormalAttack(int movement, bool exhaust) => exhaust ? 0 : Math.Max(0, movement - 1);

    /// <summary>One root action's ledger. Refund is once per battle, then an actual advance
    /// pays its declared cost. Forced exhaustion takes precedence over any kill refund.</summary>
    public static AttackMovementSettlement SettleNormalBattle(int startingMovement, bool exhaust,
        int maximumMovement, int killRefund, bool hadKill, int additionalCost, int occupationCost)
    {
        int balance = AfterNormalAttack(startingMovement, exhaust);
        int attackSpent = startingMovement - balance;
        int additionalSpent = Math.Min(balance, Math.Max(0, additionalCost));
        balance -= additionalSpent;
        int refunded = 0;
        if (!exhaust && hadKill && killRefund > 0)
        {
            int restored = Math.Min(maximumMovement, balance + killRefund);
            refunded = Math.Max(0, restored - balance);
            balance = restored;
        }
        int advanceSpent = Math.Min(balance, Math.Max(0, occupationCost));
        return new(balance - advanceSpent, attackSpent, additionalSpent, refunded, advanceSpent);
    }
}

public readonly record struct AttackMovementSettlement(int Remaining, int AttackSpent,
    int AdditionalSpent, int Refunded, int OccupationSpent);
