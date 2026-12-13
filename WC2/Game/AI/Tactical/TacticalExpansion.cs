namespace WC2.AI;

/// <summary>Expansion uses the same legal routes as combat. A quiet destination
/// is valuable even when taking it moves away from the current fighting front.</summary>
internal static class TacticalExpansion
{
    internal static bool QuietCapture(TacticalRules rules, TacticalArea target)
    {
        var board = rules.Snapshot;
        if (target.Owner == board.Country || target.Spectator || !target.Enabled
            || target.Units.Length > 0 || target.Owner >= 0 && target.Alliance == board.Alliance) return false;
        return QuietNeighborhood(rules, target);
    }

    /// <summary>Shared local safety check for both expansion and releasing reserves.
    /// Ranged pressure is checked separately by the caller.</summary>
    internal static bool QuietNeighborhood(TacticalRules rules, TacticalArea target)
    {
        var board = rules.Snapshot;
        int scanned = 0;
        foreach (var (id, _) in rules.Distances(target.Id, 2, coastalRings: true))
        {
            scanned++;
            var area = rules.ReadArea(id);
            if (rules.Hostile(area) && area.Units.Length > 0) return false;
        }
        // Do not interpret a truncated safety scan as an absence of enemies.
        return !rules.Exhausted && scanned < board.Policy.SearchNodes;
    }
}
