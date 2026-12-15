namespace WC2.AI;

internal static partial class TacticalPlanConstraints
{
    internal static IEnumerable<TacticalProposal> KeepBlindSpotRemedies(IEnumerable<TacticalProposal> proposals, TacticalSnapshot board)
    {
        var all = proposals.ToArray();
        var remedies = all.Where(p => p.ResolvesBlindSpot).GroupBy(p => p.UnitKey)
            .ToDictionary(g => g.Key, g => g.SelectMany(p => p.Sequence.Commands)
                .Where(c => c.Action == AiAction.Attack).Select(c => c.Target).ToHashSet());
        foreach (var proposal in all)
        {
            if (proposal.ResolvesBlindSpot) { yield return proposal; continue; }
            var commands = proposal.Sequence?.Commands
                ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination, Card: proposal.Card)];
            // An immediately legal country elimination is a decisive combat
            // objective, rather than the optional territory raid this guards.
            if (board != null && commands.Any(c => c.Action == AiAction.Move && c.Destination >= 0
                && c.Destination < board.Areas.Length && board.Areas[c.Destination].Owner != board.Country
                && board.Areas[c.Destination].Units.Length == 0
                && new TacticalRules(board, CancellationToken.None).WouldEliminate(board.Areas[c.Destination], true)))
            { yield return proposal; continue; }
            bool conflicts = commands.Where(c => c.Action is AiAction.Move or AiAction.Attack or AiAction.Hold)
                .Select(c => c.UnitKey).Distinct().Any(key => remedies.TryGetValue(key, out var targets)
                    && !commands.Any(c => c.UnitKey == key && c.Action == AiAction.Attack && targets.Contains(c.Target)));
            if (!conflicts) yield return proposal;
        }
    }
}
