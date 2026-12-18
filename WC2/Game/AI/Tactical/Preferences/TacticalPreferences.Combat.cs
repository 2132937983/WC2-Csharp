namespace WC2.AI;

internal static partial class TacticalPreferences
{
    internal static double ComparedAttackValue(AiPolicy policy, TacticalUnit actor, CombatForecast forecast,
        TacticalAttackComparison comparison, double exchange)
    {
        if (!comparison.Complete || comparison.Before <= 0 || forecast.Damage <= 0 || forecast.DeathChance >= .8)
            return exchange;
        double counter = forecast.Counter / Math.Max(1, actor.MaxHp) * actor.Value * policy.LossWeight
            + forecast.DeathChance * actor.Value * .6;
        double margin = comparison.Before * policy.AttackRiskAcceptanceRatio - comparison.After - counter;
        // An acceptable preventive attack competes as a complete shot/sequence;
        // lower combined loss gives more credit, never a blanket target veto.
        return margin > 0 ? Math.Max(exchange, margin * .25) : exchange;
    }

    /// <summary>The same exchange preference serves a single shot and each
    /// simulated shot inside a short plan. Legality and combat forecasts are
    /// supplied by their shared query layer, never recreated as score weights.</summary>
    internal static double HitValue(AiPolicy policy, TacticalArea target, TacticalUnit actor,
        CombatForecast forecast, SiegeForces siege, double initiative, double contactRisk,
        bool eliminates, bool exhausts)
    {
        var defender = target.Units[0];
        double threat = TacticalUnitStrength.EvaluatePower(defender);
        double oldDice = TacticalRules.Dice(defender.Hp, defender.MaxHp);
        int remainingHp = Math.Max(0, defender.Hp - (int)Math.Round(forecast.Damage));
        double suppression = remainingHp <= 0 ? threat
            : threat * (oldDice - TacticalRules.Dice(remainingHp, defender.MaxHp)) / oldDice;
        double acceptedLoss = siege.Overwhelming ? .3 : siege.SupportedAssault ? .55 : 1;
        double damageShare = Math.Clamp(forecast.Damage / Math.Max(1, defender.MaxHp), 0, 1);
        // A certain kill removes the whole unit, even if it was already wounded.
        // Avoid penalizing a higher HP ceiling through the damage denominator.
        double removal = damageShare + (1 - damageShare) * forecast.KillChance;
        double score = removal * defender.Value
            + forecast.KillChance * defender.Value * .35 + suppression * .25
            - forecast.Counter / Math.Max(1, actor.MaxHp) * actor.Value * policy.LossWeight * acceptedLoss
            - forecast.DeathChance * actor.Value * .6 * acceptedLoss;
        // Current HP determines feasibility; maximum HP is additional future
        // capacity removed by a kill. Never reward a target we cannot damage.
        if (forecast.Damage > 0) score += forecast.KillChance * defender.MaxHp * policy.CombatMaxHpTargetWeight;
        if (siege.Overwhelming) score += Math.Min(100, target.StrategicValue * .35)
            * Math.Min(1, forecast.Damage / Math.Max(1, defender.Hp) * 4);
        if (siege.SupportedAssault)
        {
            // Credit real progress against a blocked front without assuming
            // that this opening shot wins the whole battle.
            double progress = Math.Min(1, forecast.Damage / Math.Max(1, target.Units.Sum(u => u.Hp)) * 4);
            score += Math.Min(60, 20 + Math.Max(target.StrategicValue, policy.GarrisonValueThreshold) * .2) * progress;
        }
        score += initiative;
        score -= contactRisk;
        if (eliminates) score += forecast.KillChance * policy.ExtinctionBonus * (target.Sea ? 1 : 1 - forecast.DeathChance);
        if (actor.Definition.combat.movementRestoreAfterKill > 0) score += forecast.KillChance * 30;
        if (exhausts) score -= Math.Max(0, actor.Movement - 1) * 12;
        return score;
    }
    internal static double PostAttackRiskCost(AiPolicy policy, TacticalUnit actor, CombatForecast forecast, OccupationRisk risk)
    {
        if (!risk.Complete) return double.PositiveInfinity;
        double remaining = Math.Max(1, actor.Hp - forecast.Counter);
        // Counter damage has already been charged by HitUtility. Only charge
        // subsequent enemy actions here, plus the danger of losing the survivor.
        return risk.Damage / Math.Max(1, actor.MaxHp) * actor.Value * policy.LossWeight * .3
            + (risk.Damage >= remaining ? actor.Value * .4 : 0);
    }
    internal static double DamageCapability(TacticalUnit defender, CombatForecast forecast) =>
        forecast.Damage / Math.Max(1, defender.MaxHp) * defender.Value + forecast.KillChance * 20;

    internal static double NuclearTargetValue(TacticalArea target) => target.Units.Sum(unit =>
    {
        var strength = TacticalUnitStrength.Evaluate(unit);
        return strength.Durability * .5 + strength.Power;
    });

    internal static double StrikeLayerValue(TacticalUnit unit, double damage, bool killed) =>
        Math.Min(unit.Hp, damage) / Math.Max(1, unit.MaxHp) * unit.Value + (killed ? 20 : 0);

    internal static double InitiativeValue(double ready, double enemy, TacticalArea target,
        CombatForecast forecast, bool highValue, bool encircled)
    {
        double advantage = Math.Clamp(ready / Math.Max(1, enemy) - .75, 0, 1);
        double initiative = advantage * Math.Min(35, forecast.Damage * .6
            + TacticalUnitStrength.EvaluatePower(target.Units[0]) * .15);
        if (highValue)
        {
            double progress = Math.Clamp(forecast.Damage / Math.Max(1, target.Units.Sum(u => u.Hp)) * 3, 0, 1);
            initiative += Math.Min(100, target.StrategicValue * .25) * progress * (encircled ? 1.5 : .75);
        }
        return initiative;
    }

}
