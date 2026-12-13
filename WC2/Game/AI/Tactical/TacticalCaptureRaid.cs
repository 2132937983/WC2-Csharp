namespace WC2.AI;

internal static class TacticalCaptureRaid
{
    /// <summary>Capture and return in one turn. Both routes use real movement
    /// costs and a projected source vacancy; a sea crossing cannot be undone.</summary>
    internal static TacticalProposal Plan(TacticalRules rules, TacticalArea source, TacticalArea target,
        TacticalUnit unit, int remaining, int first, double danger)
    {
        var board = rules.Snapshot;
        if (source.Sea || target.Sea || target.Owner == board.Country || target.Units.Length != 0
            || remaining <= 0 || danger <= 0) return null;
        var areas = (TacticalArea[])board.Areas.Clone();
        areas[source.Id] = source with { Units = source.Units.Where(u => u.Key != unit.Key).ToArray() };
        var arriving = unit with { Movement = remaining, Slot = 0 };
        areas[target.Id] = target with { Owner = board.Country, Alliance = board.Alliance, Units = [arriving] };
        var projected = rules.Project(board with { Areas = areas });
        var routes = projected.Reachable(areas[target.Id], arriving);
        if (projected.Exhausted || !routes.TryGetValue(source.Id, out var returning)) return null;
        int spent = unit.Movement - returning.Remaining;
        double score = 35 + target.City * 10 + target.Industry * 8 + Math.Min(40, target.StrategicValue * .1) - spent * 4;
        if (rules.WouldEliminate(target, true)) score += board.Policy.ExtinctionBonus;
        return score > 0 ? new(AiAction.Move, source.Id, first, unit.Slot, unit.Key, score,
            "capture exposed territory and withdraw", Destination: target.Id,
            Sequence: new([new(AiAction.Move, source.Id, first, unit.Key, target.Id),
                new(AiAction.Move, target.Id, returning.First, unit.Key, source.Id)])) : null;
    }
}
