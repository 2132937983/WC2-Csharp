namespace WC2.AI;

/// <summary>AI commitments over otherwise legal candidates. These restrictions
/// preserve a planned guard, rendezvous or firing remedy; they are not game
/// rules and never change what the player or the legacy AI is allowed to do.</summary>
internal static partial class TacticalPlanConstraints
{
    private static IReadOnlyList<TacticalCommand> Commands(TacticalProposal proposal) => proposal.Sequence?.Commands
        ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey,
            proposal.Destination, Card: proposal.Card)];
}
