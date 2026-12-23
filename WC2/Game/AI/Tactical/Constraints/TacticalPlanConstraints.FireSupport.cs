namespace WC2.AI;

internal static partial class TacticalPlanConstraints
{
    internal static bool AllowsFireSupport(TacticalSnapshot board, Func<long, bool> isSupport,
        Func<TacticalUnit, int, int, bool, bool> canMoveTo, TacticalProposal proposal)
    {
        var commands = proposal.Sequence?.Commands ?? [new TacticalCommand(proposal.Action, proposal.Source,
            proposal.Target, proposal.UnitKey, proposal.Destination)];
        foreach (var move in commands.Where(c => c.Action == AiAction.Move && c.Destination >= 0))
        {
            if (!isSupport(move.UnitKey)) continue;
            var unit = board.Areas[move.Source].Units.FirstOrDefault(u => u.Key == move.UnitKey);
            if (unit != null && !canMoveTo(unit, move.Source, move.Destination, proposal.CoordinatedConvoy)) return false;
        }
        return true;
    }
}
