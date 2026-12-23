namespace WC2.AI;

/// <summary>Expose real conditional production as ordinary budget components.
/// The baseline and every smaller fallback have already been independently
/// searched and safety checked. Never truncate a full-force projection.</summary>
internal static class TacticalCombatBudgetRequests
{
    internal static List<TacticalFundingRequest> Expand(IReadOnlyList<TacticalFundingRequest> requests)
    {
        var result = new List<TacticalFundingRequest>();
        var families = requests.Where(r => r.Use == TacticalFundingUse.Spend && r.Proposal?.CombatFunding != null)
            .GroupBy(r => r.Proposal.CombatFunding.Family).ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var request in requests)
        {
            var combat = request.Proposal?.CombatFunding;
            if (request.Use != TacticalFundingUse.Spend || combat == null || combat.ImmediatePurchases <= 0
                || combat.ImmediatePurchases >= combat.Purchases)
            { result.Add(request); continue; }
            var basis = families[combat.Family].Where(r => r.Plan == request.Plan
                    && r.Proposal.CombatFunding.Purchases == combat.ImmediatePurchases
                    && r.Proposal.CombatFunding.ImmediatePurchases == r.Proposal.CombatFunding.Purchases
                    && r.Money <= request.Money && r.Industry <= request.Industry)
                .OrderByDescending(r => r.Value).ThenBy(r => r.Money + r.Industry * 2d).FirstOrDefault();
            if (basis == null) { result.Add(request); continue; }
            if (basis.Money == request.Money && basis.Industry == request.Industry)
            { result.Add(request); continue; }
            // Dominated full-force variants need not reserve extra resources.
            if (request.Value <= basis.Value) continue;
            result.Add(request with
            {
                Use = TacticalFundingUse.Save,
                Money = request.Money - basis.Money,
                Industry = request.Industry - basis.Industry,
                Value = request.Value - basis.Value,
                Purpose = TacticalFundingPurpose.CombatContingency,
                SharedKey = $"contingency/{request.Plan}/{combat.Family}",
                RequiresGrant = basis.FundingKey,
                RequiresProposal = basis.Proposal,
                Description = $"conditional continuation: {combat.ImmediatePurchases} committed purchases, up to {combat.Purchases} total; {request.Description}",
                Condition = "use later purchases only if observed combat still needs them"
            });
        }
        return result;
    }
}
