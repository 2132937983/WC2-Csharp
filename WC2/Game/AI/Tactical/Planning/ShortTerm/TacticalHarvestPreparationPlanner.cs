namespace WC2.AI;

/// <summary>Turn missing-harvester demand into a legal vacancy/upgrade/recruit
/// sequence. A slot is freed only together with an affordable replacement.</summary>
internal static class TacticalHarvestPreparationPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, double[] pressure,
        AiBudgetState budget, CancellationToken token)
    {
        if (!board.PersistentPlanning) yield break;
        var rules = new TacticalRules(board, token, board.Policy.PlanningNodes / 4);
        var procurement = new TacticalProcurement(board, pressure, token);
        foreach (var preparation in board.HarvestPreparations ?? [])
        {
            if (!rules.TryWork()) yield break;
            var site = board.Areas[preparation.Area];
            if (!site.Enabled || site.Busy || site.Owner != board.Country || site.Sea
                || procurement.Mission(site).Harvest <= 0) continue;
            var prefix = new List<TacticalCommand>();
            var areas = (TacticalArea[])board.Areas.Clone();
            double relocationLoss = 0;
            if (preparation.VacateUnitKey >= 0)
            {
                var mover = site.Units.FirstOrDefault(u => u.Key == preparation.VacateUnitKey);
                if (mover == null || !mover.Active || mover.Movement <= 0
                    || (board.GarrisonReserved ?? []).Contains(mover.Key)) continue;
                (int Id, int First, double Risk)? best = null;
                foreach (var route in rules.Reachable(site, mover).Where(p => p.Key != site.Id))
                {
                    var destination = rules.ReadArea(route.Key);
                    if (destination.Sea || destination.Owner != board.Country) continue;
                    var risk = TacticalOccupation.Assess(rules, site, destination, mover with { Movement = route.Value.Remaining });
                    if (!risk.Complete || risk.Damage >= mover.Hp * board.Policy.AdvanceLossTolerance) continue;
                    if (best == null || risk.Damage < best.Value.Risk)
                        best = (destination.Id, route.Value.First, risk.Damage);
                }
                if (rules.Exhausted || best is not { } chosen) continue;
                prefix.Add(new(AiAction.Move, site.Id, chosen.First, mover.Key, chosen.Id));
                areas[site.Id] = site with { Units = site.Units.Where(u => u.Key != mover.Key).ToArray() };
                areas[chosen.Id] = areas[chosen.Id] with { Units = areas[chosen.Id].Units.Append(mover).ToArray() };
                relocationLoss = chosen.Risk;
            }
            foreach (var option in board.AdaptivePlanning
                ? TacticalProductionOptions.MinimalRecruitChains(preparation.Options) : preparation.Options.Options)
            foreach (var recruit in option.Recruits.Choices.Where(c => c.Recruit != null
                && c.Recruit.Definition.combat.movementRestoreAfterKill > 0))
            {
                if (!rules.TryWork()) yield break;
                if (prefix.Count == 0 && option.Builds.Count == 0) continue;
                var draft = new TacticalCard(recruit.CardId, site.Id, 0, -1, AiSpend.Reinforcement,
                    recruit.Money, recruit.Industry, recruit.ArmyId, recruit.Power, -1, 0,
                    NO_CONSTRUCTION, NO_INSTALLATION, Recruit: recruit.Recruit);
                if (!procurement.CanFillHarvestRole(site, draft.Recruit)) continue;
                var purchases = option.Builds.Append(draft).ToArray();
                var remaining = board with { Areas = areas };
                bool affordable = true;
                foreach (var purchase in purchases)
                {
                    if (!budget.Allows(purchase, remaining, pressure[site.Id] > 0)) { affordable = false; break; }
                    remaining = remaining with { Money = remaining.Money - purchase.Money,
                        Industry = remaining.Industry - purchase.Industry };
                }
                if (!affordable) continue;
                double value = TacticalPreferences.HarvestPreparationValue(procurement.RecruitValue(draft), relocationLoss,
                    purchases.Sum(c => (c.Money + c.Industry * 2) * board.Policy.CostWeight * budget.Pressure(c, board.Policy)));
                if (value <= 0) continue;
                var orders = prefix.Concat(purchases.Select(c => new TacticalCommand(AiAction.Card, site.Id, site.Id, -1, Card: c))).ToArray();
                var first = orders[0];
                var actor = site.Units.FirstOrDefault(u => u.Key == first.UnitKey);
                yield return new(first.Action, site.Id, first.Target, actor?.Slot ?? 0, first.UnitKey, value,
                    "free a factory slot / upgrade production for a needed harvester", first.Card,
                    Destination: first.Destination, Sequence: new(orders));
            }
        }
    }
}
