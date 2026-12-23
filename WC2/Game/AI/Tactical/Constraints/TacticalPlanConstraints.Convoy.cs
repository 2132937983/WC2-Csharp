namespace WC2.AI;

internal static partial class TacticalPlanConstraints
{
    internal static bool AllowsConvoy(TacticalSnapshot board, IReadOnlyDictionary<long, int> assignments, TacticalProposal proposal)
    {
        if (proposal.CoordinatedConvoy) return true;
        var orders = proposal.Sequence?.Commands
            ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination)];
        return !orders.Any(c => c.Action == AiAction.Move && c.Destination >= 0
            && board.Areas[c.Destination].Sea && assignments.ContainsKey(c.UnitKey));
    }
}
