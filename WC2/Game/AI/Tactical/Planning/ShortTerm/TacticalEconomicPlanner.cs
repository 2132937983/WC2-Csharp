namespace WC2.AI;

/// <summary>Compose legal rear purchases on one projected treasury. Economic
/// preferences rank candidates; the budget constraint retains real reserves.</summary>
internal static class TacticalEconomicPlanner
{
    internal static TacticalProposal Plan(TacticalSnapshot board, AiBudgetState budget,
        Dictionary<TacticalCard, double> scores, TacticalProposal offensive)
    {
        if (!board.PostAttackPlanning) return null;
        double factor = TacticalPreferences.ConstructionBudgetFactor(board.Maritime?.Active == true);
        double openingMoney = budget.Turn == board.Turn ? budget.OpeningMoney : board.Money;
        double openingIndustry = budget.Turn == board.Turn ? budget.OpeningIndustry : board.Industry;
        double moneyLimit = Math.Max(0, openingMoney * board.Policy.ConstructionShare * factor - budget.MoneySpent[(int)AiSpend.Construction]);
        double industryLimit = Math.Max(0, openingIndustry * board.Policy.ConstructionShare * factor - budget.IndustrySpent[(int)AiSpend.Construction]);
        int earmarkedMoney = offensive?.Sequence?.Commands.Sum(c => c.Card?.Money ?? 0) ?? 0;
        int earmarkedIndustry = offensive?.Sequence?.Commands.Sum(c => c.Card?.Industry ?? 0) ?? 0;
        var remaining = board with { Money = board.Money - earmarkedMoney, Industry = board.Industry - earmarkedIndustry };
        var orders = new List<TacticalCommand>();
        var sites = new HashSet<int>();
        double score = 0;
        foreach (var entry in scores.OrderByDescending(p => p.Value).ThenBy(p => p.Key.Area).ThenBy(p => p.Key.Id))
        {
            var card = entry.Key;
            if (orders.Count >= 256) break;
            if (sites.Contains(card.Area) || card.Money > moneyLimit || card.Industry > industryLimit
                || !budget.Allows(card, remaining, false)) continue;
            sites.Add(card.Area);
            orders.Add(new(AiAction.Card, card.Area, card.Area, -1, Card: card));
            moneyLimit -= card.Money; industryLimit -= card.Industry;
            remaining = remaining with { Money = remaining.Money - card.Money, Industry = remaining.Industry - card.Industry };
            score = Math.Max(score, entry.Value);
        }
        if (orders.Count == 0) return null;
        var first = orders[0];
        return new(AiAction.Card, first.Source, first.Target, 0, -1,
            TacticalPreferences.EconomicBatchValue(score, board.Maritime?.Active == true), "batched rear economic construction",
            first.Card, Sequence: new(orders));
    }
}
