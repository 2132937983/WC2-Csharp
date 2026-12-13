namespace WC2.AI;

internal static class TacticalFrontline
{
    internal static bool Contact(TacticalSnapshot board, TacticalArea area) => area.Neighbors.Any(id =>
        board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance
        && board.Areas[id].Alliance != (int)NEUTRAL && board.Areas[id].Units.Length > 0);

    internal static double Deficit(TacticalSnapshot board, TacticalArea area)
    {
        double enemy = area.Neighbors.Select(id => board.Areas[id]).Where(a => a.Owner >= 0
            && a.Alliance != board.Alliance && a.Alliance != (int)NEUTRAL)
            .Sum(a => a.Units.Sum(TacticalCombatPlanner.Strength));
        return Math.Max(0, enemy - area.Units.Sum(TacticalCombatPlanner.Strength) * .8);
    }

    internal static double RecruitBonus(TacticalSnapshot board, TacticalArea area) => Contact(board, area)
        ? 35 + Math.Min(100, Deficit(board, area)) + (area.Units.Length == 0 ? 40 : 0) : 0;
}
