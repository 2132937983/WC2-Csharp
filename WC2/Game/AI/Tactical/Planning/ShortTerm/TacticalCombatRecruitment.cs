namespace WC2.AI;

internal static partial class TacticalCombatPlanner
{
    /// <summary>Additional bounded alternatives; the original baseline/single
    /// recruit quota is unchanged. Reserve the full force in the hypothetical
    /// battle, but execute later purchases only when their first action is due.</summary>
    private static IEnumerable<TacticalProposal> RecruitBatches(TacticalSnapshot board, HashSet<long> keys,
        TacticalCard[] cards, Position baseline, double[] pressure, AiBudgetState budget, TacticalProcurement procurement, int workLimit,
        CancellationToken token, TacticalReadSet reads)
    {
        int alternatives = cards.Count(c => c.Repeatable) * Math.Max(0, board.Policy.CombatRecruitBatch - 1);
        if (alternatives == 0) yield break;
        int quota = Math.Max(1, Math.Min(board.Policy.ProductionPlanningNodes, Math.Max(1, workLimit / 4)) / alternatives);
        for (int index = 0; index < cards.Length; index++)
        {
            var card = cards[index];
            if (!card.Repeatable) continue;
            var area = board.Areas[card.Area];
            var recruits = new List<TacticalUnit>();
            var purchases = new List<TacticalCard>();
            var projected = board with { Areas = (TacticalArea[])board.Areas.Clone() };
            for (int count = 1; count <= board.Policy.CombatRecruitBatch; count++)
            {
                token.ThrowIfCancellationRequested();
                if (!budget.Allows(card, projected, TacticalFrontline.Contact(board, area))) break;
                var recruit = card.Recruit with { Key = -4000000 + index * board.Policy.CombatRecruitBatch + count - 1,
                    Slot = projected.Areas[area.Id].Units.Length, Active = true };
                var legal = new TacticalRules(projected, token, reads: reads);
                if (!legal.CanEnter(projected.Areas[area.Id], recruit, board.Country, board.Alliance)) break;
                recruits.Add(recruit);
                purchases.Add(card);
                projected.Areas[area.Id] = projected.Areas[area.Id] with
                {
                    Units = Slots(projected.Areas[area.Id].Units.Append(recruit))
                };
                projected = projected with { Money = projected.Money - card.Money, Industry = projected.Industry - card.Industry };
                if (count < 2) continue;
                var active = new HashSet<long>(keys);
                active.UnionWith(recruits.Select(u => u.Key));
                var battle = Search(projected, active, pressure, quota, token, reads, budget: budget);
                // No abstract army-count bonus: every planned purchase must
                // actually participate in this proposed battle sequence.
                if (battle.Orders == null || recruits.Any(u => !battle.Orders.Any(c => c.UnitKey == u.Key))) continue;
                double cost = purchases.Sum(c => (c.Money + c.Industry * 2) * board.Policy.CostWeight * budget.Pressure(c, board.Policy));
                double improvement = battle.Utility - baseline.Utility;
                if (improvement <= cost) continue;
                var sequence = RecruitmentOrders(purchases, recruits, battle.Orders, board.Policy.ProductionStep);
                double firstCost = (card.Money + card.Industry * 2) * board.Policy.CostWeight * budget.Pressure(card, board.Policy);
                double context = procurement.RecruitValue(card) - firstCost;
                // Compare against the single-recruit proposal on the same
                // scale. Mission context is credited once, never per head.
                yield return new(AiAction.Card, area.Id, area.Id, 0, -1, context + improvement * .8 - (cost - firstCost),
                    $"staged recruitment and combat: {count} recruits, {battle.Hits} planned hits", card, Sequence: sequence,
                    CombatFunding: FundingFamily(card, sequence));
            }
        }
    }

    private static TacticalCombatFunding FundingFamily(TacticalCard card, TacticalSequence sequence)
        => TacticalCombatFunding.Describe($"combat/{card.Area}/{card.Id}", sequence);

    internal static TacticalSequence RecruitmentOrders(IReadOnlyList<TacticalCard> purchases,
        IReadOnlyList<TacticalUnit> recruits, IReadOnlyList<TacticalCommand> actions, int step)
    {
        var commands = new List<TacticalCommand>();
        var unbuilt = Enumerable.Range(0, recruits.Count).ToHashSet();
        void Purchase(int index, bool review)
        {
            var card = purchases[index];
            int target = review ? actions.FirstOrDefault(c => c.UnitKey == recruits[index].Key && c.Action == AiAction.Attack)?.Target ?? -1 : -1;
            commands.Add(new(AiAction.Card, card.Area, card.Area, -1, Card: card,
                ProducesUnitKey: recruits[index].Key, ReviewRecruitTarget: target));
            unbuilt.Remove(index);
        }
        step = Math.Max(1, step);
        for (int index = 0; index < Math.Min(step, recruits.Count); index++) Purchase(index, false);
        foreach (var action in actions ?? [])
        {
            int index = unbuilt.FirstOrDefault(i => recruits[i].Key == action.UnitKey, -1);
            if (index >= 0)
                foreach (int next in unbuilt.Where(i => i >= index).Order().Take(step).ToArray()) Purchase(next, true);
            commands.Add(action);
        }
        foreach (int index in unbuilt.ToArray()) Purchase(index, false);
        return new(commands);
    }
}
