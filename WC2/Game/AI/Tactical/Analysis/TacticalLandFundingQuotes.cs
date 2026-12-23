namespace WC2.AI;

/// <summary>Cheapest effective land reinforcement per production site. Stable
/// ranks preserve the old nationwide quote order when efficiencies are equal.</summary>
internal sealed class TacticalLandFundingQuotes
{
    internal readonly record struct Quote(int Money, int Industry, double Power, int Rank)
    {
        internal double CostPerPower => (Money + Industry * 2d) / Math.Max(1, Power);
    }

    private readonly Dictionary<int, Quote> sites = new();

    internal TacticalLandFundingQuotes(TacticalSnapshot board, Func<TacticalUnit, double> power)
    {
        int rank = 0;
        void Add(int area, int money, int industry, TacticalUnit unit)
        {
            if (unit == null || unit.Definition.IsNavy() || board.Areas[area].Owner != board.Country)
                return;
            var quote = new Quote(money, industry, power(unit), rank++);
            if (!sites.TryGetValue(area, out var previous) || Better(quote, previous))
                sites[area] = quote;
        }
        foreach (var card in board.Cards.Concat(board.CoverRecruits ?? []))
            if (card.Recruit != null && card.Deployment == null)
                Add(card.Area, card.Money, card.Industry, card.Recruit);
        foreach (var site in board.LocalProductionSites ?? [])
        {
            if (board.Areas[site.Key].Owner != board.Country)
                continue;
            foreach (var option in site.Value.Options)
            {
                if (option.Recruits == null)
                    continue;
                int money = option.Builds.Sum(b => b.Money), industry = option.Builds.Sum(b => b.Industry);
                foreach (var card in option.Recruits.Choices)
                    Add(site.Key, money + card.Money, industry + card.Industry, card.Recruit);
            }
        }
        foreach (var site in board.Expeditions?.Ground ?? [])
            foreach (var option in site.Value.Options)
            {
                if (option.Recruits == null || option.Site != site.Key || option.MoveDestination != site.Key) continue;
                int money = option.Builds.Sum(b => b.Money), industry = option.Builds.Sum(b => b.Industry);
                foreach (var card in option.Recruits.Choices)
                    Add(site.Key, money + card.Money, industry + card.Industry, card.Recruit);
            }
    }

    private static bool Better(Quote candidate, Quote previous) => candidate.CostPerPower < previous.CostPerPower
        || candidate.CostPerPower == previous.CostPerPower && candidate.Rank < previous.Rank;

    internal Quote? Find(IEnumerable<int> scope)
    {
        Quote? best = null;
        foreach (int area in scope)
            if (sites.TryGetValue(area, out var quote) && (!best.HasValue || Better(quote, best.Value)))
                best = quote;
        return best;
    }
}
