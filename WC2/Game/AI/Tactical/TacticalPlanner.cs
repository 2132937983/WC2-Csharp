using System.Collections.Concurrent;
using System.Diagnostics;

namespace WC2.AI;

/// <summary>Background planner. Zones can be evaluated concurrently because all inputs
/// are detached copies and each worker owns its proposal list. Final ties are stable.</summary>
internal static partial class TacticalPlanner
{
    internal static TacticalPlan Plan(TacticalSnapshot s, AiBudgetState budget, CancellationToken token,
        TacticalPlanningCache cache = null)
    {
        token.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        s = s with { CompetingBudgets = s.AdaptivePlanning };
        if (s.LandingAccess == null && cache?.LandingAccess != null) s = s with { LandingAccess = cache.LandingAccess };
        s = TacticalLongTermPlanning.Prepare(s, token, cache?.Topology);
        var rules = new TacticalRules(s, token, s.Policy.PlanningNodes / 3);
        var pressure = new double[s.Areas.Length];
        var threats = new Dictionary<(int Area, long Unit), TacticalThreatProjection>();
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
        s = TacticalLongTermPlanning.AssessRegions(s, pressure, token, cache?.Organization);
        var reinforcement = TacticalReinforcement.Build(s, pressure, token);
        s = s with { GarrisonReserved = TacticalGarrison.RegionalReserves(s, token), Objectives = new(s) };
        var reservedUnits = s.GarrisonReserved.ToHashSet();
        var garrisons = owned.ToDictionary(g => g.Key, g => new TacticalGarrison(g, threshold: s.Policy.GarrisonValueThreshold));
        var anchors = garrisons.Values.Where(g => g.Anchor >= 0).Select(g => g.Anchor).ToHashSet();
        var valuableThreat = s.Areas.Where(a => a.Enabled && a.Owner == s.Country
            && a.StrategicValue >= s.Policy.GarrisonValueThreshold)
            .ToDictionary(a => a.Id, a => s.AdaptivePlanning
                ? s.Operational?.ForArea(a.Id) is { Goal: StrategicGoal.Protect } defence ? defence.Threat : 0
                : TacticalGarrison.NearbyThreat(s, a));
        var proposals = new ConcurrentBag<TacticalProposal>();
        var sectors = new ConcurrentDictionary<string, TacticalSectorPlan>();
        string defeatState = TacticalSectorPlan.DefeatState(s);
        int reused = 0;
        var supportIndex = new TacticalSupportIndex(s);
        Parallel.ForEach(owned, new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Min(s.Policy.Workers, Math.Max(1, Environment.ProcessorCount - 1))
        }, group =>
        {
            int[] members = group.Select(a => a.Id).Order().ToArray();
            string key = string.Join(",", members);
            if (cache != null && cache.TryGet(key, out var saved)
                && saved.Matches(s, members, owned.Length, pressure, enemyDistance, reinforcement, defeatState, budget, supportIndex))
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
            foreach (var proposal in localProposals) proposals.Add(proposal);
            sectors[key] = new(s, members, owned.Length, pressure, enemyDistance, reinforcement,
                defeatState, budget, localProposals.ToArray(), reads, supportIndex);
        });

