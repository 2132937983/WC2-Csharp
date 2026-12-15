namespace WC2.AI;

/// <summary>Rerank a bounded shortlist using the whole proposed command sequence,
/// the opponent's shared turn ledger and our surviving continuation. This is an
/// additional allowance; it never consumes the existing combat beam's work.</summary>
internal static class TacticalTurnEvaluation
{
    internal static TacticalProposal[] Rank(TacticalSnapshot board, TacticalProposal[] ordered, CancellationToken token)
    {
        if (ordered.Length == 0)
            return ordered;
        var contenders = SelectContenders(ordered, board.Policy.ResponseCandidates);
        var rules = new TacticalRules(board, token, board.Policy.ResponsePlanningNodes);
        var scope = new HashSet<int>();
        var neighborhoods = new Dictionary<int, (int[] Areas, int Work)>();
        foreach (var proposal in contenders)
            foreach (var command in proposal.Sequence?.Commands ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination, Card: proposal.Card)])
                foreach (int id in new[]
                {
                    command.Source,
                    command.Target,
                    command.Destination
                }.Where(id => id >= 0).Distinct())
                {
                    // Reuse topology walks but debit their original logical work.
                    // A warm scope must not silently enlarge the search budget.
                    if (neighborhoods.TryGetValue(id, out var saved) && rules.ChargeCachedWork(saved.Work))
                    {
                        scope.UnionWith(saved.Areas);
                        continue;
                    }
                    int before = rules.WorkUsed;
                    var nearby = rules.Distances(id, board.Policy.OperationalRadius).Select(p => p.Id).ToArray();
                    scope.UnionWith(nearby);
                    if (!rules.Exhausted) neighborhoods[id] = (nearby, rules.WorkUsed - before);
                }
        if (rules.Exhausted)
            return ordered;
        var baseline = TacticalEnemyResponse.Evaluate(board, scope, board.Policy.ResponsePlanningNodes, token);
        if (!baseline.Complete)
            return ordered;
        double continuation = Balance(baseline.Board, scope);
        var evaluated = new List<TacticalProposal>();
        foreach (var proposal in contenders)
        {
            var projectionRules = new TacticalRules(board, token, board.Policy.ResponsePlanningNodes);
            var projection = TacticalProposalProjection.Apply(board, proposal, projectionRules);
            if (projection == null || projectionRules.Exhausted)
            {
                // Unknown card effects do not acquire an invented safety bonus.
                evaluated.Add(proposal);
                continue;
            }

            var response = TacticalEnemyResponse.Evaluate(projection, scope, board.Policy.ResponsePlanningNodes, token);
            if (!response.Complete)
            {
                evaluated.Add(proposal);
                continue;
            }

            // Compare from the same pre-action position. Own attack casualties
            // are already priced by the tactical scorer; only the enemy response
            // loss is added here, so they are not charged a second time.
            // Losing HP to retaliation leaves less HP for the opponent to take.
            // That reduction is not suppression of the opponent. Remove it from
            // the baseline credit, without charging the tactical casualty twice.
            double baselineCredit = Math.Max(0, baseline.Loss - TacticalPreferences.ImmediateArmyLoss(board, projection, scope));
            double score = TacticalPreferences.ResponseAdjustedValue(proposal.Score, baselineCredit, response.Loss, Balance(response.Board, scope) - continuation, board.Policy);
            double surviving = projection.Areas
                .Where(a => a.Owner == board.Country && scope.Contains(a.Id)).SelectMany(a => a.Units).Sum(u => TacticalPreferences.RemainingArmyValue(u, board.Policy));
            if (response.Loss > surviving * board.Policy.OperationalLossTolerance)
                score -= (response.Loss - surviving * board.Policy.OperationalLossTolerance) * board.Policy.FutureRiskWeight;
            evaluated.Add(proposal with { Score = score });
        }

        // Only the compared shortlist competes for first place. Untested original
        // proposals remain legal fallbacks if every compared sequence goes stale.
        return evaluated.Select(p => (Proposal: p, Compared: true))
            .Concat(ordered.Where(p => !contenders.Contains(p)).Select(p => (Proposal: p, Compared: false)))
            .OrderByDescending(p => p.Proposal.OperationPriority)
            .ThenByDescending(p => p.Proposal.MaritimePriority)
            .ThenByDescending(p => p.Proposal.EncirclementTarget >= 0)
            .ThenByDescending(p => p.Compared)
            .ThenByDescending(p => p.Proposal.Score)
            .ThenBy(p => p.Proposal.Source)
            .ThenBy(p => p.Proposal.Target)
            .ThenBy(p => p.Proposal.UnitKey)
            .Select(p => p.Proposal)
            .ToArray();
    }

    /// <summary>Compare different tactical objectives before filling remaining
    /// slots with variants. Ten shots at the same stronghold must not exclude
    /// the only flank attack from a six-candidate response budget.</summary>
    internal static TacticalProposal[] SelectContenders(TacticalProposal[] ordered, int limit)
    {
        var groups = new HashSet<(int Priority, bool Maritime, bool Ring, AiAction Action, int Target)>();
        var selected = new List<TacticalProposal>();
        foreach (var proposal in ordered)
        {
            var attack = proposal.Sequence?.Commands.FirstOrDefault(c => c.Action == AiAction.Attack);
            var action = attack != null ? AiAction.Attack : proposal.Action;
            int target = attack?.Target ?? (proposal.Destination >= 0 ? proposal.Destination : proposal.Target);
            if (groups.Add((proposal.OperationPriority, proposal.MaritimePriority,
                proposal.EncirclementTarget >= 0, action, target))) selected.Add(proposal);
            if (selected.Count >= limit) break;
        }
        foreach (var proposal in ordered)
        {
            if (selected.Count >= limit) break;
            if (!selected.Contains(proposal)) selected.Add(proposal);
        }
        return selected.ToArray();
    }

    private static double Balance(TacticalSnapshot board, IReadOnlySet<int> scope) => scope.Sum(id =>
    {
        var area = board.Areas[id];
        if (!area.Enabled || area.Spectator || area.Owner < 0)
            return 0;
        double value = area.Units.Sum(TacticalUnitStrength.EvaluatePower);
        return area.Alliance == board.Alliance ? value * (area.Owner == board.Country ? 1 : board.Policy.AlliedSupportWeight) : -value;
    });
}
