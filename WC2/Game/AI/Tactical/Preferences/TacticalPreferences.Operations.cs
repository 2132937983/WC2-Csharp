namespace WC2.AI;

internal static partial class TacticalPreferences
{
    internal static double HoldOperationValue(double protectedValue, double loss, AiPolicy policy) => protectedValue * policy.HoldGroundPreference * policy.DefensivePreference - loss * policy.FutureRiskWeight;
    internal static double CaptureOperationValue(double targetValue, double own, double enemy, double incoming, double defensiveBenefit, AiPolicy policy) => targetValue * policy.OffensivePreference / (1 + enemy / Math.Max(1, own)) - incoming * policy.FutureRiskWeight
        + defensiveBenefit * policy.DefensivePreference * policy.ConcentrationPreference;
    internal static double WithdrawalOperationValue(double concentration, double baselineLoss, double responseLoss, double enemyProduction, AiPolicy policy) => concentration * policy.ConcentrationPreference * policy.RetreatPreference + (baselineLoss - responseLoss) * policy.FutureRiskWeight - enemyProduction * policy.RetreatProductionRiskWeight;
    internal static double ProtectedAreaValue(TacticalArea area, AiPolicy policy) => Math.Max(1, area.StrategicValue + (area.City + area.Industry * 2d) * policy.ProtectedIncomeTurns * policy.ProtectedProductionWeight);
    internal static double RemainingArmyValue(TacticalUnit unit, AiPolicy policy) => unit.Hp <= 0 ? 0 : unit.Value * unit.Hp / Math.Max(1d, unit.MaxHp) + TacticalUnitStrength.EvaluatePower(unit) * policy.ResponsePowerWeight;
    internal static double ResponseLossValue(TacticalSnapshot before, TacticalSnapshot after, IReadOnlySet<int> scope)
    {
        double value = 0;
        foreach (int id in scope)
        {
            var old = before.Areas[id];
            var current = after.Areas[id];
            if (old.Owner == before.Country && current.Owner != before.Country)
                value += ProtectedAreaValue(old, before.Policy);
            double oldArmies = old.Owner == before.Country ? old.Units.Sum(u => RemainingArmyValue(u, before.Policy)) : 0;
            double newArmies = current.Owner == before.Country ? current.Units.Sum(u => RemainingArmyValue(u, before.Policy)) : 0;
            value += oldArmies - newArmies;
        }

        return Math.Max(0, value);
    }

    internal static double ResponseHitValue(TacticalArea target, TacticalUnit defender, CombatForecast forecast, AiPolicy policy, bool canOccupy) => Math.Min(defender.Hp, forecast.Damage) / Math.Max(1d, defender.Hp) * RemainingArmyValue(defender, policy)
        + (canOccupy && target.Units.Length == 1 ? forecast.KillChance * ProtectedAreaValue(target, policy) : 0);
    internal static double ResponseAdjustedValue(double immediate, double baselineLoss, double resultingLoss, double continuation, AiPolicy policy) => immediate + (baselineLoss - resultingLoss) * policy.FutureRiskWeight + continuation * policy.ContinuationWeight;

    /// <summary>Strategic relevance is a bounded tie preference on an already
    /// useful action. It cannot turn a poor exchange into a good assault merely
    /// because the defender happens to be the persistent objective.</summary>
    internal static double OperationalActionBonus(double tacticalValue, double maximum, AiPolicy policy) =>
        Math.Min(Math.Max(0, maximum), Math.Max(0, tacticalValue) * policy.OperationalInfluenceShare);

    /// <summary>Compare only original units, by identity rather than tile. Moving
    /// is not a casualty, and recruitment cannot conceal the loss of a veteran.</summary>
    internal static double ImmediateArmyLoss(TacticalSnapshot before, TacticalSnapshot after, IReadOnlySet<int> scope)
    {
        var survivors = after.Areas.Where(a => a.Owner == before.Country).SelectMany(a => a.Units)
            .ToDictionary(u => u.Key);
        return before.Areas.Where(a => a.Owner == before.Country && scope.Contains(a.Id))
            .SelectMany(a => a.Units).Sum(unit => Math.Max(0, RemainingArmyValue(unit, before.Policy)
                - (survivors.TryGetValue(unit.Key, out var survivor) ? RemainingArmyValue(survivor, before.Policy) : 0)));
    }
}
