namespace WC2.AI;

/// <summary>Friendly strength is broader than units this planner may command.
/// Allied support is advisory and discounted; neutral and spectator countries
/// never become coalition participants merely by sharing a numeric alliance.</summary>
internal static class TacticalCoalition
{
    internal static bool Friendly(TacticalSnapshot board, TacticalArea area) => area.Enabled && !area.Spectator
        && area.Owner >= 0 && (area.Owner == board.Country
            || area.Alliance == board.Alliance && area.Alliance != (int)NEUTRAL);

    /// <summary>Country IDs are allCountry indices, also used by EndTurn.
    /// Compare their next turns relative to the current country, including wrap.
    /// Dead countries being skipped never changes the relative order.</summary>
    internal static double Weight(TacticalSnapshot board, TacticalArea area, int targetCountry = -1)
    {
        if (area.Owner == board.Country) return 1;
        double ordinary = board.Policy.AlliedSupportWeight;
        int count = board.Countries.Length;
        if (ordinary <= 0 || area.Owner < 0 || area.Owner >= count || targetCountry < 0 || targetCountry >= count
            || board.Country < 0 || board.Country >= count) return ordinary;
        int NextTurn(int id) => (id - board.Country + count) % count;
        return NextTurn(area.Owner) < NextTurn(targetCountry) ? board.Policy.AlliedEarlierSupportWeight : ordinary;
    }

    /// <summary>A pooled assessment covering several countries uses the lowest
    /// applicable reliability. The same ally is never credited more than once.</summary>
    internal static double WeightAgainst(TacticalSnapshot board, TacticalArea area, IEnumerable<int> targets) =>
        area.Owner == board.Country ? 1 : targets.Select(id => board.Areas[id].Owner).Where(id => id >= 0)
            .Distinct().Select(owner => Weight(board, area, owner)).DefaultIfEmpty(board.Policy.AlliedSupportWeight).Min();

    internal static int AvailableMovement(TacticalSnapshot board, TacticalArea area, TacticalUnit unit) =>
        area.Owner == board.Country ? unit.Active ? unit.Movement : 0 : TacticalUnitStrength.MaximumMovement(unit);
}
