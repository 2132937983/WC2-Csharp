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
        Dictionary<TacticalCard, double> scores, TacticalProposal offensive = null) =>
        TacticalEconomicPlanner.Plan(board, budget, scores, offensive);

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
        return TacticalPreferences.ResourceScarcity(moneyIncome, industryIncome, demand);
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
        return TacticalPreferences.FrontlineEconomicBonus(Scarcity(board), gain.Tax, gain.Industry);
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
                double income = TacticalPreferences.EconomicIncome(scarce, gain.Tax, gain.Industry, preferred);
                if (income <= 0) continue;
                double value = TacticalPreferences.RearConstructionValue(income, board.Areas[card.Area].Units.Sum(u => u.Hp),
                    (card.Money + card.Industry * 2) * board.Policy.CostWeight, budget.Pressure(card, board.Policy));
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
