namespace WC2.AI;

internal static partial class TacticalPreferences
{
    internal static double FortificationValue(TacticalSnapshot board, TacticalArea area, TacticalCard card, double danger)
    {
        var neighbors = area.Neighbors.Select(id => board.Areas[id]).Where(a => a.Enabled && !a.Spectator).ToArray();
        double enemy = neighbors.Where(a => a.Owner >= 0 && a.Alliance != board.Alliance)
            .Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower));
        double friendly = area.Units.Sum(TacticalUnitStrength.EvaluatePower)
            + neighbors.Where(a => a.Alliance == board.Alliance).Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower));
        if (card.Installation == ANTIAIRCRAFT)
        {
            // A temporary interposition point for two substantial formations,
            // not a compulsory upgrade on every threatened or economic tile.
            if (enemy < 45 || friendly < 45 || area.Units.Length > 1
                || neighbors.Any(a => a.Alliance == board.Alliance && a.Installation == ANTIAIRCRAFT)) return 0;
            return Math.Min(65, Math.Min(enemy, friendly) * .5);
        }
        if (area.Units.Length == 0 || enemy <= 0 && danger <= 0) return 0;
        return card.Installation switch
        {
            ENTRENCHMENT => Math.Min(70, Math.Max(enemy, danger) * .6 + area.Units.Sum(u => u.Hp) * .08),
            FORT => Math.Min(85, Math.Max(enemy, danger) * .5 + area.Units.Sum(TacticalUnitStrength.EvaluatePower) * .5),
            _ => 0
        };
    }
    internal static double ConstructionValue(double danger, bool industry, double localHp,
        bool contact, double economicGain) =>
        (danger > 0 && industry ? 60 : 30) + Math.Min(40, danger) - localHp * .02
            + (!contact && danger == 0 ? Math.Min(120, economicGain * 8) : 0);

}
