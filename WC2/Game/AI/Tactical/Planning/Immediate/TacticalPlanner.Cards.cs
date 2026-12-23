namespace WC2.AI;

internal static partial class TacticalPlanner
{
    /// <summary>Only references shared facts/services from this planning pass;
    /// construction/recruitment ordering and work budgets remain unchanged.</summary>
    private sealed record TacticalCardPlanningContext(TacticalSnapshot Snapshot, AiBudgetState Budget,
        double[] Pressure, HashSet<int> Anchors, Dictionary<int, double> ValuableThreat, int[] Zone,
        TacticalRules Rules, TacticalExpeditionPlanner Expeditions, TacticalOverseasSupport Overseas,
        Dictionary<TacticalCard, double> RearConstruction, TacticalProcurement Procurement,
        TacticalAirbornePlanner Airborne, CancellationToken Token,
        TacticalProposal[] SameTurnWithdrawals = null,
        TacticalProposal[] SameTurnHealing = null);

    /// <summary>Compose card/deployment candidates. Rules and budget constraints
    /// establish feasibility; shared preferences supply the comparative value.</summary>
    private static IEnumerable<TacticalProposal> CardPlans(TacticalCardPlanningContext context)
    {
        var (s, budget, pressure, anchors, valuableThreat, zone, rules, expeditions, overseas,
            rearConstruction, procurement, airborne, token, _, _) = context;
        var sameTurnWithdrawals = context.SameTurnWithdrawals ?? [];
        var sameTurnHealing = context.SameTurnHealing ?? [];
        var unitPower = s.Areas.SelectMany(a => a.Units).ToDictionary(u => u.Key,
            TacticalUnitStrength.EvaluatePower);
        var withdrawnPowerByPlan = sameTurnWithdrawals
            .Where(p => p.UnitKey > 0 && unitPower.ContainsKey(p.UnitKey))
            .GroupBy(p => s.Operational?.ForArea(p.Source)?.PlanKey ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(p => unitPower[p.UnitKey]), StringComparer.Ordinal);
        var withdrawnKeys = sameTurnWithdrawals.Select(p => p.UnitKey).ToHashSet();
        var healedPowerByPlan = sameTurnHealing
            .SelectMany(p => TacticalCoverGuard.Commands(p)
                .Where(c => c.Card?.HealingProfile is { Amount: > 0 })
                .Select(c => c.Card))
            .Where(c => c.Area >= 0 && c.Area < s.Areas.Length)
            .GroupBy(c => s.Operational?.ForArea(c.Area)?.PlanKey ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(card =>
            {
                var profile = card.HealingProfile;
                return s.Areas[card.Area].Units.Sum(unit =>
                {
                    if (!profile.All && unit.Key != card.UnitKey)
                        return 0d;
                    return TacticalUnitStrength.EvaluatePower(profile.Apply(unit))
                        - TacticalUnitStrength.EvaluatePower(unit);
                });
            }), StringComparer.Ordinal);
        var fortifications = new TacticalFortificationAssessment(s, token);
        foreach (var card in s.Cards)
        {
            token.ThrowIfCancellationRequested();
            var area = s.Areas[card.Area];
            double localHp = area.Units.Sum(u => u.Hp);
            bool contact = TacticalFrontline.Contact(s, area);
            double nearbyThreat = valuableThreat.GetValueOrDefault(area.Id);
            bool needsGuard = nearbyThreat > 0 && (area.Units.Length < 2
                || nearbyThreat > area.Units.Sum(TacticalUnitStrength.EvaluatePower));
            if (s.AdaptivePlanning)
            {
                var defence = s.Operational?.ForArea(area.Id);
                nearbyThreat = defence?.Goal == StrategicGoal.Protect ? defence.Threat : 0;
                needsGuard = nearbyThreat > 0 && (area.StrategicValue >= s.Policy.GarrisonValueThreshold
                    || defence.Anchor == area.Id) && (area.Units.Length < 2
                    || nearbyThreat > area.Units.Sum(TacticalUnitStrength.EvaluatePower));
            }
            var operation = s.AdaptivePlanning ? s.Operational?.ForArea(area.Id) : null;
            double withdrawnPower = operation == null ? 0
                : withdrawnPowerByPlan.GetValueOrDefault(operation.PlanKey);
            double restoredPower = operation == null ? 0
                : healedPowerByPlan.GetValueOrDefault(operation.PlanKey);
            bool understrengthOperation = operation is { Maritime: false,
                Goal: StrategicGoal.Capture or StrategicGoal.ExpandAdvantage }
                && (operation.NeedsSiegeReinforcement
                    || operation.EnemyPower > Math.Max(1, operation.OwnPower - withdrawnPower + restoredPower)
                        * s.Policy.ReinforceResistanceRatio);
            bool sameClusterWithdrawal = s.Organization?.State.Clusters.Any(c =>
                c.Areas?.Contains(area.Id) == true && c.Units.Any(withdrawnKeys.Contains)) == true;
            bool immediateExpansion = operation?.Goal == StrategicGoal.ExpandAdvantage;
            bool activeOperation = operation is { Approach: not (StrategicApproach.Hold or StrategicApproach.Withdraw) };
            bool immediateDefense = operation is { Goal: StrategicGoal.Protect, Threat: > 0 };
            bool immediateAttackReplacement = understrengthOperation || sameClusterWithdrawal;
            bool emergency = needsGuard || contact || pressure[area.Id] > localHp * .5
                || immediateAttackReplacement || immediateExpansion || activeOperation || immediateDefense
                // Adaptive budget arbitration decides between immediate
                // purchases and explicit Save requests. Do not apply the
                // ordinary reserve floor to an immediate card candidate.
                || s.CompetingBudgets;
            if (!budget.Allows(card, s, emergency)) continue;
            // A standing garrison has no standing procurement quota. It either
            // reacts to a real local threat/deficit or submits zero demand.
            if (card.Deployment != null)
            {
                if (s.PostAttackPlanning)
                {
                    if (expeditions.Deployment(card, budget) is { } deployment) yield return deployment;
                    continue;
                }
                double landingValue = airborne.Value(card)
                    - (card.Money + card.Industry * 2) * s.Policy.CostWeight * budget.Pressure(card, s.Policy);
                if (landingValue > 0) yield return new(AiAction.Card, area.Id, area.Id, card.Slot,
                    card.UnitKey, landingValue, "remote deployment for access / encirclement / isolated defence", card);
                continue;
            }
            double danger = pressure[area.Id];
            bool clusterProduction = s.Organization?.State.Clusters.Any(c => c.Task.Length > 0
                && c.Role is AiForceRole.Attack or AiForceRole.Defense
                && c.Areas?.Contains(area.Id) == true
                && c.PlanKeys?.Any(key => s.CampaignState?.Plans.Any(p => p.PlanKey == key
                    && p.Activity == AiPlanActivity.Active) == true) == true) == true;
            bool planProduction = operation is { Maritime: false,
                Goal: StrategicGoal.Capture or StrategicGoal.ExpandAdvantage };
            planProduction |= clusterProduction;
            if (card.Category == AiSpend.Construction && !contact && danger == 0 && !needsGuard && !planProduction)
            {
                if (s.PostAttackPlanning) continue;
                if (rearConstruction.TryGetValue(card, out double incomeScore))
                    yield return new(AiAction.Card, area.Id, area.Id, card.Slot, card.UnitKey,
                        incomeScore, $"rear construction: {TacticalEconomy.Scarcity(s)}", card);
                continue;
            }
            double score = card.Category switch
            {
                AiSpend.Reinforcement => TacticalPreferences.GuardRecruitValue(procurement.RecruitValue(card),
                    (anchors.Contains(area.Id) || area.StrategicValue >= s.Policy.GarrisonValueThreshold) && area.Units.Length == 0,
                    needsGuard || understrengthOperation, nearbyThreat),
                // Industry on an exposed owned cell can unlock local recruitment;
                // after it executes, a fresh snapshot discovers newly legal drafts.
                AiSpend.Construction => TacticalPreferences.ConstructionValue(danger, card.Construction == INDUSTRY, localHp, contact, card.EconomicGain),
                AiSpend.Fortification => fortifications.Score(area, card, danger),
                AiSpend.Enhancement => procurement.EnhancementValue(card),
                AiSpend.Strike => TacticalStrikePlanner.Score(card, area, rules),
                _ => 0
            };
            TacticalSequence sequence = null;
            if (card.Category == AiSpend.Strike) score += overseas.StrikeBonus(card, score);
            if (card.Category == AiSpend.Enhancement && card.Buff == (int)CARRIER) continue;
            if ((contact || danger > 0 || needsGuard || planProduction) && card.Category == AiSpend.Construction)
            {
                // Frontline industry is a means to an immediately affordable draft,
                // never a stand-alone economic reward in place of defending the tile.
                if (s.Policy.ReinforcementShare <= 0) continue;
                var choices = card.RecruitmentOptions?.Choices
                    ?? (card.Followup == null ? Array.Empty<TacticalRecruitCost>() : [card.Followup]);
                var drafts = choices.Where(after => budget.Allows(card with { Money = card.Money + after.Money,
                        Industry = card.Industry + after.Industry }, s, true))
                    .Select(after => new TacticalCard(after.CardId, area.Id, 0, -1, AiSpend.Reinforcement,
                        after.Money, after.Industry, after.ArmyId, after.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION,
                        Recruit: after.Recruit))
                    .Select(d => (Card: d, Value: procurement.RecruitValue(d)
                        - (d.Money + d.Industry * 2) * s.Policy.CostWeight * budget.Pressure(d, s.Policy)))
                    .OrderByDescending(d => d.Value).ThenBy(d => d.Card.Id).ToArray();
                if (drafts.Length == 0) continue;
                var draft = drafts[0].Card;
                double pairValue = drafts[0].Value - (card.Money + card.Industry * 2)
                    * s.Policy.CostWeight * budget.Pressure(card, s.Policy);
                double existingValue = s.Cards.Where(c => c.Area == area.Id && c.Category == AiSpend.Reinforcement
                        && c.Deployment == null && budget.Allows(c, s, true))
                    .Select(c => procurement.RecruitValue(c) - (c.Money + c.Industry * 2)
                        * s.Policy.CostWeight * budget.Pressure(c, s.Policy)).DefaultIfEmpty(double.NegativeInfinity).Max();
                if (existingValue >= pairValue) continue;
                score = drafts[0].Value;
                sequence = new([new(AiAction.Card, area.Id, area.Id, -1, Card: card),
                    new(AiAction.Card, area.Id, area.Id, -1, Card: draft)]);
            }
            if (card.Category == AiSpend.Construction) score += TacticalEconomy.FrontlineBonus(s, card);
            score -= (card.Money + card.Industry * 2) * s.Policy.CostWeight * budget.Pressure(card, s.Policy);
            if (score > 0)
            {
                string reason = immediateAttackReplacement
                    ? $"attack plan supplementary force after same-turn wounded withdrawal: zone {zone[area.Id]}: {card.Category}"
                    : $"zone {zone[area.Id]}: {card.Category}";
                yield return new(AiAction.Card, area.Id, area.Id, card.Slot,
                    card.UnitKey, score, reason, card, Sequence: sequence);
            }
        }
    }
}
