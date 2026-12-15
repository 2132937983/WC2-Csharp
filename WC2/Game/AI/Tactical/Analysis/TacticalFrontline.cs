namespace WC2.AI;

internal static class TacticalFrontline
{
    internal static bool Contact(TacticalSnapshot board, TacticalArea area) => area.Neighbors.Any(id =>
        board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance && board.Areas[id].Units.Length > 0);

    internal static double Deficit(TacticalSnapshot board, TacticalArea area)
    {
        double enemy = area.Neighbors.Select(id => board.Areas[id]).Where(a => a.Owner >= 0
            && a.Alliance != board.Alliance)
            .Sum(a => a.Units.Sum(TacticalCombatPlanner.Strength));
        return TacticalPreferences.FrontlineDeficit(enemy, area.Units.Sum(TacticalCombatPlanner.Strength));
    }

    internal static double RecruitBonus(TacticalSnapshot board, TacticalArea area) => Contact(board, area)
        ? TacticalPreferences.FrontlineRecruitBonus(Deficit(board, area), area.Units.Length) : 0;
}
