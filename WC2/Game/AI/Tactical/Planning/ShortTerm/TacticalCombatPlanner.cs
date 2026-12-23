namespace WC2.AI;

/// <summary>
/// Bounded, zone-local attack-order search. Boards are copy-on-write snapshots, not
/// live game objects. Only the first ordinary action is returned; every real result
/// (including a failed predicted kill) is observed before planning again.
/// </summary>
internal static partial class TacticalCombatPlanner
{
    private sealed record Position(TacticalSnapshot Board, TacticalProposal First,
        double Utility, int Hits, int Harvests, bool SupportOpening = false,
        TacticalCommand[] Orders = null, int Focus = -1, bool HealingOpening = false);

    private sealed record Shot(int Source, int Origin, int Target, int FirstStep,
        int Remaining, TacticalUnit Actor, CombatForecast Forecast, double Utility);

    internal static double Strength(TacticalUnit unit) => TacticalUnitStrength.Evaluate(unit).Power;

    internal static TacticalProposal Focus(TacticalSnapshot board, IEnumerable<int> sources, int target,
        AiBudgetState budget, int workLimit, CancellationToken token)
    {
        var eligibility = new TacticalRules(board, token, Math.Max(128, workLimit / 4));
        var candidates = sources.Distinct().Select(id => board.Areas[id])
            .Where(a => a.Enabled && !a.Busy && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => u.Hp > 0 && u.Active
                && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement))
                .Select(u => (Area: a, Unit: u, Direct: eligibility.CanTarget(a.Id, u, target))))
            .OrderByDescending(p => p.Direct)
            .ThenByDescending(p => p.Unit.Definition.combat.movementRestoreAfterKill > 0)
            .ThenByDescending(p => Strength(p.Unit)).ThenBy(p => p.Unit.Key);
        var keys = new HashSet<long>();
        foreach (var candidate in candidates)
        {
            if (keys.Count >= board.Policy.CombatUnits) break;
            if (candidate.Direct || !eligibility.Exhausted && eligibility.Reachable(candidate.Area, candidate.Unit).Any(p =>
                ActionMovementRules.CanAttack(candidate.Unit.Definition.combat.attack, p.Value.Remaining)
                && eligibility.CanTarget(p.Key, candidate.Unit, target))) keys.Add(candidate.Unit.Key);
        }
        var best = Search(board, keys, new double[board.Areas.Length], Math.Max(1, workLimit - eligibility.WorkUsed), token, null,
            allowedTargets: new HashSet<int> { target }, budget: budget);
        return best.First == null ? null : best.First with { Score = best.Utility, Sequence = new(best.Orders),
            Reason = "joint fire clears the selected landing route", OperationPriority = 3 };
    }

    /// <summary>
    /// Refine the current zone's combat proposals and compare a bounded number of
    /// legal recruits against its no-purchase plan. Buying a unit gets credit only
    /// for additional tactical output, not for damage existing units already offer.
    /// </summary>
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, int[] zoneAreas,
        double[] pressure, AiBudgetState budget, int workLimit, CancellationToken token, TacticalReadSet reads = null)
    {
        if (board.Policy.CombatDepth == 0) yield break;
        var areaIds = zoneAreas.ToHashSet();
        // Zone boundaries are scheduling partitions, not tactical walls. Include
        // adjacent friendly support so a harvester can use fire from the next zone.
        var localAreas = zoneAreas.SelectMany(id => board.Areas[id].Neighbors.Prepend(id)).ToHashSet();
        TacticalJointFireSupport.Expand(board, localAreas, zoneAreas, workLimit, token, reads);
        foreach (int id in localAreas) reads?.Area(id);
        reads?.Ring(board, zoneAreas);
        var eligibility = new TacticalRules(board, token, Math.Max(128, workLimit / 8), reads: reads);
        var candidates = board.Areas.Where(a => a.Owner == board.Country && localAreas.Contains(a.Id) && !a.Busy)
            .SelectMany(a => a.Units.Where(u => u.Active && u.Movement > 0
                    && (!TacticalTransportPlanner.PassengerAtSea(a, u) || TacticalTransportPlanner.CanFightLanding(eligibility, a, u)))
                .Select(u => (Unit: u, Front: a.Neighbors.Any(n => board.Areas[n].Alliance != board.Alliance
                    && board.Areas[n].Owner >= 0))))
            .OrderByDescending(p => p.Front).ThenByDescending(p => p.Unit.Definition.combat.movementRestoreAfterKill > 0)
            .ThenByDescending(p => Strength(p.Unit)).ThenBy(p => p.Unit.Key)
            .Select(p => p.Unit).ToArray();
        int roleSlots = Math.Max(1, board.Policy.CombatUnits / 2);
        var keys = candidates.Where(u => u.Definition.combat.movementRestoreAfterKill > 0).Take(roleSlots)
            .Concat(candidates.Where(u => u.Definition.combat.movementRestoreAfterKill == 0).Take(roleSlots))
            .Concat(candidates).DistinctBy(u => u.Key).Take(board.Policy.CombatUnits).Select(u => u.Key).ToHashSet();
        // Use the same per-search quota for baseline and purchase alternatives.
        // More recruitment alternatives therefore reduce depth, never increase the
        // total zone allowance. This stays deterministic across worker counts.
        var procurement = new TacticalProcurement(board, pressure, token, reads);
        var recruits = board.Cards.Where(c => areaIds.Contains(c.Area) && c.Recruit != null && c.Deployment == null
                && c.Category == AiSpend.Reinforcement && budget.Allows(c, board,
                    TacticalFrontline.Contact(board, board.Areas[c.Area])
                    || pressure[c.Area] > board.Areas[c.Area].Units.Sum(u => u.Hp) * .5))
            .OrderByDescending(c => procurement.RecruitValue(c)
                - (c.Money + c.Industry * 2) * board.Policy.CostWeight)
            .ThenBy(c => c.Area).ThenBy(c => c.Id)
            .GroupBy(c => c.ArmyId).Select(g => g.First())
            .Take(board.Policy.CombatRecruitCandidates).ToArray();
        int quota = Math.Max(1, workLimit / (1 + recruits.Length));
        var best = Search(board, keys, pressure, quota, token, reads, budget: budget);
        if (best.First != null)
            yield return best.First with
            {
                Score = best.Utility,
                Sequence = new(best.Orders),
                Reason = $"combat sequence: {best.Hits} hits, {best.Harvests} harvests"
            };
        var groundPurchases = new List<GroundAlternative>();
        for (int i = 0; i < recruits.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var card = recruits[i];
            var area = board.Areas[card.Area];
            if (area.Busy || area.Owner != board.Country || area.Units.Length >= AREA_RENDER_ARMY_LIMIT) continue;
            var recruit = card.Recruit with { Key = board.AdaptivePlanning ? -4000000 + i * board.Policy.CombatRecruitBatch : -i - 1, Slot = area.Units.Length };
            var areas = (TacticalArea[])board.Areas.Clone();
            areas[area.Id] = area with { Units = Slots(area.Units.Append(recruit)) };
            var virtualBoard = board with { Areas = areas, Money = board.Money - card.Money, Industry = board.Industry - card.Industry };
            var recruitedKeys = new HashSet<long>(keys) { recruit.Key };
            var withRecruit = Search(virtualBoard, recruitedKeys, pressure, quota, token, reads, budget: budget);
            double improvement = withRecruit.Utility - best.Utility;
            if (improvement <= 0) continue;
            double localDanger = pressure[area.Id];
            double baseScore = procurement.RecruitValue(card)
                - (card.Money + card.Industry * 2) * board.Policy.CostWeight * budget.Pressure(card, board.Policy);
            var proposal = new TacticalProposal(AiAction.Card, area.Id, area.Id, card.Slot, -1,
                baseScore + improvement * .8,
                $"recruit for combat: +{improvement:0.0} output, {withRecruit.Harvests} harvests", card,
                Sequence: board.AdaptivePlanning ? RecruitmentOrders([card], [recruit], withRecruit.Orders,
                    board.Policy.ProductionStep) : null);
            if (proposal.Sequence != null) proposal = proposal with { CombatFunding = FundingFamily(card, proposal.Sequence) };
            groundPurchases.Add(new(proposal, withRecruit.Board, recruit));
            yield return proposal;
        }
        if (board.AdaptivePlanning)
            foreach (var proposal in StrategySupportedBattles(board, keys, localAreas, best, pressure, budget, groundPurchases, token, reads))
                yield return proposal;
        if (board.AdaptivePlanning)
            foreach (var proposal in RecruitBatches(board, keys, recruits, best, pressure, budget, procurement, workLimit, token, reads))
                yield return proposal;
    }

    private static Position Search(TacticalSnapshot board, HashSet<long> keys, double[] pressure,
        int quota, CancellationToken token, TacticalReadSet reads, IReadOnlySet<int> allowedTargets = null,
        TacticalWorkBudget shared = null, AiBudgetState budget = null)
    {
        var allowance = shared ?? new TacticalWorkBudget(quota);
        var initial = new Position(board, null, 0, 0, 0);
        var best = initial;
        var beam = new List<Position> { initial };
        for (int depth = 0; depth < board.Policy.CombatDepth && !allowance.Exhausted; depth++)
        {
            var next = new List<Position>();
            foreach (var position in beam)
            {
                token.ThrowIfCancellationRequested();
                var rules = new TacticalRules(position.Board, token, sharedBudget: allowance, reads: reads);
                bool focus = HasFocus(position);
                var shots = Shots(position.Board, keys, rules, pressure, allowedTargets)
                             .Where(s => allowedTargets == null || allowedTargets.Contains(s.Target))
                             .Where(s => board.AdaptivePlanning || !focus || s.Target == position.Focus)
                             .OrderByDescending(s => s.Utility).ThenBy(s => s.Forecast.Counter)
                             .ThenBy(s => s.Source).ThenBy(s => s.Actor.Key)
                             .ThenBy(s => s.Target).ThenBy(s => s.Origin)
                             .DistinctBy(s => (s.Actor.Key, s.Target)).ToArray();
                var branches = shots.Take(board.Policy.CombatBranches).ToList();
                var support = shots.FirstOrDefault(IsSupport);
                if (support != null && !branches.Contains(support) && branches.Count > 1)
                    branches[^1] = support;
                if (board.AdaptivePlanning && focus)
                {
                    var focused = shots.FirstOrDefault(s => s.Target == position.Focus);
                    int spare = branches.FindLastIndex(s => s != branches[0] && s != support);
                    if (focused != null && !branches.Contains(focused) && spare >= 0) branches[spare] = focused;
                }
                foreach (var shot in branches)
                {
                    reads?.Ring(position.Board, shot.Source, shot.Origin, shot.Target);
                    var child = Apply(position, shot, depth, rules);
                    next.Add(child);
                    if (Better(child, best)) best = child;
                }
                if (board.AdaptivePlanning && budget != null && depth + 1 < board.Policy.CombatDepth)
                    foreach (var healed in HealingBranches(position, keys, budget, depth, rules, allowedTargets))
                        next.Add(healed);
                if (allowance.Exhausted) break;
            }
            // Preserve a low-retaliation opening alongside the best immediate line:
            // its value often appears only after the enemy loses a dice tier.
            beam = next.OrderByDescending(p => p.Utility).ThenBy(p => p.First.Source)
                .ThenBy(p => p.First.Target).ThenBy(p => p.First.UnitKey)
                .Take(board.Policy.CombatBeamWidth).ToList();
            var supported = next.Where(p => p.SupportOpening).OrderByDescending(p => p.Utility)
                .ThenBy(p => p.First.Source).ThenBy(p => p.First.Target).FirstOrDefault();
            if (supported != null && beam.Count > 1 && !beam.Contains(supported)) beam[^1] = supported;
            var healing = next.Where(p => p.HealingOpening).OrderByDescending(p => p.Utility)
                .ThenBy(p => p.First.Source).ThenBy(p => p.First.Target).FirstOrDefault();
            if (healing != null && beam.Count > 2 && !beam.Contains(healing)) beam[^2] = healing;
            if (beam.Count == 0) break;
        }
        return best;
    }

    /// <summary>Use the same battle projection and ordering as normal combat,
    /// but require every shot to address this local threat or assault front.</summary>
    internal static (TacticalSnapshot Board, TacticalCommand[] Orders, double Value) LocalBattle(
        TacticalSnapshot board, HashSet<long> keys, IReadOnlySet<int> targets, int quota, CancellationToken token,
        TacticalWorkBudget shared = null)
    {
        var battle = Search(board, keys, new double[board.Areas.Length], quota, token, null, targets,
            shared == null ? null : new TacticalWorkBudget(quota, shared.Spend));
        return (battle.Board, battle.Orders ?? [], battle.Utility);
    }

    private static bool Better(Position candidate, Position best) => candidate.Utility > best.Utility + .0001;

    private static bool HasFocus(Position position) => position.Focus >= 0
        && position.Board.Areas[position.Focus].Units.Length > 0
        && position.Board.Areas[position.Focus].Owner >= 0
        && position.Board.Areas[position.Focus].Alliance != position.Board.Alliance;

    private static bool IsSupport(Shot shot) => shot.Actor.Definition.combat.movementRestoreAfterKill == 0
        && shot.Forecast.Counter <= shot.Forecast.Damage * .15;

    private static IEnumerable<Shot> Shots(TacticalSnapshot board, HashSet<long> keys,
        TacticalRules rules, double[] pressure, IReadOnlySet<int> allowedTargets = null)
    {
        // Enumerate all direct fire first so a far-ranging unit's route search
        // cannot consume the quota before neighboring support guns are considered.
        var actors = board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => keys.Contains(u.Key) && u.Active && u.Movement > 0
                    && (!TacticalTransportPlanner.PassengerAtSea(a, u) || TacticalTransportPlanner.CanFightLanding(rules, a, u)))
                .Select(u => (Area: a, Unit: u)))
            .OrderByDescending(p => p.Unit.Definition.combat.movementRestoreAfterKill > 0)
            .ThenByDescending(p => Strength(p.Unit)).ThenBy(p => p.Unit.Key).ToArray();
        var contact = actors.Select(p => p.Area).DistinctBy(a => a.Id).ToDictionary(a => a.Id,
            a => TacticalPositioning.ContactEnemies(rules, a));
        foreach (var actor in actors)
            foreach (var shot in AtOrigin(actor.Area, actor.Area, actor.Unit, actor.Unit.Movement, actor.Area.Id))
                yield return shot;
        foreach (var actor in actors)
        {
            if (rules.Exhausted) yield break;
            foreach (var (origin, path) in rules.Reachable(actor.Area, actor.Unit))
            {
                if (origin == actor.Area.Id || path.Remaining <= 0) continue;
                foreach (var shot in AtOrigin(actor.Area, board.Areas[origin], actor.Unit, path.Remaining, path.First))
                    yield return shot;
            }
        }

        IEnumerable<Shot> AtOrigin(TacticalArea source, TacticalArea origin, TacticalUnit unit,
            int remaining, int first)
        {
            var attack = unit.Definition.combat.attack;
            if (attack.mode == COMBAT_ATTACK_AIRSTRIKE && attack.attackCost > remaining) yield break;
            foreach (int id in rules.Targets(origin.Id, unit))
            {
                if (allowedTargets != null && !allowedTargets.Contains(id)) continue;
                if (origin.Id != source.Id
                    && !TacticalPositioning.LocalAttack(contact[source.Id], id)) continue;
                if (!rules.TryWork()) yield break;
                var target = rules.ReadArea(id);
                if (!rules.Hostile(target) || target.Busy || target.Units.Length == 0) continue;
                var forecast = rules.Forecast(origin, target, unit, target.Units[0]);
                if (rules.Exhausted) yield break;
                double utility = HitUtility(board, rules, origin, target, unit with { Movement = remaining }, forecast)
                    - (unit.Movement - remaining) * 4;
                if (origin.Id != source.Id)
                {
                    if (board.PostAttackPlanning)
                    {
                        var after = TacticalAttackAdvance.AfterShot(rules, source, origin, target, unit, forecast);
                        utility -= TacticalAttackAdvance.RiskCost(board, unit, forecast, after);
                    }
                    else utility -= Math.Max(0, pressure[origin.Id] - origin.Units.Sum(u => u.Hp) * .3)
                            * unit.Value / Math.Max(1, unit.MaxHp) * board.Policy.LossWeight * .15;
                }
                yield return new(source.Id, origin.Id, id, first, remaining, unit, forecast, utility);
            }
        }
    }

    /// <summary>Shared immediate exchange score. Killing a dangerous/high-grade
    /// unit and clearing its weaker screen compete on net damage and survival cost.</summary>
    internal static double HitUtility(TacticalSnapshot board, TacticalRules rules, TacticalArea origin,
        TacticalArea target, TacticalUnit actor, CombatForecast forecast)
    {
        // A prospective firing tile may still be empty in this snapshot.
        // Its post-move risk is assessed by AfterShot on the projected board;
        // do not treat that empty tile as a real zero-threat defending stack.
        var siege = rules.Siege(target, origin.Units.Any(u => u.Key == actor.Key) ? origin.Id : -1);
        double initiative = Initiative(rules, origin, target, actor, forecast);
        double contactRisk = TacticalPositioning.ContactRisk(rules, origin, actor);
        bool eliminates = target.Units.Length == 1 && rules.WouldEliminate(target, CanOccupy(origin, target, actor));
        bool exhausts = ActionMovementRules.ExhaustsNormalAttack(target.Installation, actor.Definition.combat.traits);
        bool occupies = target.Units.Length == 1 && CanOccupy(origin, target, actor)
            && forecast.KillChance >= .8 && forecast.DeathChance < .8;
        double exchange = TacticalPreferences.HitValue(board.Policy, target, actor, forecast, siege,
            initiative, contactRisk, eliminates, exhausts) + rules.AttackOpportunity(target, forecast, occupies);
        // Compare against leaving the enemy intact. Charging its pre-shot
        // output again would penalize the very attack that suppresses it.
        return TacticalPreferences.ComparedAttackValue(board.Policy, actor, forecast,
            rules.CompareAttack(target, forecast, occupies), exchange)
            - (board.AdaptivePlanning ? board.RecoveryReserve?.AtRiskValue(actor) ?? 0 : 0)
                * forecast.DeathChance * board.Policy.RecoveryPreservationWeight;
    }

    /// <summary>Convert a ready local concentration into pressure, rather than
    /// treating every useful opening shot as an isolated exchange. No bonus for
    /// near-certain sacrifices or a formation unable to shoot this target.</summary>
    internal static double Initiative(TacticalRules rules, TacticalArea origin, TacticalArea target,
        TacticalUnit actor, CombatForecast forecast)
    {
        if (forecast.DeathChance > .2 || forecast.Damage <= 0) return 0;
        double ready = Strength(actor);
        foreach (int id in target.Neighbors.Prepend(origin.Id).Distinct())
        {
            var ally = rules.ReadArea(id);
            if (!rules.Friendly(ally) || ally.Busy) continue;
            foreach (var unit in ally.Units)
                if (unit.Key != actor.Key && TacticalCoalition.AvailableMovement(rules.Snapshot, ally, unit) > 0
                    && (unit.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
                        || unit.Definition.combat.attack.attackCost <= TacticalCoalition.AvailableMovement(rules.Snapshot, ally, unit))
                    && rules.Targets(id, unit).Contains(target.Id))
                    ready += Strength(unit) * TacticalCoalition.Weight(rules.Snapshot, ally, target.Owner);
        }
        double enemy = target.Units.Sum(Strength);
        bool highValue = target.StrategicValue >= rules.Snapshot.Policy.GarrisonValueThreshold && ready > enemy * 1.5;
        bool encircled = false;
        if (highValue)
        {
            var ring = EncirclementRules.Evaluate(target.Owner < 0 ? null : target.Alliance,
                target.Neighbors.Select(id =>
                {
                    var neighbor = rules.ReadArea(id);
                    return new EncirclementNeighbor(neighbor.Owner < 0 ? null : neighbor.Alliance,
                        neighbor.Units.Length > 0, neighbor.Spectator);
                }));
            encircled = ring.Encircled;
        }
        return TacticalPreferences.InitiativeValue(ready, enemy, target, forecast, highValue, encircled);
    }

    private static bool CanOccupy(TacticalArea source, TacticalArea target, TacticalUnit unit) =>
        unit.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
        && (unit.Definition.combat.traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) == 0 && source.Sea == target.Sea;

    private static TacticalUnit[] Slots(IEnumerable<TacticalUnit> units) =>
        units.Select((u, slot) => u with { Slot = slot }).ToArray();

    /// <summary>
    /// Apply the expected exchange to a private board. Primary damage is simultaneous;
    /// uncertain deaths retain one HP, rather than assuming a lucky kill/refund.
    /// The real movement settlement is reused for exhaustion, refund and advance.
    /// </summary>
    private static Position Apply(Position parent, Shot shot, int depth, TacticalRules rules)
    {
        var board = parent.Board;
        var target = board.Areas[shot.Target];
        var actor = shot.Actor;
        var combat = actor.Definition.combat;
        var projected = TacticalBattleProjection.Hit(board, shot.Source, shot.Origin, shot.Target,
            actor, shot.Forecast, shot.Remaining);
        var areas = projected.Board.Areas;
        bool killed = projected.Killed;
        bool occupy = projected.Occupied;
        TacticalProposal first = parent.First;
        if (first == null)
        {
            var action = shot.Source != shot.Origin ? AiAction.Move : AiAction.Attack;
            int destination = action == AiAction.Move ? shot.FirstStep : shot.Target;
            first = new(action, shot.Source, destination, actor.Slot, actor.Key, 0, "combat sequence",
                Destination: action == AiAction.Move ? shot.Origin : -1);
        }
        var orders = (parent.Orders ?? []).ToList();
        if (shot.Source != shot.Origin)
            orders.Add(new(AiAction.Move, shot.Source, shot.FirstStep, actor.Key, shot.Origin, FiringTarget: shot.Target));
        orders.Add(new(AiAction.Attack, shot.Origin, shot.Target, actor.Key,
            ExpectedCounter: shot.Forecast.Counter, ExpectedDeath: shot.Forecast.DeathChance));
        if (killed && target.Units.Length == 1)
            areas = TacticalAmphibiousAdvance.Append(rules, areas, target.Id, orders);
        double landingValue = !occupy && target.Owner != board.Country && areas[target.Id].Owner == board.Country
            ? 45 + Math.Min(60, target.StrategicValue * .3) : 0;
        double encirclement = TacticalEncirclement.Change(board, areas, shot.Source, shot.Origin, shot.Target);
        TacticalEncirclement.Refresh(areas, shot.Source, shot.Origin, shot.Target);
        return new(board with { Areas = areas }, first,
            parent.Utility + Math.Pow(.8, depth) * (shot.Utility + encirclement + landingValue), parent.Hits + 1,
            parent.Harvests + (killed && combat.movementRestoreAfterKill > 0 ? 1 : 0),
            parent.First == null ? IsSupport(shot) : parent.SupportOpening, orders.ToArray(),
            HasFocus(parent) ? parent.Focus : shot.Target, parent.HealingOpening);
    }
}
