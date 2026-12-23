namespace WC2.AI;

/// <summary>Execute already ranked, independent production work without a new
/// world capture after each purchase. This creates no additional purchases;
/// uncertain actions remain a boundary, and native execution rechecks each step.</summary>
internal static class TacticalDeterministicBatch
{
    internal static TacticalCommand[] Collect(TacticalSnapshot board, AiBudgetState budget,
        TacticalProposal first, IEnumerable<TacticalProposal> following, Func<int, bool> deterministicCard,
        double milliseconds = double.PositiveInfinity)
    {
        TacticalCommand[] Commands(TacticalProposal p) => p.Sequence?.Commands.ToArray()
            ?? [new(p.Action, p.Source, p.Target, p.UnitKey, p.Destination, Card: p.Card)];
        bool Eligible(TacticalCommand[] orders) => orders.Any(c => c.Card?.Recruit != null)
            && orders.All(c => c.Action is AiAction.Move or AiAction.Card or AiAction.Front
                && (c.Card == null || (c.Card.Recruit != null || c.Card.Construction != NO_CONSTRUCTION
                    || c.Card.Installation != NO_INSTALLATION) && deterministicCard(c.Card.Id)));
        var accepted = Commands(first);
        if (!board.AdaptivePlanning || !Eligible(accepted)) return accepted;
        var current = board;
        var ledger = budget.Copy();
        var used = new HashSet<int>();
        var paidIds = new HashSet<int>();
        var result = new List<TacticalCommand>();
        long nextKey = -8000000;
        int count = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var proposal in new[] { first }.Concat(following))
        {
            // Collection is optional execution work, not extra main-thread
            // search. Keep the accepted prefix when the UI slice is spent.
            if (count >= board.Policy.DeterministicBatchSize || count > 0 && clock.Elapsed.TotalMilliseconds >= milliseconds) break;
            var orders = Commands(proposal);
            if (!Eligible(orders) || proposal.OperationPriority != first.OperationPriority
                || proposal.MaritimePriority != first.MaritimePriority) break;
            var sites = orders.SelectMany(c => new[] { c.Source, c.Target, c.Destination }).Where(id => id >= 0).ToHashSet();
            if (sites.Overlaps(used)) continue; // alternatives for the same production/route
            if (orders.Any(c => c.Card is { Repeatable: false } card && paidIds.Contains(card.Id))) continue;
            var remaining = current;
            var trial = ledger.Copy();
            bool affordable = true;
            foreach (var command in orders.Where(c => c.Card != null))
            {
                var card = command.Card;
                bool emergency = board.CompetingBudgets
                    || TacticalFrontline.Contact(remaining, remaining.Areas[card.Area]);
                if (!trial.Allows(card, remaining, emergency)) { affordable = false; break; }
                remaining = remaining with { Money = remaining.Money - card.Money, Industry = remaining.Industry - card.Industry };
                trial.MoneySpent[(int)card.Category] += card.Money;
                trial.IndustrySpent[(int)card.Category] += card.Industry;
            }
            if (!affordable) { if (proposal == first) return accepted; continue; }
            var remap = orders.Where(c => c.ProducesUnitKey < -1).Select(c => c.ProducesUnitKey)
                .Distinct().ToDictionary(key => key, _ => nextKey--);
            orders = orders.Select(c => c with { UnitKey = remap.GetValueOrDefault(c.UnitKey, c.UnitKey),
                ProducesUnitKey = c.Card?.Recruit != null && c.ProducesUnitKey == -1 ? nextKey--
                    : remap.GetValueOrDefault(c.ProducesUnitKey, c.ProducesUnitKey) }).ToArray();
            var rules = new TacticalRules(current, CancellationToken.None, current.Policy.PlanningNodes);
            var projected = TacticalProposalProjection.Apply(current, proposal with { Sequence = new(orders) }, rules);
            if (projected == null || rules.Exhausted) { if (proposal == first) return accepted; continue; }
            current = projected; ledger = trial;
            result.AddRange(orders); used.UnionWith(sites);
            count++;
            paidIds.UnionWith(orders.Where(c => c.Card != null).Select(c => c.Card.Id));
        }
        return result.Count == 0 ? accepted : result.ToArray();
    }
}
