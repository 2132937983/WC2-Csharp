namespace WC2.AI;

internal static partial class TacticalPreferences
{
    /// <summary>Recruitment preferences apply equally to an immediate purchase
    /// and a recruit nested in a build, vacancy or landing sequence. Capability
    /// estimates and the mission demand are supplied by the caller.</summary>
    internal static double RecruitValue(AiPolicy policy, TacticalCard acquisition, TacticalMission mission,
        TacticalCapability ability, TacticalCapability harvestAbility, double contextBonus)
    {
        var unit = acquisition.Recruit;
        double cost = Math.Max(0, acquisition.Money + acquisition.Industry * 2d);
        double efficiency = 150 / (150 + cost);
        double defence = Math.Min(120, ability.Durability * .3
            + unit.Hp / Math.Max(5, ability.Incoming) * 10) * efficiency;
        double assault = Math.Max(0, ability.Output * 1.25 + ability.Durability * .08 - ability.CounterLoss * .45
            + ability.AttackContinuity * policy.RecruitAttackContinuityWeight);
        double expansion = (ability.Expansion * 14 + (ability.Expansion > 0
            ? TacticalUnitStrength.MaximumMovement(unit) * 6 : 0)) * efficiency;
        double difficulty = mission.HarvestEnemyPower / (mission.HarvestEnemyPower + policy.RecruitHarvestStrengthReference);
        // Role demand and role quality are separate: strong opposition raises
        // the value of real effective output and survival, without rolling for
        // more harvesters or discarding the full purchase price elsewhere.
        double harvestQuality = difficulty * (harvestAbility.Output * policy.RecruitHarvestOutputWeight
            + ability.Durability * policy.RecruitHarvestDurabilityWeight);
        // Very small idle value: quiet regions do not buy endless powerful
        // troops solely because their printed HP/attack is large.
        return contextBonus
            + policy.RecruitAssaultWeight * mission.Assault * assault
            + policy.RecruitDefenceWeight * mission.Defence * defence
            + policy.RecruitExpansionWeight * mission.Expansion * expansion
            + policy.RecruitEncirclementWeight * mission.Encirclement * Math.Min(100, ability.Encirclement)
            + mission.SiegeReinforcementNeed * SiegeReinforcementValue(ability, policy)
            // A stalled front needs enough real strength to cross the formation
            // threshold, even if this new unit cannot fire on its birth tile.
            + (mission.FrontlineDeficit > 0 && !unit.Definition.IsNavy()
                ? Math.Min(100, Math.Min(mission.FrontlineDeficit, TacticalUnitStrength.EvaluatePower(unit)) * .8)
                    * efficiency : 0)
            + (unit.Definition.combat.movementRestoreAfterKill > 0 && harvestAbility.Output > 0
                ? policy.RecruitHarvestWeight * mission.Harvest
                    * (Math.Min(90, 20 + harvestAbility.Output * .6 + ability.Durability * .08) + harvestQuality)
                    * Math.Clamp(1 - harvestAbility.CounterLoss / Math.Max(1, unit.Hp), 0, 1) : 0);
    }
    internal static double HarvestProbability(int enemyUnits, int present, AiPolicy policy)
    {
        double covered = present * (double)policy.RecruitHarvestEnemiesPerUnit
            + policy.RecruitHarvestEnemyIncrement * (double)present * (present - 1) / 2;
        double nextGroup = policy.RecruitHarvestEnemiesPerUnit
            + (double)present * policy.RecruitHarvestEnemyIncrement;
        return Math.Clamp((enemyUnits - covered) / nextGroup, 0, 1);
    }

