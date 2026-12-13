namespace WC2.AI;

/// <summary>Friendly strength is broader than units this planner may command.
/// Allied support is advisory and discounted; neutral and spectator countries
/// never become coalition participants merely by sharing a numeric alliance.</summary>
internal static class TacticalCoalition
{
    internal static bool Friendly(TacticalSnapshot board, TacticalArea area) => area.Enabled && !area.Spectator
        && area.Owner >= 0 && (area.Owner == board.Country
            || area.Alliance == board.Alliance && area.Alliance != (int)NEUTRAL);

    internal static double Weight(TacticalSnapshot board, TacticalArea area) =>
        area.Owner == board.Country ? 1 : board.Policy.AlliedSupportWeight;

    internal static int AvailableMovement(TacticalSnapshot board, TacticalArea area, TacticalUnit unit) =>
        area.Owner == board.Country ? unit.Active ? unit.Movement : 0 : TacticalUnitStrength.MaximumMovement(unit);
}
