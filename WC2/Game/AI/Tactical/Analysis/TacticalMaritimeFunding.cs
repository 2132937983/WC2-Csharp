namespace WC2.AI;

/// <summary>Reserve quoted land defence and committed land reinforcement before optional naval
/// expansion. Sufficient funds allow both fronts; existing ships can still fight.</summary>
internal sealed record TacticalMaritimeFunding(int Money, int Industry, bool LandUrgent)
{
    internal static TacticalMaritimeFunding Assess(TacticalSnapshot board, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.CompetingBudgets)
            return new(0, 0, false);
        var rules = new TacticalRules(board, token, board.Policy.MaritimeFundingPlanningNodes);
        var powers = new Dictionary<TacticalUnit, double>();
        double Power(TacticalUnit unit)
        {
            if (!powers.TryGetValue(unit, out double value))
                powers[unit] = value = TacticalUnitStrength.EvaluatePower(unit);
            return value;
        }
        TacticalLandFundingQuotes quotes = null;
        int money = 0, industry = 0;
        bool urgent = false;
        var bridgeheads = (board.CampaignState?.Operations ?? [])
            .Where(o => o.Kind == AiOperationKind.BridgeheadExpansion && o.RingSecuredTurn < 0)
            .Select(o => o.Target).ToHashSet();
        foreach (var site in board.Areas.Where(a => a.Enabled && !a.Sea && !a.Spectator && a.Owner == board.Country
            && (a.StrategicValue >= board.Policy.GarrisonValueThreshold || bridgeheads.Contains(a.Id) || TacticalFrontline.Contact(board, a))))
        {
            if (!rules.TryWork())
                break;
            var scope = rules.Distances(site.Id, 3).Select(p => p.Id).ToHashSet();
            double enemy = scope.Select(id => rules.ReadArea(id)).Where(a => !a.Sea && rules.Hostile(a))
                .Sum(a => a.Units.Sum(Power));
            double own = scope.Select(id => rules.ReadArea(id)).Where(a => !a.Sea && rules.Friendly(a))
                .Sum(a => a.Units.Sum(Power) * TacticalCoalition.Weight(board, a));
            bool bridgehead = bridgeheads.Contains(site.Id)
                && site.Units.Count(u => u.Hp > 0 && !u.Definition.IsNavy()) < 2;
            bool reinforcement = bridgehead || board.CampaignState?.StrategicOperations.Any(o => !o.Maritime
                && (o.NeedsSiegeReinforcement || o.Approach is StrategicApproach.Reinforce or StrategicApproach.Concentrate)
                && o.Members.Any(scope.Contains)) == true;
            if (enemy <= Math.Max(1, own) * board.Policy.MaritimeLandUrgencyRatio && !reinforcement)
                continue;
            urgent = true;
            if ((quotes ??= new(board, Power)).Find(scope) is not { } quote)
                continue;
            int count = Math.Clamp((int)Math.Ceiling(Math.Max(1, enemy - own) / Math.Max(1, quote.Power)),
                1, board.Policy.MaritimeLandReserveUnits);
            money = Math.Max(money, (int)Math.Min(int.MaxValue, (long)quote.Money * count));
            industry = Math.Max(industry, (int)Math.Min(int.MaxValue, (long)quote.Industry * count));
        }
        return new(money, industry, urgent);
    }

    internal bool DeferLanding(TacticalSnapshot board, int target)
    {
        return !CanPrepare(board, 0, 0, target);
    }

    internal bool CanPrepare(TacticalSnapshot board, int money, int industry, int target, bool preserveSeed = true)
    {
        if (!board.AdaptivePlanning || board.CompetingBudgets)
            return board.Money >= money && board.Industry >= industry;
        var seed = preserveSeed && target >= 0 ? TacticalLandingFundingIndex.Seed(board, target)
            : preserveSeed && board.AdaptivePlanning ? (board.LandingRegion?.Clusters ?? [])
                .SelectMany(c => c.Faces).Distinct().Select(id => TacticalLandingFundingIndex.Seed(board, id))
                .OrderBy(s => s.Money + s.Industry * 2d).FirstOrDefault() : (Money: 0, Industry: 0);
        return board.Money - (long)money >= Money + (long)seed.Money
            && board.Industry - (long)industry >= Industry + (long)seed.Industry;
    }
}
