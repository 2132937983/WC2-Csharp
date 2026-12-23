namespace WC2.AI;

internal static partial class TacticalCombatPlanner
{
    private sealed record GroundAlternative(TacticalProposal Proposal, TacticalSnapshot Result, TacticalUnit Recruit);
    /// <summary>Compare paid strategic attacks plus a same-target concentration
    /// against the unchanged ground-only baseline. All sorties share the real
    /// treasury, policy ledger, cooldown availability and per-target limit.</summary>
    private static IEnumerable<TacticalProposal> StrategySupportedBattles(TacticalSnapshot board, HashSet<long> keys,
        HashSet<int> local, Position baseline, double[] pressure, AiBudgetState budget, List<GroundAlternative> ground,
        CancellationToken token, TacticalReadSet reads)
    {
        var methods = TacticalStrategyAttackRules.Methods(board).Where(m => local.Contains(m.Operation.Area)
                && board.Areas[m.Operation.Area].Units.Length > 0
                && board.Areas[m.Operation.Area].Alliance != board.Alliance
                && m.Money <= board.Money && m.Industry <= board.Industry)
            .OrderBy(m => m.Operation.Area).ThenBy(m => m.Money + m.Industry * 2d)
            .ThenBy(m => m.Operation.Id).ThenBy(m => m.Preparation.FirstOrDefault()?.Area ?? -1).ToArray();
        var candidates = methods.Take(board.Policy.CombatStrikeCandidates).ToArray();
        if (candidates.Length == 0)
            yield break;
        var allowance = new TacticalWorkBudget(board.Policy.CombatStrikePlanningNodes);
        int quota = Math.Max(1, board.Policy.CombatStrikePlanningNodes
            / (candidates.Length * Math.Max(1, board.Policy.AirStrikesPerTarget)));
        foreach (var opening in candidates)
        {
            var current = board;
            var ledger = budget.Copy();
            var used = new HashSet<int>();
            var orders = new List<TacticalCommand>();
            double value = 0;
            bool prepared = true;
            foreach (var preparation in opening.Preparation)
            {
                if (!ledger.Allows(preparation, current, true))
                {
                    prepared = false;
                    break;
                }
                var command = new TacticalCommand(AiAction.Card, preparation.Area, preparation.Area, -1, Card: preparation);
                var projected = TacticalProposalProjection.Apply(current,
                    new(AiAction.Card, preparation.Area, preparation.Area, 0, -1, 0, "prepare strategic attack", preparation,
                        Sequence: new([command])), new(current, token, sharedBudget: allowance, reads: reads));
                if (projected == null)
                {
                    prepared = false;
                    break;
                }
                value -= (preparation.Money + preparation.Industry * 2d) * board.Policy.CostWeight * ledger.Pressure(preparation, board.Policy);
                ledger.MoneySpent[(int)preparation.Category] += preparation.Money;
                ledger.IndustrySpent[(int)preparation.Category] += preparation.Industry;
                orders.Add(command);
                current = projected;
            }
            if (!prepared)
                continue;
            var card = opening.Operation;
            int attacks = 0;
            while (card != null && !allowance.Exhausted)
            {
                token.ThrowIfCancellationRequested();
                if (!ledger.Allows(card, current, true))
                    break;
                var rules = new TacticalRules(current, token, sharedBudget: allowance, reads: reads);
                var target = rules.ReadArea(card.Area);
                if (target.Units.Length == 0 || !rules.Hostile(target))
                    break;
                var after = TacticalStrategyAttackRules.Project(card, target);
                double cost = (card.Money + card.Industry * 2) * board.Policy.CostWeight * ledger.Pressure(card, board.Policy);
                var front = after.Units.FirstOrDefault(u => u.Key == target.Units[0].Key);
                var effect = new CombatForecast(target.Units[0].Hp - (front?.Hp ?? 0), 0, front == null ? 1 : 0, 0, false);
                value += TacticalStrategyAttackRules.Value(card, target, rules) + rules.AttackOpportunity(target, effect) - cost;
                var areas = (TacticalArea[])current.Areas.Clone();
                areas[target.Id] = after;
                current = current with
                {
                    Areas = areas,
                    Money = current.Money - card.Money,
                    Industry = current.Industry - card.Industry
                };
                if (target.Sea && after.Units.Length == 0)
                    TacticalDefeatRules.Settle(current, areas, target.Owner, -1);
                ledger.MoneySpent[(int)AiSpend.Strike] += card.Money;
                ledger.IndustrySpent[(int)AiSpend.Strike] += card.Industry;
                ledger.Strikes[card.Area] = ledger.Strikes.GetValueOrDefault(card.Area) + 1;
                orders.Add(new(AiAction.Card, card.Area, card.Area, -1, Card: card));
                attacks++;
                if (!card.Repeatable)
                    used.Add(card.Id);
                // The follow-up must help defeat this target, not borrow the
                // payoff of an unrelated easy fight elsewhere in the sector.
                var battle = Search(current, keys, pressure, quota, token, reads,
                    new HashSet<int> { target.Id }, new TacticalWorkBudget(quota, allowance.Spend), ledger);
                double combined = value + battle.Utility * .8;
                double spent = board.Money - current.Money + (board.Industry - current.Industry) * 2d;
                foreach (var draft in ground)
                    if (PreferGround(board, draft, battle.Board, target.Id, spent))
                        combined = Math.Min(combined, draft.Proposal.Score - board.Policy.CombatRecruitPreference);
                if (battle.Orders?.Length > 0 && combined > baseline.Utility)
                {
                    var sequence = new TacticalSequence(orders.Concat(battle.Orders));
                    yield return new(AiAction.Card, orders[0].Source, orders[0].Target, 0, -1, combined,
                        $"strategic suppression and concentration: {attacks} attacks, {battle.Hits} unit hits", orders[0].Card,
                        Sequence: sequence, CombatFunding: TacticalCombatFunding.Describe(
                            $"strategic/{opening.Operation.Id}/{opening.Operation.Area}/{opening.Preparation.FirstOrDefault()?.Area ?? -1}", sequence));
                }
                card = methods.Where(m => m.Operation.Area == opening.Operation.Area
                        && (m.Preparation.Length == 0 || m.Preparation.SequenceEqual(opening.Preparation)))
                    .Select(m => m.Operation).DistinctBy(c => c.Id)
                    .Where(c => !used.Contains(c.Id) && ledger.Allows(c, current, true))
                    .OrderByDescending(c => TacticalStrategyAttackRules.Value(c, after, rules)
                        - (c.Money + c.Industry * 2) * board.Policy.CostWeight * ledger.Pressure(c, board.Policy))
                    .ThenBy(c => c.Id).FirstOrDefault();
            }
        }
    }

