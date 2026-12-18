namespace WC2.AI;

/// <summary>Movement and fire are tested together, not inferred from proximity.
/// The future-turn case restores the unit's maximum AP without touching live state.</summary>
internal static class TacticalEngagement
{
    internal static IEnumerable<(int Origin, int Target, int Remaining)> FiringOrigins(TacticalRules rules,
        TacticalArea source, TacticalUnit unit, IReadOnlySet<int> targets, bool nextTurn = false,
        IReadOnlySet<int> within = null)
    {
        var actor = nextTurn ? unit with
        {
            Movement = TacticalUnitStrength.MaximumMovement(unit)
        } : unit;
        int[] orderedWithin = null;
        foreach (var (origin, route) in rules.Reachable(source, actor, within: within))
        {
            if (!ActionMovementRules.CanAttack(actor.Definition.combat.attack, route.Remaining))
                continue;
            // This scope remains fixed throughout one firing-origin query.
            // Circle attacks inspect the same IDs in the same order at every
            // origin; sorting once preserves work charges and partial results.
            if (within != null && actor.Definition.combat.attack.range.shape == COMBAT_RANGE_CIRCLE)
                orderedWithin ??= within.Order().ToArray();
            foreach (int target in rules.Targets(origin, actor, within, orderedWithin))
                if (targets.Contains(target))
                    yield return (origin, target, route.Remaining);
        }
    }
}
