namespace WC2.AI;

/// <summary>Recruit an actual replacement before releasing the last screen.
/// This only adds a prefix to the original action; budgets, capacity, product
/// binding and live departure checks still apply to each normal game action.</summary>
internal sealed class TacticalCoverReliefPlanner(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
{
    private readonly TacticalRules rules = new(board, token, board.Policy.ProtectionPlanningNodes);

    internal TacticalProposal Relieve(TacticalProposal proposal)
    {
        if (!board.AdaptivePlanning || TacticalCoverGuard.Allows(board, TacticalCoverGuard.Commands(proposal), token)) return proposal;
        var original = TacticalCoverGuard.Commands(proposal);
        var prefixes = new List<TacticalCommand>();
        var projected = board;
        double cost = 0;
        foreach (int source in original.Take(1).Where(c => c.Action is AiAction.Move or AiAction.Attack).Select(c => c.Source))
        {
            if (!rules.TryWork()) return proposal;
            var area = projected.Areas[source];
            var fragile = area.Units.Where(u => TacticalCoverGuard.NeedsScreen(u, board.Policy)).ToArray();
            if (area.Owner != board.Country || area.Sea || fragile.Length == 0) continue;
            var choices = (board.CoverRecruits ?? []).Concat(board.Cards)
                .Where(c => c.Area == source && c.Recruit != null && c.Deployment == null && !c.Recruit.Definition.IsNavy()
                    && fragile.All(u => TacticalCoverGuard.Screen(c.Recruit with { Key = int.MinValue }, u, board.Policy)))
                .DistinctBy(c => c.Id).OrderBy(c => c.Money + c.Industry * 2d).ThenBy(c => c.Id);
            foreach (var card in choices)
            {
                if (!rules.TryWork()) return proposal;
                if (!budget.Allows(card, projected, true)) continue;
                const int keyBase = -3300000;
                long key = keyBase - source;
                var recruit = card.Recruit with { Key = key };
                if (!rules.Project(projected).CanEnter(area, recruit, board.Country, board.Alliance)) continue;
                var prefix = new TacticalCommand[] { new(AiAction.Card, source, source, -1, Card: card, ProducesUnitKey: key),
                    new(AiAction.Front, source, source, key) };
                var spawn = new TacticalProposal(AiAction.Card, source, source, 0, -1, 1, "replace the local screen", card, Sequence: new(prefix));
                var next = TacticalProposalProjection.Apply(projected, spawn, rules);
                if (next == null) continue;
                // Reserve every original purchase as well. A cover prefix must
                // not make the accepted original production chain unaffordable.
                var treasury = next;
                bool affordable = true;
                foreach (var purchase in original.Where(c => c.Card != null).Select(c => c.Card))
                {
                    if (!budget.Allows(purchase, treasury, true)) { affordable = false; break; }
                    treasury = treasury with { Money = treasury.Money - purchase.Money, Industry = treasury.Industry - purchase.Industry };
                }
                if (!affordable) continue;
                projected = next; prefixes.AddRange(prefix);
                cost += (card.Money + card.Industry * 2d) * board.Policy.CostWeight;
                break;
            }
            if (prefixes.Count > 0 && TacticalCoverGuard.Allows(projected, original, token)) break;
        }
        if (prefixes.Count == 0 || proposal.Score <= cost || !TacticalCoverGuard.Allows(projected, original, token)) return proposal;
        var first = prefixes[0];
        return proposal with { Action = AiAction.Card, Source = first.Source, Target = first.Target, UnitKey = -1, Slot = 0,
            Card = first.Card, Destination = -1, Sequence = new(prefixes.Concat(original)), Score = proposal.Score - cost,
            Reason = "recruit a replacement screen before releasing the previous escort" };
    }
}
