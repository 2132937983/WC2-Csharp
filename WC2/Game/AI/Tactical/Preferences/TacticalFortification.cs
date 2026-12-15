namespace WC2.AI;

internal static class TacticalFortification
{
    internal static double Score(TacticalSnapshot board, TacticalArea area, TacticalCard card, double danger) =>
        TacticalPreferences.FortificationValue(board, area, card, danger);
}
