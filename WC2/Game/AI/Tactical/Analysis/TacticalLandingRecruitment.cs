namespace WC2.AI;

internal sealed partial class TacticalProcurement
{
    private double LandingRecruitValue(TacticalCard card)
    {
        var demand = board.PersistentPlanning ? board.Campaign?.Demand : null;
        if (demand?.Wants(card) != true) return 0;
        var unit = card.Recruit;
        if (demand.Need == TacticalLandingNeed.Assault)
            return TacticalPreferences.LandingAssaultRecruitValue(unit);
        double best = 0;
        foreach (var target in demand.Shores.Where(a => rules.Hostile(a) && a.Units.Any(u => u.Hp > 0)))
        {
            if (!rules.TryWork()) return 0;
            foreach (int origin in rules.FiringOrigins(target.Id, unit).Where(id => board.Areas[id].Sea
                && (board.Areas[id].Owner == board.Country || rules.CanEnter(board.Areas[id],
                    unit with { Cards = unit.Cards | (1 << (int)CARRIER) }, board.Country, board.Alliance))))
            {
                if (!rules.TryWork()) return 0;
                var forecast = rules.Forecast(board.Areas[origin], target, unit, target.Units.First(u => u.Hp > 0));
                best = Math.Max(best, forecast.Damage - forecast.Counter * .5);
            }
        }
        return rules.Exhausted || best <= 0 ? 0 : TacticalPreferences.LandingSupportRecruitValue(best);
    }

}
