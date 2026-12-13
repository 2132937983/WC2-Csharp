namespace WC2.AI;

/// <summary>Movement and fire are tested together, not inferred from proximity.
/// The future-turn case restores the unit's maximum AP without touching live state.</summary>
internal static class TacticalEngagement
{
    internal static IEnumerable<(int Origin, int Target, int Remaining)> FiringOrigins(TacticalRules rules,
        TacticalArea source, TacticalUnit unit, IReadOnlySet<int> targets, bool nextTurn = false,
        IReadOnlySet<int> within = null)
    {
        var actor = nextTurn ? unit with { Movement = TacticalUnitStrength.MaximumMovement(unit) } : unit;
        foreach (var (origin, route) in rules.Reachable(source, actor, within: within))
        {
            if (!ActionMovementRules.CanAttack(actor.Definition.combat.attack, route.Remaining)) continue;
            foreach (int target in rules.Targets(origin, actor, within))
                if (targets.Contains(target)) yield return (origin, target, route.Remaining);
        }
    }
}
