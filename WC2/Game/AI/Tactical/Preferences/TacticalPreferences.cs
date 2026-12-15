namespace WC2.AI;

/// <summary>Shared preferences across individual choices, turn-local sequences
/// and persistent objectives. Scores consume observed facts and forecasts;
/// they do not grant permissions, mutate a board or execute an action.</summary>
internal static partial class TacticalPreferences
{
    internal static bool FavorableExchange(TacticalUnit unit, CombatForecast forecast,
        double utility, double restValue) => unit.Hp > 0 && forecast.Damage > 0
        && forecast.DeathChance <= .2 && utility > restValue;

    internal static double LandObjectiveValue(TacticalArea target) =>
        target.StrategicValue + Math.Min(100, target.Units.Sum(u => (double)u.Hp) * .1);

    internal static double LandingObjectiveValue(TacticalArea target, int travel) =>
        100 + Math.Min(100, target.StrategicValue * .5) - travel * 12
            + (target.Units.Length == 0 ? 80
                : -Math.Min(100, target.Units.Sum(TacticalUnitStrength.EvaluatePower) * .3));
}
