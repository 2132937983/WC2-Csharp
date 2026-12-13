namespace WC2.AI;

/// <summary>
/// Bounded, zone-local attack-order search. Boards are copy-on-write snapshots, not
/// live game objects. Only the first ordinary action is returned; every real result
/// (including a failed predicted kill) is observed before planning again.
/// </summary>
internal static class TacticalCombatPlanner
{
    private sealed record Position(TacticalSnapshot Board, TacticalProposal First,
        double Utility, int Hits, int Harvests, bool SupportOpening = false,
        TacticalCommand[] Orders = null, int Focus = -1);

    private sealed record Shot(int Source, int Origin, int Target, int FirstStep,
        int Remaining, TacticalUnit Actor, CombatForecast Forecast, double Utility);

    internal static double Strength(TacticalUnit unit) => TacticalUnitStrength.Evaluate(unit).Power;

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
                    && board.Areas[n].Owner >= 0 && board.Areas[n].Alliance != (int)NEUTRAL))))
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
        var best = Search(board, keys, pressure, quota, token, reads);
        if (best.First != null)
            yield return best.First with
            {
                Score = best.Utility,
                Sequence = new(best.Orders),
                Reason = $"combat sequence: {best.Hits} hits, {best.Harvests} harvests"
            };
        for (int i = 0; i < recruits.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var card = recruits[i];
            var area = board.Areas[card.Area];
            if (area.Busy || area.Owner != board.Country || area.Units.Length >= AREA_RENDER_ARMY_LIMIT) continue;
            var recruit = card.Recruit with { Key = -i - 1, Slot = area.Units.Length };
            var areas = (TacticalArea[])board.Areas.Clone();
            areas[area.Id] = area with { Units = Slots(area.Units.Append(recruit)) };
            var virtualBoard = board with { Areas = areas };
            var recruitedKeys = new HashSet<int>(keys) { recruit.Key };
            var withRecruit = Search(virtualBoard, recruitedKeys, pressure, quota, token, reads);
            double improvement = withRecruit.Utility - best.Utility;
            if (improvement <= 0) continue;
            double localDanger = pressure[area.Id];
            double baseScore = procurement.RecruitValue(card)
                - (card.Money + card.Industry * 2) * board.Policy.CostWeight * budget.Pressure(card, board.Policy);
            yield return new(AiAction.Card, area.Id, area.Id, card.Slot, -1,
                baseScore + improvement * .8,
                $"recruit for combat: +{improvement:0.0} output, {withRecruit.Harvests} harvests", card);
        }
    }

    private static Position Search(TacticalSnapshot board, HashSet<int> keys, double[] pressure,
        int quota, CancellationToken token, TacticalReadSet reads)
    {
        var allowance = new TacticalWorkBudget(quota);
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
                var shots = Shots(position.Board, keys, rules, pressure)
                             .Where(s => !focus || s.Target == position.Focus)
                             .OrderByDescending(s => s.Utility).ThenBy(s => s.Forecast.Counter)
                             .ThenBy(s => s.Source).ThenBy(s => s.Actor.Key)
                             .ThenBy(s => s.Target).ThenBy(s => s.Origin)
                             .DistinctBy(s => (s.Actor.Key, s.Target)).ToArray();
                var branches = shots.Take(board.Policy.CombatBranches).ToList();
                var support = shots.FirstOrDefault(IsSupport);
                if (support != null && !branches.Contains(support) && branches.Count > 1)
                    branches[^1] = support;
                foreach (var shot in branches)
                {
                    reads?.Ring(position.Board, shot.Source, shot.Origin, shot.Target);
                    var child = Apply(position, shot, depth, rules);
                    next.Add(child);
                    if (Better(child, best)) best = child;
                }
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
            if (beam.Count == 0) break;
        }
        return best;
    }

    private static bool Better(Position candidate, Position best) => candidate.Utility > best.Utility + .0001;

    private static bool HasFocus(Position position) => position.Focus >= 0
        && position.Board.Areas[position.Focus].Units.Length > 0
        && position.Board.Areas[position.Focus].Owner >= 0
        && position.Board.Areas[position.Focus].Alliance != position.Board.Alliance;

    private static bool IsSupport(Shot shot) => shot.Actor.Definition.combat.movementRestoreAfterKill == 0
        && shot.Forecast.Counter <= shot.Forecast.Damage * .15;

    private static IEnumerable<Shot> Shots(TacticalSnapshot board, HashSet<int> keys,
        TacticalRules rules, double[] pressure)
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
        var defender = target.Units[0];
        double threat = Strength(defender);
        double oldDice = TacticalRules.Dice(defender.Hp, defender.MaxHp);
        int remainingHp = Math.Max(0, defender.Hp - (int)Math.Round(forecast.Damage));
        double suppression = remainingHp <= 0 ? threat
            : threat * (oldDice - TacticalRules.Dice(remainingHp, defender.MaxHp)) / oldDice;
        var siege = rules.Siege(target);
        double acceptedLoss = siege.Overwhelming ? .3 : siege.SupportedAssault ? .55 : 1;
        double score = forecast.Damage / Math.Max(1, defender.MaxHp) * defender.Value
            + forecast.KillChance * defender.Value * .35 + suppression * .25
            - forecast.Counter / Math.Max(1, actor.MaxHp) * actor.Value * board.Policy.LossWeight * acceptedLoss
            - forecast.DeathChance * actor.Value * .6 * acceptedLoss;
        if (siege.Overwhelming) score += Math.Min(100, target.StrategicValue * .35)
            * Math.Min(1, forecast.Damage / Math.Max(1, defender.Hp) * 4);
        if (siege.SupportedAssault)
        {
            // A sole blocked land front must be worn down rather than waiting
            // forever for a perfectly profitable isolated exchange. Credit real
            // stack-clearing progress, not empty shots or a guaranteed victory.
            double progress = Math.Min(1, forecast.Damage / Math.Max(1, target.Units.Sum(u => u.Hp)) * 4);
            score += Math.Min(60, 20 + Math.Max(target.StrategicValue, board.Policy.GarrisonValueThreshold) * .2) * progress;
        }
        score += Initiative(rules, origin, target, actor, forecast);
        score -= TacticalPositioning.ContactRisk(rules, origin, actor);
        bool occupy = CanOccupy(origin, target, actor);
        if (target.Units.Length == 1 && rules.WouldEliminate(target, occupy))
            score += forecast.KillChance * board.Policy.ExtinctionBonus;
        if (actor.Definition.combat.movementRestoreAfterKill > 0) score += forecast.KillChance * 30;
        if (ActionMovementRules.ExhaustsNormalAttack(target.Installation, actor.Definition.combat.traits))
            score -= Math.Max(0, actor.Movement - 1) * 12;
        return score;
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
                    ready += Strength(unit) * TacticalCoalition.Weight(rules.Snapshot, ally);
        }
        double enemy = target.Units.Sum(Strength);
        double advantage = Math.Clamp(ready / Math.Max(1, enemy) - .75, 0, 1);
        double initiative = advantage * Math.Min(35, forecast.Damage * .6 + Strength(target.Units[0]) * .15);
        if (target.StrategicValue >= rules.Snapshot.Policy.GarrisonValueThreshold && ready > enemy * 1.5)
        {
            var ring = EncirclementRules.Evaluate(target.Owner < 0 ? null : target.Alliance,
                target.Neighbors.Select(id =>
                {
                    var neighbor = rules.ReadArea(id);
                    return new EncirclementNeighbor(neighbor.Owner < 0 ? null : neighbor.Alliance,
                        neighbor.Units.Length > 0, neighbor.Spectator);
                }));
            // Capturing a valuable surrounded objective is a formation task.
            // Reward useful progress toward clearing its stack, rather than
            // requiring every individual opening shot to win the whole trade.
            double progress = Math.Clamp(forecast.Damage / Math.Max(1, target.Units.Sum(u => u.Hp)) * 3, 0, 1);
            initiative += Math.Min(100, target.StrategicValue * .25)
                * progress * (ring.Encircled ? 1.5 : .75);
        }
        return initiative;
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
        var areas = (TacticalArea[])board.Areas.Clone();
        var source = areas[shot.Source];
        var origin = areas[shot.Origin];
        var target = areas[shot.Target];
        var defender = target.Units[0];
        var actor = shot.Actor;
        bool killed = shot.Forecast.KillChance >= .8;
        bool died = shot.Forecast.DeathChance >= .8;
        int hp = died ? 0 : Math.Max(1, actor.Hp - (int)Math.Round(shot.Forecast.Counter));
        int targetHp = killed ? 0 : Math.Max(1, defender.Hp - (int)Math.Round(shot.Forecast.Damage));
        bool occupy = killed && !died && target.Units.Length == 1 && CanOccupy(origin, target, actor);
        var combat = actor.Definition.combat;
        int movement;
        if (combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE)
            movement = combat.attack.attackCost <= 0 ? 0 : Math.Max(0, shot.Remaining - combat.attack.attackCost);
        else
            movement = ActionMovementRules.SettleNormalBattle(shot.Remaining,
                ActionMovementRules.ExhaustsNormalAttack(target.Installation, combat.traits),
                actor.Definition.movement, hp > 0 ? combat.movementRestoreAfterKill : 0,
                killed, 0, occupy && combat.movementRestoreAfterKill > 0 ? 1 : 0).Remaining;
        var survivor = actor with { Hp = hp, Movement = movement };
        areas[source.Id] = source with { Units = Slots(source.Units.Where(u => u.Key != actor.Key)) };
        if (hp > 0 && !occupy)
        {
            var destination = areas[origin.Id];
            areas[origin.Id] = destination with { Units = Slots(destination.Units.Prepend(survivor)) };
        }
        var defenders = killed ? target.Units.Skip(1) : target.Units.Select((u, slot) => slot == 0 ? u with { Hp = targetHp } : u);
        areas[target.Id] = target with { Units = Slots(defenders) };
        if (occupy)
            areas[target.Id] = areas[target.Id] with
            {
                Owner = board.Country, Alliance = board.Alliance, Units = Slots([survivor])
            };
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
            orders.Add(new(AiAction.Move, shot.Source, shot.FirstStep, actor.Key, shot.Origin));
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
            HasFocus(parent) ? parent.Focus : shot.Target);
    }
}
