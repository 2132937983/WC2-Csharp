namespace WC2.AI;

internal sealed record TacticalProductionPackage(TacticalSnapshot Board, TacticalCommand[] Builds,
    TacticalCard[] Purchases, TacticalUnit[] Recruits, double Cost);

/// <summary>Native production previews supply legal structures/drafts. This
/// adapter charges the complete package and preserves newborn AP/readiness;
/// an affordable building alone is never a counterattack.</summary>
internal static class TacticalLocalProduction
{
    internal static IEnumerable<TacticalProductionPackage> Packages(TacticalSnapshot board, AiBudgetState budget,
        IReadOnlySet<int> sites, TacticalRules rules)
    {
        var options = new List<TacticalFootholdOption>();
        foreach (int site in sites.Order())
        {
            var area = board.Areas[site];
            if (!area.Enabled || area.Busy || area.Sea || area.Owner != board.Country) continue;
            if (board.LocalProductionSites?.TryGetValue(site, out var native) == true)
                options.AddRange(TacticalProductionOptions.MinimalRecruitChains(native));
            else
                foreach (var card in board.Cards.Where(c => c.Area == site && c.Category == AiSpend.Reinforcement
                    && c.Recruit != null && c.Deployment == null))
                    options.Add(new(site, site, null, new([new(card.Id, card.ArmyId, card.Money,
                        card.Industry, card.Power, card.Recruit, card.Repeatable)])));
        }
        var alternatives = options.SelectMany(o => o.Recruits.Choices.Where(c => c.Recruit != null)
            .Select(c => (Option: o, Choice: c)))
            .OrderByDescending(p => TacticalUnitStrength.EvaluatePower(p.Choice.Recruit)
                / Math.Max(1, p.Choice.Money + p.Choice.Industry * 2 + p.Option.Builds.Sum(c => c.Money + c.Industry * 2)))
            .ThenBy(p => p.Option.Site).ThenBy(p => p.Choice.CardId);
        int serial = 0;
        foreach (var (option, choice) in alternatives)
        {
            if (!rules.TryWork()) yield break;
            var current = board with { Areas = (TacticalArea[])board.Areas.Clone() };
            var ledger = budget.Copy();
            var builds = option.Builds.Select(c => new TacticalCommand(AiAction.Card, option.Site, option.Site, -1, Card: c)).ToArray();
            bool Buy(TacticalCard card)
            {
                if (!ledger.Allows(card, current, true)) return false;
                current = current with { Money = current.Money - card.Money, Industry = current.Industry - card.Industry };
                ledger.MoneySpent[(int)card.Category] += card.Money;
                ledger.IndustrySpent[(int)card.Category] += card.Industry;
                return true;
            }
            bool affordable = true;
            foreach (var build in option.Builds)
                if (!Buy(build)) { affordable = false; break; }
            if (!affordable) continue;
            var site = current.Areas[option.Site];
            current.Areas[site.Id] = site with { City = option.ProjectedCity < 0 ? site.City : option.ProjectedCity,
                Industry = option.ProjectedIndustry < 0 ? site.Industry : option.ProjectedIndustry };
            var draft = new TacticalCard(choice.CardId, site.Id, 0, -1, AiSpend.Reinforcement,
                choice.Money, choice.Industry, choice.ArmyId, choice.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION,
                Recruit: choice.Recruit, Repeatable: choice.Repeatable);
            var purchases = new List<TacticalCard>();
            var recruits = new List<TacticalUnit>();
            double cost = option.Builds.Sum(c => (c.Money + c.Industry * 2) * board.Policy.CostWeight);
            int limit = choice.Repeatable ? board.Policy.CombatRecruitBatch : 1;
            for (int count = 0; count < limit; count++)
            {
                if (!rules.TryWork()) yield break;
                var recruit = choice.Recruit with { Key = -6000000 - serial++, Slot = current.Areas[site.Id].Units.Length };
                if (!rules.Project(current).CanEnter(current.Areas[site.Id], recruit, board.Country, board.Alliance)
                    || !Buy(draft)) break;
                current.Areas[site.Id] = current.Areas[site.Id] with
                    { Units = current.Areas[site.Id].Units.Append(recruit).ToArray() };
                purchases.Add(draft);
                recruits.Add(recruit);
                cost += (draft.Money + draft.Industry * 2) * board.Policy.CostWeight;
                // The next iteration mutates its array; each alternative owns a copy.
                yield return new(current with { Areas = (TacticalArea[])current.Areas.Clone() }, builds,
                    purchases.ToArray(), recruits.ToArray(), cost);
            }
        }
    }
}

internal static class TacticalLocalCounterattack
{
    internal static TacticalProposal Plan(TacticalSnapshot board, int source, IReadOnlySet<int> neighborhood,
        IReadOnlySet<int> threats, AiBudgetState budget, CancellationToken token)
    {
        if (board.Policy.CombatDepth == 0) return null;
        var allowance = new TacticalWorkBudget(board.Policy.LocalCounterPlanningNodes);
        var rules = new TacticalRules(board, token, sharedBudget: allowance);
        var keys = neighborhood.SelectMany(id => board.Areas[id].Owner == board.Country
            ? board.Areas[id].Units.Select(u => u.Key) : []).ToHashSet();
        TacticalProposal best = null;
        foreach (var package in TacticalLocalProduction.Packages(board, budget, neighborhood, rules))
        {
            if (allowance.Exhausted) break;
            if (package.Recruits.Any(u => !u.Active || u.Movement <= 0)) continue;
            var active = new HashSet<long>(keys);
            active.UnionWith(package.Recruits.Select(u => u.Key));
            // Each alternative is bounded as well as the complete local query.
            var battle = TacticalCombatPlanner.LocalBattle(package.Board, active, threats,
                Math.Max(128, board.Policy.LocalCounterPlanningNodes / 8), token, allowance);
            if (battle.Value <= package.Cost || package.Recruits.Any(u => !battle.Orders.Any(c =>
                c.Action == AiAction.Attack && c.UnitKey == u.Key))) continue;
            var after = TacticalThreatAssessment.Against(rules.Project(battle.Board), source);
            if (!after.Complete) continue;
            double friendly = battle.Board.Areas[source].Units.Sum(TacticalUnitStrength.EvaluatePower);
            var remainingThreats = after.Origins.ToHashSet();
            foreach (int id in neighborhood.Where(id => id != source))
            {
                var area = battle.Board.Areas[id];
                if (!rules.Friendly(area)) continue;
                foreach (var unit in area.Units)
                    if (TacticalThreatAssessment.BestDamage(rules.Project(battle.Board), area, unit,
                        remainingThreats, neighborhood, true) > 0)
                        friendly += TacticalUnitStrength.EvaluatePower(unit) * TacticalCoalition.WeightAgainst(board, area, remainingThreats);
            }
            if (rules.Exhausted) continue;
            if (after.Power > friendly * board.Policy.BreakoutWeaknessRatio) continue;
            var sequence = package.Builds.Concat(TacticalCombatPlanner.RecruitmentOrders(package.Purchases,
                package.Recruits, battle.Orders, board.Policy.ProductionStep).Commands).ToArray();
            if (!TacticalCoverGuard.Allows(board, sequence, token)) continue;
            double score = 150 + battle.Value - package.Cost;
            if (best != null && best.Score >= score) continue;
            var first = sequence[0];
            best = new(first.Action, first.Source, first.Target, 0, first.UnitKey, score,
                "local build recruit counterattack instead of capture breakout", first.Card,
                Sequence: new(sequence), OperationPriority: 1);
        }
        return best;
    }
}
