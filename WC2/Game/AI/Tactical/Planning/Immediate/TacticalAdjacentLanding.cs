namespace WC2.AI;

/// <summary>Check the coast actually reached, independently of the scheduled
/// sea waypoint or the availability of a build/recruit package.</summary>
internal static class TacticalAdjacentLanding
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules)
    {
        var board = rules.Snapshot;
        if (!board.PersistentPlanning) yield break;
        foreach (var source in board.Areas.Where(a => a.Enabled && !a.Busy && a.Sea && !a.Spectator
            && a.Owner == board.Country))
        foreach (var unit in source.Units.Where(u => u.Hp > 0 && u.Active && u.Movement > 0
            && !u.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(u)))
        foreach (int id in source.Neighbors)
        {
            if (!rules.TryWork()) yield break;
            var shore = rules.ReadArea(id);
            if (shore.Sea || shore.Units.Length != 0 || shore.Owner >= 0 && !rules.Hostile(shore)
                || !rules.CanEnter(shore, unit, board.Country, board.Alliance)) continue;
            var risk = TacticalOccupation.Assess(rules, source, shore, unit with { Movement = 0 });
            if (!risk.Complete || risk.Damage >= unit.Hp * board.Policy.AdvanceLossTolerance) continue;
            yield return new(AiAction.Move, source.Id, shore.Id, unit.Slot, unit.Key,
                TacticalPreferences.VacantFootholdValue(35, shore),
                "land on an available adjacent shore before the scheduled sea waypoint", Destination: shore.Id,
                Sequence: new([new(AiAction.Move, source.Id, shore.Id, unit.Key, shore.Id)]),
                OperationPriority: 3, FootholdTarget: shore.Id);
        }
    }
}
