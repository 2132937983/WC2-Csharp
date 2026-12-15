namespace WC2.AI;

internal static partial class TacticalPreferences
{
    internal static double ReinforcementGain(TacticalArea source, TacticalArea destination, TacticalUnit unit,
        double[] demand, double[] pressure)
    {
        double combatWeight = Math.Clamp(TacticalUnitStrength.EvaluatePower(unit) / 20, .5, 3);
        double gain = (demand[destination.Id] - demand[source.Id]) * combatWeight;
        // Sending a commander is allowed; stripping the last effective guard from
        // a threatened tile carries the same loss cost as doing it with any unit.
        if (source.Units.Length == 1 && pressure[source.Id] > 0)
            gain -= Math.Min(20, pressure[source.Id] * .25);
        return gain;
    }
    internal static double ContactExposureCost(double threat, TacticalUnit unit) =>
        Math.Min(100, threat * unit.Value / Math.Max(1, unit.MaxHp) * .65);

    internal static double CoastalAssemblyDemand(int distance) => 50 - Math.Min(30, distance * 2);

    internal static double FrontReinforcementDemand(double pressure, double defence) =>
        10 + Math.Min(25, Math.Sqrt(Math.Max(0, pressure - defence * .5)) * 3);

    internal static double EncirclementValue(EncirclementEvaluation state, double strength) =>
        Math.Pow(state.Progress, 4) * (6 + strength * .15)
            + (state.Encircled ? 20 + strength * .6 : 0);

    internal static double SiegeReliefValue(double elitePower, double woundedPower, int targetValue) =>
        55 + Math.Min(70, elitePower - woundedPower) + Math.Min(30, targetValue * .1);

    internal static double CaptureRaidValue(TacticalArea target, int spent) =>
        35 + target.City * 10 + target.Industry * 8 + Math.Min(40, target.StrategicValue * .1) - spent * 4;

    internal static double FormationAdvanceValue(double ownPower, double enemyPower, bool capture,
        int targetValue, int orders, double risk, double hp) =>
        70 + Math.Min(50, ownPower / Math.Max(1, enemyPower) * 15)
            + (capture ? 40 + Math.Min(35, targetValue * .2) : 0)
            - orders * 2 - Math.Min(30, risk / Math.Max(1, hp) * 30);

    internal static double RotationValue(int targetValue, int reserves) =>
        125 + Math.Min(35, targetValue * .2) + Math.Min(30, reserves * 8);

    internal static double SuperiorAdvanceValue(int depth, double friendly, double opposing, AiPolicy policy) =>
        35 + (3 - depth) * 12 + Math.Min(20, (friendly / Math.Max(1, opposing) - policy.AdvanceStrengthRatio) * 8);

    internal static double RingDeploymentValue(double gain, double exposure, int targetValue) =>
        gain - exposure + Math.Min(40, targetValue * .1);

    internal static double FreshCaptureValue(int targetValue) => 35 + Math.Min(60, targetValue * .4);

    internal static double CoastalBlockadeValue(double ringValue, int targetValue, double exposure) =>
        ringValue + Math.Min(40, targetValue * .1) - Math.Min(25, exposure * .1);

    /// <summary>Value a legal move without generating routes, changing state or executing it.</summary>
    internal static double MovementValue(AiPolicy policy, TacticalArea destination, TacticalUnit unit, TacticalMovementFactors factors)
    {
        double captureValue = factors.Capture ? 35 + destination.City * 10 + destination.Industry * 8 : 0;
        if (factors.Eliminates) captureValue += policy.ExtinctionBonus;
        return captureValue + factors.EnemyDistanceGain * 10
            + Math.Min(10, Math.Max(0, factors.SourcePressure - factors.Danger) * .1)
            + factors.ReinforcementGain
            + (factors.QuietCapture ? 30 : 0)
            + (factors.OpensFront ? 45 - factors.Incoming * .2 : 0)
            + (factors.GarrisonMove ? 100 : 0)
            + (factors.LocalSupport ? 25 + Math.Min(55, TacticalUnitStrength.Evaluate(unit).Power * .6) : 0)
            + factors.Advance - factors.ContactRisk + factors.Encirclement
            + Math.Min(unit.MaxHp - unit.Hp, factors.RemainingMovement > 0 ? destination.Recovery : 0) * policy.RecoveryWeight
            - factors.Danger * unit.Value / Math.Max(1, unit.MaxHp) * policy.LossWeight * (factors.Advance > 0 ? .12 : .3) - 3;
    }
}

/// <summary>Facts and planner context for a movement preference. Named fields
/// keep evaluation inputs readable and independent of the planning horizon.</summary>
internal readonly record struct TacticalMovementFactors
{
    internal bool Capture { get; init; }
    internal bool Eliminates { get; init; }
    internal int EnemyDistanceGain { get; init; }
    internal double SourcePressure { get; init; }
    internal double Danger { get; init; }
    internal double ReinforcementGain { get; init; }
    internal bool QuietCapture { get; init; }
    internal bool OpensFront { get; init; }
    internal double Incoming { get; init; }
    internal bool GarrisonMove { get; init; }
    internal bool LocalSupport { get; init; }
    internal double Advance { get; init; }
    internal double ContactRisk { get; init; }
    internal double Encirclement { get; init; }
    internal int RemainingMovement { get; init; }
}
