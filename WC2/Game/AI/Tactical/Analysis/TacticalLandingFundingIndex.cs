using System.Runtime.CompilerServices;

namespace WC2.AI;

/// <summary>Only immutable quote arrays are indexed. Country balances and land
/// commitments remain live inputs; snapshot replacement releases old indexes.</summary>
internal static class TacticalLandingFundingIndex
{
    private sealed record Price(int Money, int Industry);
    private static readonly ConditionalWeakTable<TacticalCard[], Price> drafts = new();
    private static readonly ConditionalWeakTable<TacticalLandingCost[], Dictionary<int, TacticalLandingCost>> seeds = new();

    internal static (int Money, int Industry) Seed(TacticalSnapshot board, int target)
    {
        if (board.LandingCosts is { Length: > 0 } costs)
        {
            var index = seeds.GetValue(costs, quotes =>
            {
                var result = new Dictionary<int, TacticalLandingCost>();
                foreach (var quote in quotes)
                    if (!result.TryGetValue(quote.Area, out var previous)
                        || quote.Money + quote.Industry * 2d < previous.Money + previous.Industry * 2d)
                        result[quote.Area] = quote;
                return result;
            });
            if (index.TryGetValue(target, out var seed))
                return (seed.Money, seed.Industry);
        }
        var draft = drafts.GetValue(board.Cards, cards =>
        {
            TacticalCard best = null;
            foreach (var card in cards)
                if (card.Recruit != null && !card.Recruit.Definition.IsNavy() && card.Deployment == null
                    && (best == null || card.Money + card.Industry * 2d < best.Money + best.Industry * 2d))
                    best = card;
            return new(best?.Money ?? 0, best?.Industry ?? 0);
        });
        return (draft.Money, draft.Industry);
    }
}
