namespace WC2.AI;

internal static partial class TacticalPlanner
{
    /// <summary>Only references shared facts/services from this planning pass;
    /// construction/recruitment ordering and work budgets remain unchanged.</summary>
    private sealed record TacticalCardPlanningContext(TacticalSnapshot Snapshot, AiBudgetState Budget,
        double[] Pressure, HashSet<int> Anchors, Dictionary<int, double> ValuableThreat, int[] Zone,
        TacticalRules Rules, TacticalExpeditionPlanner Expeditions, TacticalOverseasSupport Overseas,
        Dictionary<TacticalCard, double> RearConstruction, TacticalProcurement Procurement,
        TacticalAirbornePlanner Airborne, CancellationToken Token);

    /// <summary>Compose card/deployment candidates. Rules and budget constraints
    /// establish feasibility; shared preferences supply the comparative value.</summary>
    private static IEnumerable<TacticalProposal> CardPlans(TacticalCardPlanningContext context)
    {
        var (s, budget, pressure, anchors, valuableThreat, zone, rules, expeditions, overseas,
            rearConstruction, procurement, airborne, token) = context;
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
            bool emergency = needsGuard || contact || pressure[area.Id] > localHp * .5;
            if (!budget.Allows(card, s, emergency)) continue;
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
            if (card.Category == AiSpend.Construction && !contact && danger == 0)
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
                    needsGuard, nearbyThreat),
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
            if ((contact || danger > 0) && card.Category == AiSpend.Construction)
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
            if (score > 0) yield return new(AiAction.Card, area.Id, area.Id, card.Slot,
                card.UnitKey, score, $"zone {zone[area.Id]}: {card.Category}", card, Sequence: sequence);
        }
    }
}