    private static bool PreferGround(TacticalSnapshot before, GroundAlternative draft, TacticalSnapshot air,
        int target, double airCost)
    {
        var policy = before.Policy;
        if (policy.CombatRecruitPreference <= 0 || !TacticalStrategyAttackRules.Capabilities(draft.Proposal.Card).CreatesFriendlyUnits
            || draft.Proposal.Card.Money + draft.Proposal.Card.Industry * 2d > airCost)
            return false;
        double airOutput = before.Areas[target].Units.Sum(u => u.Hp) - air.Areas[target].Units.Sum(u => u.Hp);
        double groundOutput = before.Areas[target].Units.Sum(u => u.Hp) - draft.Result.Areas[target].Units.Sum(u => u.Hp);
        if (airOutput <= 0 || groundOutput < airOutput * policy.CombatEquivalentOutputRatio)
            return false;
        var participants = draft.Proposal.Sequence.Commands.Where(c => c.Action == AiAction.Attack)
            .Select(c => c.UnitKey).Append(draft.Recruit.Key).ToHashSet();
        var initial = before.Areas.Where(a => a.Owner == before.Country).SelectMany(a => a.Units)
            .Where(u => participants.Contains(u.Key)).Append(draft.Recruit).ToArray();
        double remaining = draft.Result.Areas.Where(a => a.Owner == before.Country).SelectMany(a => a.Units)
            .Where(u => participants.Contains(u.Key)).Sum(u => u.Hp);
        return draft.Result.Areas.Any(a => a.Owner == before.Country && a.Units.Any(u => u.Key == draft.Recruit.Key && u.Hp > 0))
            && initial.Sum(u => u.Hp) - remaining <= initial.Sum(u => u.MaxHp) * policy.CombatRecruitLossTolerance;
    }
}
