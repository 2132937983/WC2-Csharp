namespace WC2.AI;

internal enum ScarceResource { Balanced, Money, Industry }

/// <summary>Rear investment follows relative per-turn income coverage, measured against
/// the country's unlocked recruitment costs. Gains come from real building rules.</summary>
internal static class TacticalEconomy
{
    /// <summary>Submit independent rear builds once, with a shared resource
    /// ledger and one choice per site. A batch's score is not the sum of builds,
    /// so a large country does not outbid a useful attack just by owning cities.</summary>
    internal static TacticalProposal Batch(TacticalSnapshot board, AiBudgetState budget,
        Dictionary<TacticalCard, double> scores, TacticalProposal offensive = null)
    {
        if (!board.PostAttackPlanning) return null;
        double factor = board.Maritime?.Active == true ? .5 : 1;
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
            score * (board.Maritime?.Active == true ? .35 : 1), "batched rear economic construction",
            first.Card, Sequence: new(orders));
    }

    internal static TacticalResourceDemand Demand(IEnumerable<(double Money, double Industry)> prices)
    {
        var values = prices.ToArray();
        static double Reference(IEnumerable<double> costs)
        {
            var positive = costs.Where(c => c > 0).Order().ToArray();
            return positive.Length == 0 ? 0 : positive[(positive.Length - 1) / 2] * 2;
        }
        return new(Reference(values.Select(p => p.Money)), Reference(values.Select(p => p.Industry)));
    }

    internal static ScarceResource Scarcity(TacticalSnapshot board)
    {
        var demand = board.ResourceDemand ?? Demand(board.Cards.Where(c => c.Category == AiSpend.Reinforcement)
            .DistinctBy(c => c.Id).Select(c => ((double)c.Money, (double)c.Industry)));
        return Scarcity(board.MoneyIncome, board.IndustryIncome, demand);
    }

    internal static ScarceResource Scarcity(int moneyIncome, int industryIncome, TacticalResourceDemand demand)
    {
        double money = demand.Money > 0 ? moneyIncome / demand.Money : double.PositiveInfinity;
        double industry = demand.Industry > 0 ? industryIncome / demand.Industry : double.PositiveInfinity;
        return money < industry * .85 ? ScarceResource.Money
            : industry < money * .85 ? ScarceResource.Industry : ScarceResource.Balanced;
    }

    internal static (double Tax, double Industry) Gains(TacticalCard card)
    {
        if (card.TaxGain > 0 || card.IndustryGain > 0) return (card.TaxGain, card.IndustryGain);
        // Compatibility for old detached test boards; live capture always records
        // separate gains and never guesses from a card's name or artwork.
        return card.Construction == INDUSTRY ? (0, card.EconomicGain / 2) : (card.EconomicGain, 0);
    }

    internal static double FrontlineBonus(TacticalSnapshot board, TacticalCard card)
    {
        var gain = Gains(card);
        return Scarcity(board) switch
        {
            ScarceResource.Money => Math.Min(8, gain.Tax * 2),
            ScarceResource.Industry => Math.Min(8, gain.Industry * 4),
            _ => 0
        };
    }

    internal static Dictionary<TacticalCard, double> RearScores(TacticalSnapshot board, AiBudgetState budget,
        double[] pressure)
    {
        var candidates = board.Cards.Where(c => c.Category == AiSpend.Construction
            && board.Areas[c.Area].Enabled && !board.Areas[c.Area].Busy && board.Areas[c.Area].Owner == board.Country
            && pressure[c.Area] == 0 && !TacticalFrontline.Contact(board, board.Areas[c.Area])
            && budget.Allows(c, board, false)).ToArray();
        var scarce = Scarcity(board);
        Dictionary<TacticalCard, double> Score(bool preferred)
        {
            var scores = new Dictionary<TacticalCard, double>();
            foreach (var card in candidates)
            {
                var gain = Gains(card);
                double income = preferred ? scarce switch
                {
                    ScarceResource.Money => gain.Tax,
                    ScarceResource.Industry => gain.Industry * 2,
                    _ => gain.Tax + gain.Industry * 2
                } : gain.Tax + gain.Industry * 2;
                if (income <= 0) continue;
                double value = 30 + Math.Min(120, income * 8) - board.Areas[card.Area].Units.Sum(u => u.Hp) * .02
                    - (card.Money + card.Industry * 2) * board.Policy.CostWeight * budget.Pressure(card, board.Policy);
                if (value > 0) scores[card] = value;
            }
            return scores;
        }
        var preferredScores = Score(true);
        // Prefer construction that actually fixes the scarce resource. If it
        // cannot be improved legally/affordably, allow another productive build.
        return preferredScores.Count > 0 ? preferredScores : Score(false);
    }
}
