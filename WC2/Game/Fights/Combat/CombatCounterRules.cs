namespace WC2;

/// <summary>Read-only counter eligibility shared by combat, AI and confirmation previews.
/// Does not roll dice, consume movement or mutate the unit definition.</summary>
public static class CombatCounterRules
{
    private static bool IsWithinCounterRange(ArmyCombatRange range, float distance, CCountry defenderCountry)
        => ContainsDistance(range, distance, defenderCountry?.AirstrikeRadius());

    /// <summary>Range-only query shared with role/protection assessment. Close
    /// normal engagements use distance zero, irrespective of the unit's ID.</summary>
    public static bool ContainsDistance(ArmyCombatRange range, double distance, double? countryRadius = null)
    {
        float minRange = (float)range.minRange;
        float maxRange = (float)range.maxRange;
        if (range.shape == COMBAT_RANGE_CIRCLE)
        {
            minRange /= 10.0f;
            if (range.radiusFromCountry && countryRadius.HasValue)
            {
                maxRange = (float)countryRadius.Value;
            }
            else
            {
                maxRange /= 10.0f;
            }
        }

        if (maxRange < minRange || distance < minRange)
        {
            return false;
        }
        return range.maxInclusive ? distance <= maxRange : distance < maxRange;
    }

    public static bool CanCounter(CArmy startArmy, CArmy targetArmy, CArea startArea, CArea targetArea,
        int topologicalDistance = -1)
    {
        if (startArmy == null || targetArmy == null || startArea == null || targetArea == null ||
            startArmy.basicAbilities == null ||
            targetArmy.basicAbilities == null)
        {
            return false;
        }

        ArmyCombatProfile attack = startArmy.basicAbilities.combat.attack;
        ArmyCombatProfile counter = targetArmy.basicAbilities.combat.counter;
        ArmyCombatRange counterRange = counter.range.Clone();

        // A fort raises the defender's maximum counter range to one step. Only the copy used by this
        // fight changes, not the unit definition and not the minimum range. Circle ranges keep their
        // own unit conversion; the correction value is always 1000.
        if (targetArea.installationType == FORT && counterRange.maxRange < 1000)
        {
            counterRange.maxRange = 1000;
        }

        // air strikes do not counter; normal fights only use the defender's range configuration
        if (attack.mode == COMBAT_ATTACK_AIRSTRIKE)
        {
            return false;
        }

        float engagementDistance = 0.0f;
        if (attack.engagementMode == COMBAT_ENGAGEMENT_PROJECTILE)
        {
            if (counterRange.shape == COMBAT_RANGE_GRAPH)
            {
                if (topologicalDistance < 0)
                {
                    topologicalDistance = g_Scene.GetTopologicalDistance(startArea.id, targetArea.id);
                }
                if (topologicalDistance < 0)
                {
                    return false;
                }

                float attackMaxRange = (float)attack.range.maxRange;
                if (attack.range.radiusFromCountry && startArmy.country != null)
                {
                    // the airport radius is in map units; convert to the 1000 = one step scale
                    attackMaxRange = startArmy.country.AirstrikeRadius() * 10.0f;
                }
                if (attack.range.shape == COMBAT_RANGE_CIRCLE)
                {
                    // The attacker's circle range was already validated when the target was selected.
                    // A graph counter must use the real topology distance rather than being capped by
                    // the attacker's map-coordinate radius, otherwise distant targets counter by mistake.
                    engagementDistance = (float)topologicalDistance * 1000.0f;
                }
                else
                {
                    // When both sides use graph ranges, keep the engagement inside the attacker's
                    // configured maximum range, matching the C++ remake.
                    engagementDistance = Math.Min(attackMaxRange, (float)topologicalDistance * 1000.0f);
                }
            }
            else
            {
                // circle counter range: the engagement distance is the plain map distance
                engagementDistance = g_Scene.GetTwoAreasDistance(startArea.id, targetArea.id);
            }
        }

        return IsWithinCounterRange(counterRange, engagementDistance, targetArea.country);
    }

}
