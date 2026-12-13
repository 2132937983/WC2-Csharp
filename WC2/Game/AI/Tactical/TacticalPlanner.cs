using System.Collections.Concurrent;
using System.Diagnostics;

namespace WC2.AI;

/// <summary>Background planner. Zones can be evaluated concurrently because all inputs
/// are detached copies and each worker owns its proposal list. Final ties are stable.</summary>
internal static class TacticalPlanner
{
    internal static TacticalPlan Plan(TacticalSnapshot s, AiBudgetState budget, CancellationToken token,
        TacticalPlanningCache cache = null)
    {
        token.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        s = s with { Maritime = TacticalMaritimeCampaign.Assess(s, token) };
        var rules = new TacticalRules(s, token, s.Policy.PlanningNodes / 3);
        var pressure = new double[s.Areas.Length];
        var threats = new Dictionary<(int Area, int Unit), TacticalThreatProjection>();
        int reusedThreats = 0;
        var enemyDistance = Enumerable.Repeat(int.MaxValue / 2, s.Areas.Length).ToArray();
        var wave = new Queue<int>();
        foreach (var a in s.Areas.Where(a => a.Enabled && rules.Hostile(a)))
        {
            enemyDistance[a.Id] = 0; wave.Enqueue(a.Id);
            foreach (var enemy in a.Units)
            {
                if (rules.Exhausted) break;
                if (cache != null && cache.TryThreat(a.Id, enemy.Key, out var savedThreat)
                    && savedThreat.Matches(s) && rules.ChargeCachedWork(savedThreat.Work))
                {
                    foreach (int target in savedThreat.Targets) pressure[target] += savedThreat.Power;
                    threats[(a.Id, enemy.Key)] = savedThreat;
                    reusedThreats++;
                    continue;
                }
                var threatReads = new TacticalReadSet();
                threatReads.Area(a.Id);
                var threatRules = new TacticalRules(s, token, reads: threatReads, parentWork: rules.TryWork);
                // Bounded one-turn threat projection, including move-then-attack.
                var origins = threatRules.Reachable(a, enemy, nextTurn: true);
                var threatened = new HashSet<int>();
                foreach (var origin in origins.Where(p => p.Value.Remaining > 0
                    && (!s.PostAttackPlanning || ActionMovementRules.CanAttack(enemy.Definition.combat.attack, p.Value.Remaining))))
                    foreach (int target in threatRules.Targets(origin.Key, enemy)) threatened.Add(target);
                double power = TacticalRules.Dice(enemy.Hp, enemy.MaxHp)
                    * ((enemy.Definition.minAttack + enemy.Definition.maxAttack) * .5 + enemy.AttackBonus);
                foreach (int target in threatened) pressure[target] += Math.Max(1, power);
                if (!threatRules.Exhausted && !rules.Exhausted)
                    threats[(a.Id, enemy.Key)] = new(s, threatReads, threatRules.WorkUsed,
                        threatened.ToArray(), Math.Max(1, power));
            }
            token.ThrowIfCancellationRequested();
        }
        while (wave.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in s.Areas[id].Neighbors)
                if (s.Areas[next].Enabled && enemyDistance[next] > enemyDistance[id] + 1)
                {
                    enemyDistance[next] = enemyDistance[id] + 1; wave.Enqueue(next);
                }
        }

