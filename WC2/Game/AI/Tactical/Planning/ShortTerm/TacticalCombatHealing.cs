namespace WC2.AI;

internal static partial class TacticalCombatPlanner
{
    /// <summary>Healing is an optional step inside the existing bounded battle
    /// search. Re-evaluate actual wounded states after each hit; restoring HP
    /// never restores movement. Damage gains are scored by subsequent shots.</summary>
    private static IEnumerable<Position> HealingBranches(Position parent, HashSet<long> keys,
        AiBudgetState budget, int depth, TacticalRules rules, IReadOnlySet<int> targets)
    {
        var board = parent.Board;
        var ledger = budget.Copy();
        foreach (var command in parent.Orders ?? [])
            if (command.Card is { } paid)
            {
                ledger.MoneySpent[(int)paid.Category] += paid.Money;
                ledger.IndustrySpent[(int)paid.Category] += paid.Industry;
            }
        int considered = 0;
        var recoveryCards = (board.RecoveryOptions ?? []).Where(o => o.ReadyIn == 0).Select(o => o.Card);
        foreach (var card in board.Cards.Concat(recoveryCards).Where(c => c.HealingProfile is { Amount: > 0 })
            .DistinctBy(c => (c.Id, c.Area, c.UnitKey)).OrderBy(c => c.Area).ThenBy(c => c.Id))
        {
            if (!rules.TryWork()) yield break;
            var area = rules.ReadArea(card.Area);
            if (area.Owner != board.Country || area.Busy || !ledger.Allows(card, board, true)
                || !card.Repeatable && (parent.Orders ?? []).Any(c => c.Card?.Id == card.Id)) continue;
            var patients = area.Units.Where(u => keys.Contains(u.Key) && u.Hp > 0 && u.Hp < u.MaxHp
                && u.Active && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement)
                && (card.HealingProfile.All || u.Key == card.UnitKey)).ToArray();
            if (patients.Length == 0) continue;
            bool canFight = false;
            foreach (var patient in patients)
            {
                if (TacticalTransportPlanner.PassengerAtSea(area, patient)
                    && !TacticalTransportPlanner.CanFightLanding(rules, area, patient)) continue;
                if (rules.Targets(area.Id, patient).Any(id => (targets == null || targets.Contains(id))
                    && rules.Hostile(rules.ReadArea(id)) && rules.ReadArea(id).Units.Length > 0)) canFight = true;
                if (rules.Exhausted) yield break;
            }
            if (!canFight) continue;
            if (++considered > board.Policy.HealingGatherCandidates) yield break;
            var command = new TacticalCommand(AiAction.Card, area.Id, area.Id, card.UnitKey, Card: card);
            var proposal = new TacticalProposal(AiAction.Card, area.Id, area.Id, card.Slot, card.UnitKey, 0,
                "restore fighting strength inside a combat sequence", card, Sequence: new([command]));
            var after = TacticalProposalProjection.Apply(board, proposal, rules);
            if (after == null) continue;
            double restored = area.Units.Sum(u => (card.HealingProfile.All || u.Key == card.UnitKey)
                ? (card.HealingProfile.Apply(u).Hp - u.Hp) * u.Value / Math.Max(1, u.MaxHp) : 0);
            double cost = (card.Money + card.Industry * 2d) * board.Policy.CostWeight * ledger.Pressure(card, board.Policy);
            yield return parent with
            {
                Board = after,
                First = parent.First ?? proposal,
                Orders = (parent.Orders ?? []).Append(command).ToArray(),
                Utility = parent.Utility + Math.Pow(.8, depth) * (restored * .2 - cost),
                HealingOpening = true
            };
        }
    }
}
