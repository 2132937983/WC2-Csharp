namespace WC2.AI;

internal static partial class TacticalPreferences
{
    internal static double ConvoyMatchValue(TacticalStrength strength, int distance, bool changesMeeting) =>
        Math.Min(100, strength.Durability * .1 + strength.Output) - distance * 20 + (changesMeeting ? 15 : 0);

    internal static double FireSupportPositionCost(double exposure, double durability, bool current, bool covered) =>
        exposure / durability * 40 + (current ? 0 : 4) + (covered ? 0 : 3);

    internal static TacticalLandingNeed LandingNeed(double assault, double support, double enemy, bool vacant) =>
        assault <= 0 || !vacant && assault < enemy * .35 ? TacticalLandingNeed.Assault
            : !vacant && support < enemy * .5 ? TacticalLandingNeed.FireSupport : TacticalLandingNeed.FootholdFunds;

    internal static double LandingAssaultRecruitValue(TacticalUnit unit) =>
        90 + Math.Min(110, TacticalUnitStrength.EvaluatePower(unit) + TacticalUnitStrength.Evaluate(unit).Durability * .15);

    internal static double LandingSupportRecruitValue(double damage) => 90 + Math.Min(110, damage);

    internal static double TransportMissionValue(bool alreadyAtSea, int targetValue, int steps, double exposure) =>
        90 + (!alreadyAtSea ? 30 : 0) + Math.Min(35, targetValue * .1)
            - Math.Min(50, steps * 3) - exposure * .3;

    internal static double MobilizationValue(int moves) => 420 + Math.Min(60, moves * 3);

    internal static double ScreeningValue(double coverHp, int passengerHp, bool sea, int steps, double cost) =>
        170 + Math.Min(50, (coverHp - passengerHp) * .15) + (!sea ? 30 : 0) - steps * 3 - cost;

    internal static double VacantFootholdValue(double access, TacticalArea destination) =>
        access + Math.Min(100, destination.StrategicValue * .4) + destination.City * 15 + destination.Industry * 18;

    internal static double ShipValue(TacticalUnit unit, int money, int industry, double resources, AiPolicy policy)
    {
        double cost = money + industry * 2d;
        double comfort = Math.Clamp((resources - cost) / Math.Max(1, cost * 3), 0, 1);
        return TacticalUnitStrength.EvaluatePower(unit) * .25 + unit.Hp * (.08 + comfort * .2)
            - cost * policy.CostWeight * (1 - comfort * .5);
    }

    internal static double RemoteAccessValue(int targetValue) => 85 + Math.Min(80, targetValue * .3);

    internal static double AirportContinuationValue(double access, double continuation, double economicGain, double cost) =>
        access + continuation + Math.Min(40, economicGain * 2) - cost;

    internal static double FootholdRecruitValue(double access, TacticalUnit recruit, double action,
        int builds, double economicGain, int targetValue, double cost, int spentMovement)
    {
        double military = TacticalUnitStrength.EvaluatePower(recruit) * .5 + recruit.Hp * .1;
        return access + Math.Min(80, military) + action + (builds == 0 ? 0 : 15)
            + Math.Min(40, economicGain * 2) + Math.Min(40, targetValue * .2) - cost - spentMovement * 4;
    }

    internal static double AirborneValue(AiPolicy policy, TacticalUnit unit, double recruitValue, double ring,
        double risk, bool friendly, int targetValue, int travel, bool eliminates)
    {
        double value = recruitValue + Math.Max(0, ring) - risk * unit.Value / Math.Max(1, unit.MaxHp) * policy.LossWeight;
        if (!friendly)
        {
            value += 45 + Math.Min(100, targetValue * .4)
                + (travel == int.MaxValue ? 40 : Math.Min(40, travel * 3));
            if (eliminates) value += policy.ExtinctionBonus;
        }
        return value;
    }

    internal static double PortAccessValue(double shipValue, bool hasShip, int targetValue, int steps,
        double exposure, double transportCost) =>
        160 + (hasShip ? Math.Min(40, shipValue) : 0) + Math.Min(30, targetValue * .1)
            - steps * 3 - exposure * .3 - transportCost;

    internal static double OverseasFireCapability(TacticalUnit defender, CombatForecast forecast) =>
        DamageCapability(defender, forecast) - forecast.Counter * .5;

    internal static double OverseasRecruitBonus(double value) => Math.Min(90, value * .8);

    internal static double OverseasStrikeBonus(double value) => Math.Min(60, value * .2);

}