        // Frontline chunks seed a multi-source partition of owned territory. Harvest
        // units do not own strategic borders, so adjacent tanks can cooperate freely.
        var zone = Enumerable.Repeat(-1, s.Areas.Length).ToArray();
        var front = s.Areas.Where(a => a.Owner == s.Country && a.Enabled
            && a.Neighbors.Any(n => rules.Hostile(s.Areas[n]))).Select(a => a.Id).ToHashSet();
        int zoneCount = 0;
        foreach (int seed in front.Order())
        {
            if (zone[seed] >= 0) continue;
            var pending = new Queue<int>(); pending.Enqueue(seed);
            int size = 0;
            while (pending.TryDequeue(out int id) && size < s.Policy.ZoneSize)
            {
                if (zone[id] >= 0) continue;
                zone[id] = zoneCount; size++;
                foreach (int next in s.Areas[id].Neighbors)
                    if (front.Contains(next) && zone[next] < 0) pending.Enqueue(next);
            }
            zoneCount++;
        }
        wave = new Queue<int>(front.Order());
        while (wave.TryDequeue(out int id))
        {
            foreach (int next in s.Areas[id].Neighbors)
                if (s.Areas[next].Enabled && s.Areas[next].Owner == s.Country && zone[next] < 0)
                { zone[next] = zone[id]; wave.Enqueue(next); }
            token.ThrowIfCancellationRequested();
        }
        // Disconnected quiet landmasses must not share one anonymous rear zone;
        // each needs its own reserve and high-value defensive anchor.
        foreach (var seed in s.Areas.Where(a => a.Enabled && a.Owner == s.Country))
        {
            if (zone[seed.Id] >= 0) continue;
            wave.Enqueue(seed.Id);
            zone[seed.Id] = zoneCount;
            while (wave.TryDequeue(out int id))
                foreach (int next in s.Areas[id].Neighbors)
                    if (s.Areas[next].Enabled && s.Areas[next].Owner == s.Country && zone[next] < 0
                        && s.Areas[next].Sea == seed.Sea)
                    { zone[next] = zoneCount; wave.Enqueue(next); }
            zoneCount++;
        }
        var owned = s.Areas.Where(a => a.Enabled && a.Owner == s.Country).GroupBy(a => zone[a.Id]).ToArray();
        var reinforcement = TacticalReinforcement.Build(s, pressure, token);
        s = s with { GarrisonReserved = TacticalGarrison.RegionalReserves(s, token), Objectives = new(s) };
        var reservedUnits = s.GarrisonReserved.ToHashSet();
        var garrisons = owned.ToDictionary(g => g.Key, g => new TacticalGarrison(g, threshold: s.Policy.GarrisonValueThreshold));
        var anchors = garrisons.Values.Where(g => g.Anchor >= 0).Select(g => g.Anchor).ToHashSet();
        var valuableThreat = s.Areas.Where(a => a.Enabled && a.Owner == s.Country
            && a.StrategicValue >= s.Policy.GarrisonValueThreshold)
            .ToDictionary(a => a.Id, a => TacticalGarrison.NearbyThreat(s, a));
        var proposals = new ConcurrentBag<TacticalProposal>();
        var sectors = new ConcurrentDictionary<string, TacticalSectorPlan>();
        string defeatState = TacticalSectorPlan.DefeatState(s);
        int reused = 0;
        Parallel.ForEach(owned, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Min(s.Policy.Workers, Math.Max(1, Environment.ProcessorCount - 1))
        }, group =>
        {
            int[] members = group.Select(a => a.Id).Order().ToArray();
            string key = string.Join(",", members);
            if (cache != null && cache.TryGet(key, out var saved)
                && saved.Matches(s, members, owned.Length, pressure, enemyDistance, reinforcement, defeatState, budget))
            {
                foreach (var proposal in saved.Proposals) proposals.Add(proposal);
                sectors[key] = saved;
                Interlocked.Increment(ref reused);
                return;
            }
            var localProposals = new List<TacticalProposal>();
            var reads = new TacticalReadSet();
            foreach (int id in members) reads.Area(id);
            var localRules = new TacticalRules(s, token,
                Math.Max(1, s.Policy.PlanningNodes * 2 / 3 / Math.Max(1, owned.Length)), reads: reads);
            var advance = new TacticalFrontlineAdvance(localRules);
            var retreatRules = new TacticalRules(s, token,
                Math.Max(128, s.Policy.PlanningNodes / Math.Max(1, owned.Length) / 4), reads: reads);
            foreach (var proposal in TacticalRetreatFirePlanner.Plan(retreatRules, members)) localProposals.Add(proposal);
            // Establish a complete ring before evaluating expensive assault
            // alternatives; ring planning uses the same bounded sector quota.
            foreach (var proposal in TacticalEncirclementPlanner.Plan(localRules,
                group.Select(a => a.Id).ToArray(), pressure)) localProposals.Add(proposal);
            foreach (var proposal in TacticalCoastalEncirclement.Plan(localRules, group, pressure, budget, reservedUnits))
                localProposals.Add(proposal);
            // Coastal missions also precede generic route/range enumeration.
            foreach (var proposal in TacticalTransportPlanner.Plan(localRules, group, pressure, budget, reservedUnits))
                localProposals.Add(proposal);
            foreach (var area in group)
            {
                token.ThrowIfCancellationRequested();
                reads.Area(area.Id);
                if (area.Busy) continue;
                foreach (var unit in area.Units.Where(u => u.Active && u.Movement > 0))
                    foreach (var proposal in UnitPlans(localRules, area, unit, pressure, enemyDistance, reinforcement,
                        reservedUnits.Contains(unit.Key), advance)) localProposals.Add(proposal);
            }
            foreach (var proposal in TacticalCombatPlanner.Plan(s, group.Select(a => a.Id).ToArray(),
                         pressure, budget, Math.Max(1, s.Policy.CombatPlanningNodes / Math.Max(1, owned.Length)), token, reads))
                localProposals.Add(proposal);
            foreach (var proposal in TacticalSiegeRelief.Plan(localRules, group.Select(a => a.Id).ToArray()))
                localProposals.Add(proposal);
            // Extra coordinated-occupation work has its own bounded allowance;
            // it cannot consume the existing direct-fire/movement search quota.
            var formationRules = new TacticalRules(s, token,
                Math.Max(128, s.Policy.PlanningNodes / Math.Max(1, owned.Length) / 4), reads: reads);
            foreach (var proposal in TacticalFormationAdvance.Plan(formationRules, members)) localProposals.Add(proposal);
            var rotationRules = new TacticalRules(s, token,
                Math.Max(128, s.Policy.PlanningNodes / Math.Max(1, owned.Length) / 4), reads: reads);
            foreach (var proposal in TacticalFrontlineRotation.Plan(rotationRules, members)) localProposals.Add(proposal);
            foreach (var area in group)
                if (TacticalPositioning.Guard(localRules, area, localProposals) is { } guard) localProposals.Add(guard);
            foreach (var proposal in localProposals) proposals.Add(proposal);
            sectors[key] = new(s, members, owned.Length, pressure, enemyDistance, reinforcement,
                defeatState, budget, localProposals.ToArray(), reads);
        });

        var expeditions = new TacticalExpeditionPlanner(s, pressure, token);
        foreach (var proposal in expeditions.Plan(budget)) proposals.Add(proposal);
        var screeningRules = new TacticalRules(s, token, Math.Max(128, s.Policy.PlanningNodes / 4));
        foreach (var proposal in TacticalLandingScreenPlanner.Plan(screeningRules, pressure, budget)) proposals.Add(proposal);
        var maritimeRules = new TacticalRules(s, token, Math.Max(128, s.Policy.PlanningNodes / 2));
        var offensive = TacticalMaritimeOffensive.Plan(maritimeRules, pressure, budget);
        if (offensive != null) proposals.Add(offensive);
        var overseas = new TacticalOverseasSupport(s, token);
        var rearConstruction = TacticalEconomy.RearScores(s, budget, pressure);
        if (TacticalEconomy.Batch(s, budget, rearConstruction, offensive) is { } economicBatch) proposals.Add(economicBatch);
        var procurement = new TacticalProcurement(s, pressure, token);
        var airborne = new TacticalAirbornePlanner(s, pressure, token);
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
                    if (expeditions.Deployment(card, budget) is { } deployment) proposals.Add(deployment);
                    continue;
                }
                double landingValue = airborne.Value(card)
                    - (card.Money + card.Industry * 2) * s.Policy.CostWeight * budget.Pressure(card, s.Policy);
                if (landingValue > 0) proposals.Add(new(AiAction.Card, area.Id, area.Id, card.Slot,
                    card.UnitKey, landingValue, "remote deployment for access / encirclement / isolated defence", card));
                continue;
            }
            double danger = pressure[area.Id];
            if (card.Category == AiSpend.Construction && !contact && danger == 0)
            {
                if (s.PostAttackPlanning) continue;
                if (rearConstruction.TryGetValue(card, out double incomeScore))
                    proposals.Add(new(AiAction.Card, area.Id, area.Id, card.Slot, card.UnitKey,
                        incomeScore, $"rear construction: {TacticalEconomy.Scarcity(s)}", card));
                continue;
            }
            double score = card.Category switch
            {
                AiSpend.Reinforcement => procurement.RecruitValue(card)
                    + ((anchors.Contains(area.Id) || area.StrategicValue >= s.Policy.GarrisonValueThreshold)
                        && area.Units.Length == 0 ? 90 : 0)
                    + (needsGuard ? 100 + Math.Min(100, nearbyThreat) : 0),
                // Industry on an exposed owned cell can unlock local recruitment;
                // after it executes, a fresh snapshot discovers newly legal drafts.
                AiSpend.Construction => (danger > 0 && card.Construction == INDUSTRY ? 60 : 30)
                    + Math.Min(40, danger) - localHp * .02
                    + (!contact && danger == 0 ? Math.Min(120, card.EconomicGain * 8) : 0),
                AiSpend.Fortification => TacticalFortification.Score(s, area, card, danger),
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
            if (score > 0) proposals.Add(new(AiAction.Card, area.Id, area.Id, card.Slot,
                card.UnitKey, score, $"zone {zone[area.Id]}: {card.Category}", card, Sequence: sequence));
        }
        return new(TacticalLandingScreenPlanner.FilterGroups(TacticalRetreatFirePlanner.Filter(proposals, s), s)
            .OrderByDescending(p => p.MaritimePriority)
            .ThenByDescending(p => p.EncirclementTarget >= 0)
            .ThenByDescending(p => p.Score).ThenBy(p => p.Source).ThenBy(p => p.Target)
            .ThenBy(p => p.Slot).ThenBy(p => p.Action).ThenBy(p => p.Card?.Id ?? -1)
            .ThenBy(p => p.Reason, StringComparer.Ordinal).Take(256).ToArray(),
            owned.Length, s.Areas.Length, timer.Elapsed.TotalMilliseconds, new(sectors.ToDictionary(), threats), reused, reusedThreats);
    }

    private static IEnumerable<TacticalProposal> UnitPlans(TacticalRules rules, TacticalArea source,
        TacticalUnit unit, double[] pressure, int[] enemyDistance, double[] reinforcement, bool reserved,
        TacticalFrontlineAdvance advance)
    {
        var s = rules.Snapshot;
        if (TacticalTransportPlanner.PassengerAtSea(source, unit)
            && !TacticalTransportPlanner.CanFightLanding(rules, source, unit))
        {
            yield return new(AiAction.Hold, source.Id, source.Id, unit.Slot, unit.Key, 1,
                "await a legal hostile landing route");
            yield break;
        }
        double recovery = Math.Min(unit.MaxHp - unit.Hp, source.Recovery) * s.Policy.RecoveryWeight;
        var enemies = TacticalPositioning.ContactEnemies(rules, source);
        bool favorableFire = false;
        var sourceTargets = rules.Targets(source.Id, unit).ToHashSet();
        yield return new(AiAction.Hold, source.Id, source.Id, unit.Slot, unit.Key, 1 + recovery, "preserve recovery / guard");
        // Evaluate fire before route searches can exhaust the sector's quota.
        // A useful shot reserves this unit for combat rather than empty land or
        // a different sector. Other idle units remain free to expand.
        foreach (var proposal in FirePlans(source, unit.Movement, source.Id)) yield return proposal;
        bool safeReserve = enemies.Length == 0 && pressure[source.Id] == 0
            && TacticalExpansion.QuietNeighborhood(rules, source);
        var reachable = rules.Reachable(source, unit);
        foreach (var (origin, path) in reachable)
        {
            if (origin == source.Id) continue;
            var position = rules.ReadArea(origin);
            // A transport-capable land unit must not bypass coastal-mission
            // planning through ordinary sea occupation or reinforcement scores.
            if (!source.Sea && position.Sea && !unit.Definition.IsNavy()) continue;
            double encirclement = TacticalEncirclement.MoveValue(s, source, position, unit, rules.Reads);
            bool capture = position.Owner != s.Country;
            if (capture && TacticalCaptureRaid.Plan(rules, source, position, unit, path.Remaining, path.First,
                Math.Max(0, pressure[origin] - pressure[source.Id])) is { } raid) yield return raid;
            bool openFront = false;
            bool opensFire = false;
            OccupationRisk risk = default;
            if (capture)
            {
                // Open a firing lane even while already in contact. This is
                // separate from an idle support move or a remote cheap target.
                openFront = rules.Targets(origin, unit).Any(id =>
                {
                    var enemy = rules.ReadArea(id);
                    return rules.Hostile(enemy) && enemy.Units.Length > 0
                        && !sourceTargets.Contains(id);
                });
                opensFire = openFront;
                if (openFront) risk = TacticalOccupation.Assess(rules, source, position, unit);
                openFront &= risk.Complete && risk.Damage < unit.Hp * .7
                    && risk.Power < TacticalUnitStrength.Evaluate(unit).Power * 1.5;
            }
            // Ordinary reinforcement belongs to unengaged reserves. Occupation
            // during contact must serve the local battle (closing the ring);
            // leaving another guard is not a reason to abandon a useful attacker.
            bool localDuty = enemies.Length == 0 || encirclement > 0 || capture && openFront;
            bool garrisonMove = !capture && position.Units.Length == 0
                && position.StrategicValue >= s.Policy.GarrisonValueThreshold
                && !(source.StrategicValue >= s.Policy.GarrisonValueThreshold && source.Units.Length == 1);
            bool localSupport = !capture && enemies.Length == 0
                && position.Owner == s.Country && reinforcement[origin] > reinforcement[source.Id]
                && TacticalPositioning.ContactEnemies(rules, position).Length > 0
                && !(source.StrategicValue >= s.Policy.GarrisonValueThreshold && source.Units.Length == 1);
            double advanceValue = favorableFire || enemies.Length > 0 ? 0 : advance.Value(source, position, unit);
            bool tacticalRelease = (encirclement >= 20 || capture && openFront || advanceValue > 0)
                && !(source.StrategicValue >= s.Policy.GarrisonValueThreshold && source.Units.Length == 1);
            if ((!reserved || garrisonMove || tacticalRelease || localSupport) && (!favorableFire || encirclement >= 20)
                && localDuty && (capture || encirclement >= 20 || localSupport || advanceValue > 0
                || safeReserve && s.SupportMoved?.Contains(unit.Key) != true))
            {
                double captureValue = capture ? 35 + position.City * 10 + position.Industry * 8 : 0;
                if (capture && rules.WouldEliminate(position, true)) captureValue += s.Policy.ExtinctionBonus;
                double danger = Math.Max(0, pressure[origin] - position.Units.Sum(u => u.Hp) * .3);
                bool quietCapture = TacticalExpansion.QuietCapture(rules, position);
                double score = captureValue + (enemyDistance[source.Id] - enemyDistance[origin]) * 10
                    // Threat is a cost, not an unbounded reward for fleeing it.
                    + Math.Min(10, Math.Max(0, pressure[source.Id] - danger) * .1)
                    // Reinforcement demand is defined only on owned territory.
                    // Its zero outside our borders must not penalize occupation.
                    + (position.Owner == s.Country
                        ? TacticalReinforcement.Gain(source, position, unit, reinforcement, pressure) : 0)
                    + (quietCapture ? 30 : 0)
                    + (openFront ? 45 - risk.Damage * .2 : 0)
                    + (garrisonMove ? 100 : 0)
                    + (localSupport ? 25 + Math.Min(55, TacticalUnitStrength.Evaluate(unit).Power * .6) : 0)
                    + advanceValue
                    - TacticalPositioning.ContactRisk(rules, position, unit)
                    + encirclement
                    + Math.Min(unit.MaxHp - unit.Hp, path.Remaining > 0 ? position.Recovery : 0) * s.Policy.RecoveryWeight
                    - danger * unit.Value / Math.Max(1, unit.MaxHp) * s.Policy.LossWeight * (advanceValue > 0 ? .12 : .3) - 3;
                if (score > 0) yield return Proposal(AiAction.Move, path.First, score,
                    advanceValue > 0 ? "advance a superior local formation"
                        : localSupport ? "local frontline reinforcement"
                        : quietCapture && pressure[origin] == 0 ? "safe expansion" : "capture / reinforce / recover", origin);
            }
            foreach (var proposal in FirePlans(position, path.Remaining, path.First,
                s.PostAttackPlanning ? opensFire : openFront, risk.Damage)) yield return proposal;
        }

        IEnumerable<TacticalProposal> FirePlans(TacticalArea position, int remaining, int first,
            bool widening = false, double incoming = 0)
        {
            int origin = position.Id;
            var profile = unit.Definition.combat.attack;
            if (remaining <= 0 || (profile.mode == COMBAT_ATTACK_AIRSTRIKE
                && profile.attackCost > 0 && remaining < profile.attackCost)) yield break;
            foreach (int targetId in origin == source.Id ? sourceTargets.Order() : rules.Targets(origin, unit))
            {
                if (origin != source.Id && !widening && !TacticalPositioning.LocalAttack(enemies, targetId)) continue;
                var target = rules.ReadArea(targetId);
                if (!rules.Hostile(target) || target.Busy || target.Units.Length == 0) continue;
                var defender = target.Units[0];
                var forecast = rules.Forecast(position, target, unit, defender);
                if (rules.Exhausted) yield break;
                double score = TacticalCombatPlanner.HitUtility(s, rules, position, target,
                    unit with { Movement = remaining }, forecast);
                score -= (unit.Movement - remaining) * 4 + recovery * .5;
                if (origin == source.Id && TacticalUnitStrength.FavorableExchange(unit, forecast, score, 1 + recovery))
                    favorableFire = true;
                if (origin != source.Id && s.PostAttackPlanning)
                {
                    var after = TacticalAttackAdvance.AfterShot(rules, source, position, target, unit, forecast);
                    score -= TacticalAttackAdvance.RiskCost(s, unit, forecast, after);
                    if (widening) score += 20;
                }
                else
                {
                    if (origin != source.Id) score -= pressure[origin] * .1;
                    if (widening) score += 20 - incoming * .2;
                }
                if (score > 0) yield return Proposal(origin == source.Id ? AiAction.Attack : AiAction.Move,
                    origin == source.Id ? targetId : first, score, "fire preparation / harvest / eliminate",
                    origin == source.Id ? -1 : origin, targetId, forecast);
            }
        }

        TacticalProposal Proposal(AiAction action, int target, double score, string reason,
            int destination = -1, int attackTarget = -1, CombatForecast forecast = default)
        {
            TacticalSequence sequence = action == AiAction.Move && attackTarget >= 0
                ? new([new(AiAction.Move, source.Id, target, unit.Key, destination),
                    new(AiAction.Attack, destination, attackTarget, unit.Key,
                        ExpectedCounter: forecast.Counter, ExpectedDeath: forecast.DeathChance)]) : null;
            return new(action, source.Id, target, unit.Slot, unit.Key, score, reason,
                Destination: destination, Sequence: sequence);
        }
    }

}