    internal static double HarvestRoll(int country, int turn, int present)
    {
        unchecked
        {
            uint sample = (uint)country * 0x9e3779b9u ^ (uint)turn * 0x85ebca6bu
                ^ (uint)present * 0xc2b2ae35u ^ 0x72656170u;
            sample ^= sample >> 16;
            sample *= 0x7feb352du;
            sample ^= sample >> 15;
            sample *= 0x846ca68bu;
            sample ^= sample >> 16;
            return sample / 4294967296d;
        }
    }
    /// <summary>Marginal enhancement preference, shared by standalone and nested purchases.</summary>
    internal static double ImprovementValue(bool postAttackPlanning, TacticalMission mission, TacticalUnit before,
        TacticalUnit after, TacticalCapability oldAbility, TacticalCapability newAbility, AiPolicy policy)
    {
        double fighting = Math.Min(2, mission.Assault + mission.Defence);
        double healing = Math.Max(0, after.Hp - before.Hp) * before.Value / Math.Max(1, before.MaxHp);
        double offence = Math.Max(0, newAbility.Output - oldAbility.Output);
        double mitigation = Math.Max(0, oldAbility.Incoming - newAbility.Incoming)
            + Math.Max(0, oldAbility.CounterLoss - newAbility.CounterLoss);
        double durability = Math.Max(0, newAbility.Durability - oldAbility.Durability);
        // Harvesters can reuse attack and protection gains across several
        // engagements. Reward actual marginal benefits, not the card name:
        // upgrades/commanders granting the same stats follow this policy too.
        // Output already checks real local reachability and legal targets;
        // quiet rear units therefore receive no role-only purchase reward.
        double harvestPriority = postAttackPlanning && fighting > 0
            && oldAbility.Output > 0 && before.Hp > 0
            && before.Definition.combat.movementRestoreAfterKill > 0 ? 1.75 : 1;
        // Promotion restores/increases HP as well as stats. Prefer promoting
        // a fighting harvester without giving ordinary supply cards that
        // same role bonus or inventing value for an ineffective promotion.
        double promotionPriority = after.Level > before.Level ? harvestPriority : 1;
        return promotionPriority * healing * (.2 + fighting * .5)
            + mission.SiegeReinforcementNeed * Math.Max(0, SiegeReinforcementValue(newAbility, policy)
                - SiegeReinforcementValue(oldAbility, policy))
            + harvestPriority * (offence * (.1 + mission.Assault * 1.4 + mission.Defence * .3)
                + mitigation * (.1 + mission.Assault * .8 + mission.Defence * 1.8)
                + durability * (.01 + mission.Assault * .08 + mission.Defence * .15))
            + Math.Max(0, after.Recovery - before.Recovery) * fighting * 3;
    }

    internal static double FrontlineDeficit(double enemy, double own) => Math.Max(0, enemy - own * .8);

    /// <summary>Useful siege output and survival, including native radar/range
    /// effects already present in the capability. The acquisition price is
    /// still charged exactly once by the caller's common budget/scoring layer.</summary>
    internal static double SiegeReinforcementValue(TacticalCapability ability, AiPolicy policy)
    {
        if (ability.Output <= 0) return 0;
        double safeFire = Math.Clamp(1 - ability.CounterLoss / Math.Max(1, ability.Output), 0, 1);
        return Math.Max(0, ability.Output * policy.SiegeRecruitOutputWeight
            + ability.Durability * policy.SiegeRecruitDurabilityWeight
            + ability.Output * safeFire * policy.SiegeRecruitSafeFireWeight
            - ability.CounterLoss * policy.SiegeRecruitCounterWeight);
    }

    internal static double FrontlineRecruitBonus(double deficit, int unitCount) =>
        35 + Math.Min(100, deficit) + (unitCount == 0 ? 40 : 0);

    internal static double HarvestPreparationValue(double recruitValue, double relocationRisk, double cost) =>
        recruitValue + 60 - relocationRisk * .5 - cost;

    internal static double GuardRecruitValue(double recruitValue, bool vacantGuard, bool threatenedGuard, double threat) =>
        recruitValue + (vacantGuard ? 90 : 0) + (threatenedGuard ? 100 + Math.Min(100, threat) : 0);

}
