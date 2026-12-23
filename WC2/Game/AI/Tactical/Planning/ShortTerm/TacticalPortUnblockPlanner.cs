namespace WC2.AI;

/// <summary>Free a full friendly port for a legal naval production action.
/// The blocker is an embarked land unit occupying the port sea tile, not a
/// navy escort or fire-support ship.</summary>
internal static class TacticalPortUnblockPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, double[] pressure, CancellationToken token)
    {
        if (!board.PersistentPlanning) yield break;
        var rules = new TacticalRules(board, token, board.Policy.SeaControlPlanningNodes);
        foreach (var port in board.Areas.Where(a => a.Owner == board.Country && a.Enabled && !a.Busy
            && a.Sea && a.Type == PORT && a.Units.Length >= AREA_NAVY_LIMIT))
        {
            bool navalProduction = board.Expeditions?.Ports.ContainsKey(port.Id) == true
                || board.Cards.Any(c => c.Area == port.Id && c.Recruit?.Definition.IsNavy() == true);
            if (!navalProduction) continue;
            var destination = port.Neighbors.Select(rules.ReadArea)
                .Where(a => a.Enabled && a.Sea && !a.Busy && a.Units.Length < AREA_NAVY_LIMIT
                    && pressure[a.Id] <= 0 && !a.Neighbors.Any(n => rules.Hostile(board.Areas[n])))
                .OrderBy(a => pressure[a.Id]).ThenBy(a => a.Units.Length).ThenBy(a => a.Id)
                .FirstOrDefault();
            if (destination == null) continue;
            var blocker = port.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                .OrderByDescending(u => u.Definition.combat.movementRestoreAfterKill > 0)
                .ThenBy(u => TacticalUnitStrength.EvaluatePower(u)).ThenBy(u => u.Key)
                .FirstOrDefault();
            if (blocker == null) continue;
            yield return new TacticalProposal(AiAction.Move, port.Id, destination.Id, blocker.Slot, blocker.Key,
                260 + port.StrategicValue, "unblock port for naval production", Destination: destination.Id,
                MaritimePriority: true, OperationPriority: 1, ConvoyRendezvous: destination.Id,
                CoordinatedConvoy: true);
        }
    }
}