        if (!s.AdaptivePlanning)
            foreach (var landing in TacticalAdjacentLanding.Plan(new(s, token, Math.Max(128, s.Policy.PlanningNodes / 4))))
                proposals.Add(landing);
        var expeditions = new TacticalExpeditionPlanner(s, pressure, token);
        foreach (var proposal in expeditions.Plan(budget)) proposals.Add(proposal);
        if (TacticalExpansionRelayPlanner.Plan(s, budget, token) is { } relay) proposals.Add(relay);
        foreach (var proposal in TacticalBridgeheadPlanner.Plan(s, budget, token)) proposals.Add(proposal);
        foreach (var proposal in TacticalCoastalDefensePlanner.Plan(s, budget, token)) proposals.Add(proposal);
        foreach (var proposal in TacticalOpportunisticLandingPlanner.Plan(s, pressure, budget, token)) proposals.Add(proposal);
        foreach (var proposal in TacticalLandingBreakthroughPlanner.Plan(s, budget, token)) proposals.Add(proposal);
        foreach (var proposal in TacticalBreakoutCapture.Plan(s, token, budget)) proposals.Add(proposal);
        foreach (var proposal in TacticalSiegeAssaultPlanner.Plan(s, budget, token)) proposals.Add(proposal);
        var support = s.PersistentPlanning ? new TacticalFireSupportPlanner(
            new(s, token, Math.Max(256, s.Policy.PlanningNodes / 2)), pressure) : null;
        foreach (var proposal in support?.Proposals ?? []) proposals.Add(proposal);
        var convoy = s.PersistentPlanning
            ? new TacticalConvoyPlanner(new(s, token, Math.Max(256, s.Policy.PlanningNodes / 2)), support, pressure) : null;
        foreach (var proposal in convoy?.Proposals ?? []) proposals.Add(proposal);
        var screeningRules = new TacticalRules(s, token, Math.Max(128, s.Policy.PlanningNodes / 4));
        foreach (var proposal in TacticalLandingScreenPlanner.Plan(screeningRules, pressure, budget)) proposals.Add(proposal);
        var maritimeRules = new TacticalRules(s, token, Math.Max(128, s.Policy.PlanningNodes / 2));
        var offensive = TacticalMaritimeOffensive.Plan(maritimeRules, pressure, budget);
        if (offensive != null) proposals.Add(offensive);
        var overseas = new TacticalOverseasSupport(s, token);
        var rearConstruction = TacticalEconomy.RearScores(s, budget, pressure);
        if (TacticalEconomy.Batch(s, budget, rearConstruction, offensive) is { } economicBatch) proposals.Add(economicBatch);
        var procurement = new TacticalProcurement(s, pressure, token);
        foreach (var preparation in TacticalHarvestPreparationPlanner.Plan(s, pressure, budget, token))
            proposals.Add(preparation);
        var airborne = new TacticalAirbornePlanner(s, pressure, token);
        // Evaluate wounded withdrawal before card planning. A unit that is
        // sent to recovery is unavailable for this turn, so its loss must
        // immediately affect the attack plan's reinforcement demand.
        var sameTurnWithdrawals = TacticalWoundedWithdrawalPlanner.Plan(s, pressure, token).ToArray();
        // Healing is another same-turn alternative. Keep only legal, positive
        // recovery packages and let the budget competition decide whether the
        // restored strength is actually funded.
        var sameTurnHealing = TacticalHealingGatherPlanner.Plan(s, pressure, budget, procurement, token).ToArray();
        var cardContext = new TacticalCardPlanningContext(s, budget, pressure, anchors, valuableThreat,
            zone, rules, expeditions, overseas, rearConstruction, procurement, airborne, token,
            sameTurnWithdrawals, sameTurnHealing);
        foreach (var proposal in CardPlans(cardContext)) proposals.Add(proposal);
        foreach (var proposal in sameTurnHealing) proposals.Add(proposal);
        foreach (var proposal in sameTurnWithdrawals) proposals.Add(proposal);
        foreach (var proposal in TacticalPortUnblockPlanner.Plan(s, pressure, token)) proposals.Add(proposal);
        foreach (var proposal in TacticalWithdrawalPlanner.Plan(s, token)) proposals.Add(proposal);
        var protection = new TacticalProtectionPlanner(s, pressure, token);
        foreach (var proposal in protection.Proposals()) proposals.Add(proposal);
        // An assigned regional capture must have a concrete occupation path.
        // The ordinary frontline heuristic intentionally waits for a firing
        // lane, which can leave an attack command idle when its target is an
        // empty hostile tile. Add the direct adjacent occupation alternative
        // here and let the normal ranking, risk and force authorization decide
        // whether it is submitted.
        if (s.AdaptivePlanning && s.Operational != null)
        {
            foreach (var operation in s.Operational.Operations.Where(o => !o.Maritime
                && o.Goal is StrategicGoal.Capture or StrategicGoal.ExpandAdvantage))
            {
                if (operation.Target < 0 || operation.Target >= s.Areas.Length) continue;
                var target = s.Areas[operation.Target];
                if (!rules.Hostile(target) || target.Units.Length != 0) continue;
                foreach (var source in target.Neighbors.Select(id => s.Areas[id])
                    .Where(a => a.Owner == s.Country && a.Enabled && !a.Sea && !a.Busy))
                {
                    var unit = source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())
                        .OrderByDescending(TacticalUnitStrength.EvaluatePower).FirstOrDefault();
                    if (unit == null) continue;
                    var risk = TacticalOccupation.Assess(rules, source, target, unit);
                    if (risk.Complete && risk.Damage > unit.Hp * s.Policy.AdvanceLossTolerance) continue;
                    proposals.Add(new TacticalProposal(AiAction.Move, source.Id, target.Id, unit.Slot,
                        unit.Key, Math.Max(1, operation.Value), "regional attack occupies its empty hostile objective",
                        Destination: target.Id, OperationPriority: 1));
                }
            }
        }
        var ranked = TacticalLandingScreenPlanner.FilterGroups(TacticalRetreatFirePlanner.Filter(proposals, s), s, support, pressure)
            .Where(p => convoy?.Allows(p) != false)
            .Where(p => support?.Allows(p) != false)
            .Where(p => s.Campaign?.Allows(p) != false)
            .Select(p => s.Campaign?.SeaControl?.Influence(p) ?? p)
            .Select(p => s.AdaptivePlanning ? s.Operational.Influence(p) : s.Campaign?.Score(p) ?? p)
            .Select(p => s.RecoveryReserve?.Influence(s,p) ?? p)
            .Select(p => s.Organization?.Influence(p) ?? p)
            .OrderByDescending(p => p.OperationPriority)
            .ThenByDescending(p => p.MaritimePriority)
            .ThenByDescending(p => p.EncirclementTarget >= 0)
            .ThenByDescending(p => p.Score).ThenBy(p => p.Source).ThenBy(p => p.Target)
            .ThenBy(p => p.Slot).ThenBy(p => p.Action).ThenBy(p => p.Card?.Id ?? -1)
            .ThenBy(p => p.Reason, StringComparer.Ordinal).ToArray();
        var ordered = ranked.Take(256).ToArray();
        if (s.AdaptivePlanning)
            // The tactical shortlist must not hide a whole plan's funding
            // application just because legacy purchase priorities sorted first.
            ordered = ordered.Concat(ranked.Where(p => TacticalCoverGuard.Commands(p).Any(c => c.Card != null))
                .GroupBy(p => (Region: s.Operational?.ForArea(p.Source)?.Region ?? -p.Source - 1,
                    Category: p.Card?.Category ?? p.Sequence?.Commands.LastOrDefault(c => c.Card != null)?.Card.Category,
                    Family: p.CombatFunding?.Family, Purchases: p.CombatFunding?.Purchases,
                    // A transport card is a unit-specific deployment. Do not
                    // let the first infantry proposal hide a heavy tank or
                    // artillery proposal from the same operational region.
                    Unit: p.UnitKey))
                .Select(g => g.First())).Distinct().ToArray();
            // Keep every verified unit-specific transport proposal visible to
            // the plan-level budget allocator. A top-ranked infantry card
            // must not hide a heavy tank or artillery embarkation.
            ordered = ordered.Concat(ranked.Where(p =>
                p.Reason?.Contains("transport", StringComparison.OrdinalIgnoreCase) == true
                && TacticalCoverGuard.Commands(p).Any(c => c.Card?.Buff == (int)CARRIER)))
                .Distinct().ToArray();
        // Coordinate in stable ranking order, not ConcurrentBag enumeration
        // order. Each protection phase has half the additional work allowance.
        protection.BeginCoordination();
        var coverRelief = new TacticalCoverReliefPlanner(s, budget, token);
        var voyage = new TacticalVoyagePreferences(s, token);
        ordered = ordered.Select(coverRelief.Relieve).Select(protection.Coordinate)
            .Where(p => TacticalCoverGuard.Allows(s, TacticalCoverGuard.Commands(p), token))
            .Where(p => s.Campaign?.SeaControl?.Allows(p) != false)
            .Where(p => TacticalLandingBatches.Allows(s, TacticalCoverGuard.Commands(p)))
            .Where(p => voyage.Allows(TacticalCoverGuard.Commands(p)))
            .OrderByDescending(p => p.OperationPriority).ThenByDescending(p => p.MaritimePriority)
            .ThenByDescending(p => p.EncirclementTarget >= 0).ThenByDescending(p => p.Score)
            .ThenBy(p => p.Source).ThenBy(p => p.Target).ThenBy(p => p.Slot).ThenBy(p => p.Action)
            .ThenBy(p => p.Card?.Id ?? -1).ThenBy(p => p.Reason, StringComparer.Ordinal).ToArray();
        if (s.AdaptivePlanning) ordered = TacticalTurnEvaluation.Rank(s, ordered, token);
        ordered = TacticalLandingOrder.Rank(s, ordered);
        if (s.Campaign?.SeaControl is { } navalControl) ordered = ordered.Select(navalControl.Protect).ToArray();
        if (s.Organization != null) ordered = ordered.Select(s.Organization.Authorize).Where(p => p != null).ToArray();
        if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1")
            foreach (var heavy in ordered.Where(p => p.UnitKey > 0 && s.Areas.Any(a => a.Units.Any(u => u.Key == p.UnitKey
                && u.Definition.name.Contains("heavytank", StringComparison.OrdinalIgnoreCase)))))
                Globals.Log($"TRANSPORT SHORTLIST country={s.Country} unit={heavy.UnitKey} action={heavy.Action} source={heavy.Source} target={heavy.Target} card={heavy.Card?.Id ?? -1} reason={heavy.Reason}");
        var funding = s.AdaptivePlanning ? TacticalBudgetAllocation.Resolve(s, budget, ordered, token) : null;
        if (funding != null) ordered = funding.Proposals;
        return new(ordered,
            owned.Length, s.Areas.Length, timer.Elapsed.TotalMilliseconds, new(sectors.ToDictionary(), threats, s.Topology, s.LandingAccess)
            { Organization = s.Organization }, reused, reusedThreats,
            s.AdaptivePlanning || s.PersistentPlanning ? s.CampaignState : null, s.LandingRegion, funding);
    }

}
