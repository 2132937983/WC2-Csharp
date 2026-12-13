namespace WC2.AI;

internal sealed record TacticalMission(double Assault, double Expansion, double Defence, double Encirclement,
    IReadOnlySet<int> Neighborhood, TacticalArea[] Enemies, double Harvest = 0, double FrontlineDeficit = 0);

internal readonly record struct TacticalCapability(double Output, double CounterLoss, double Incoming,
    double Durability, double Expansion, double Encirclement);

/// <summary>Task demand -> marginal capability value. No card names, faction
/// names or fixed army classes: any acquisition mechanism can submit a recruit
/// or a set of improved unit states to this evaluator. Each worker owns its caches.</summary>
internal sealed class TacticalProcurement
{
    private readonly TacticalSnapshot board;
    private readonly double[] pressure;
    private readonly TacticalRules rules;
    private readonly TacticalOverseasSupport overseas;
    private readonly Dictionary<int, TacticalMission> missions = new();
    private readonly Dictionary<(int Area, TacticalUnit Unit), TacticalCapability> capabilities = new();
    private readonly Dictionary<(int Area, bool Navy, bool Carrier, int Movement),
        Dictionary<int, (int Remaining, int First)>> routes = new();

    internal TacticalProcurement(TacticalSnapshot board, double[] pressure, CancellationToken token,
        TacticalReadSet reads = null)
    {
        this.board = board;
        this.pressure = pressure;
        rules = new(board, token, board.Policy.PlanningNodes, reads: reads);
        overseas = new(board, token);
    }

    internal TacticalMission Mission(TacticalArea area)
    {
        if (missions.TryGetValue(area.Id, out var saved)) return saved;
        var local = rules.Distances(area.Id, 2, coastalRings: true).Select(p => rules.ReadArea(p.Id)).ToArray();
        var enemies = local.Where(a => rules.Hostile(a) && a.Units.Length > 0).ToArray();
        double hostile = enemies.Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower));
        double friendly = local.Where(rules.Friendly)
            .Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower) * TacticalCoalition.Weight(board, a));
        int empty = local.Count(a => a.Id != area.Id && a.Sea == area.Sea && !a.Spectator
            && a.Units.Length == 0 && (a.Owner < 0 || rules.Hostile(a)));
        double defence = enemies.Length == 0 ? 0 : Math.Clamp(
            pressure[area.Id] / Math.Max(50, area.Units.Sum(u => u.Hp))
            + Math.Max(0, hostile - friendly) / Math.Max(50, hostile), 0, 2);
        double assault = enemies.Length == 0 ? 0 : Math.Clamp(enemies.Max(a =>
            .35 + a.StrategicValue / (double)board.Policy.GarrisonValueThreshold * .35
                + a.Units.Sum(u => u.Hp) / 400d), .35, 2);
        double expansion = empty / Math.Max(1d, empty + enemies.Length * 2) * (1 - Math.Min(.8, defence * .35));
        double ring = 0;
        foreach (var target in enemies)
        {
            var state = EncirclementRules.Evaluate(target.Alliance, target.Neighbors.Select(id =>
            {
                var neighbor = rules.ReadArea(id);
                return new EncirclementNeighbor(neighbor.Owner < 0 ? null : neighbor.Alliance,
                    neighbor.Units.Length > 0, neighbor.Spectator);
            }));
            if (!state.Encircled) ring = Math.Max(ring, state.Progress * state.Progress);
        }
        double harvest = 0;
        if (board.PostAttackPlanning && enemies.Length > 0)
        {
            int present = local.Where(a => a.Owner == board.Country && !a.Busy)
                .Sum(a => a.Units.Count(u => u.Definition.combat.movementRestoreAfterKill > 0
                    && !TacticalTransportPlanner.PassengerAtSea(a, u) && u.Hp >= u.MaxHp * .25
                    && enemies.Any(e => rules.Targets(a.Id, u).Contains(e.Id)
                        || rules.Reachable(a, u, nextTurn: true).Any(p => p.Value.Remaining > 0
                            && rules.Targets(p.Key, u).Contains(e.Id)))));
            if (!rules.Exhausted)
            {
                double probability = HarvestProbability(enemies.Sum(a => a.Units.Length), present, board.Policy);
                if (HarvestRoll(board.Country, board.Turn, present) < probability) harvest = 1;
            }
        }
        double frontlineDeficit = board.PostAttackPlanning && hostile > 0 && !area.Sea
            ? Math.Max(0, hostile * board.Policy.AdvanceStrengthRatio - friendly) : 0;
        var result = new TacticalMission(assault, expansion, defence, ring,
            local.Select(a => a.Id).ToHashSet(), enemies, harvest, frontlineDeficit);
        missions[area.Id] = result;
        return result;
    }

    /// <summary>Successive harvesters require 5,6,7,... additional enemy units by
    /// default: cumulative guarantees are 5,11,18,... . Between guarantees the
    /// next role is requested with linearly interpolated probability.</summary>
    internal static double HarvestProbability(int enemyUnits, int present, AiPolicy policy)
    {
        double covered = present * (double)policy.RecruitHarvestEnemiesPerUnit
            + policy.RecruitHarvestEnemyIncrement * (double)present * (present - 1) / 2;
        double nextGroup = policy.RecruitHarvestEnemiesPerUnit
            + (double)present * policy.RecruitHarvestEnemyIncrement;
        return Math.Clamp((enemyUnits - covered) / nextGroup, 0, 1);
    }

    /// <summary>Stable per country, turn and role ordinal, including save/load.
    /// Revision and recruiting tile are excluded so replanning or comparing
    /// several factories cannot repeatedly roll the same role until it succeeds.</summary>
    internal static double HarvestRoll(int country, int turn, int present)
    {
        unchecked
        {
            uint sample = (uint)country * 0x9e3779b9u ^ (uint)turn * 0x85ebca6bu
                ^ (uint)present * 0xc2b2ae35u ^ 0x72656170u;
            sample ^= sample >> 16;
            sample *= 0x7feb352du;
            sample ^= sample >> 15;
            sample *= 0x846ca68bu;
            sample ^= sample >> 16;
            return sample / 4294967296d;
        }
    }

    internal TacticalCapability Capability(TacticalArea source, TacticalUnit unit)
    {
        if (capabilities.TryGetValue((source.Id, unit), out var saved)) return saved;
        var mission = Mission(source);
        var mobile = unit with { Movement = TacticalUnitStrength.MaximumMovement(unit) };
        var routeKey = (source.Id, unit.Definition.IsNavy(), (unit.Cards & (1 << (int)CARRIER)) != 0, mobile.Movement);
        if (!routes.TryGetValue(routeKey, out var origins))
        {
            origins = rules.Reachable(source, mobile, within: mission.Neighborhood);
            if (!rules.Exhausted) routes[routeKey] = origins;
        }
        double output = 0, counterLoss = 0, incoming = 0, expansion = 0, ring = 0;
        foreach (var (id, route) in origins)
        {
            var origin = rules.ReadArea(id);
            if (id != source.Id && !(origin.Sea && !source.Sea && !unit.Definition.IsNavy()))
            {
                if (origin.Owner < 0 || rules.Hostile(origin))
                    expansion += 1 + Math.Min(2, origin.StrategicValue / 100d);
                if (mission.Encirclement > 0 && mission.Enemies.Any(e => e.Neighbors.Contains(id)))
                    ring = Math.Max(ring, TacticalEncirclement.MoveValue(board, source, origin, unit, rules.Reads));
            }
            if (route.Remaining <= 0) continue;
            var targets = rules.Targets(id, unit);
            foreach (var target in mission.Enemies)
            {
                if (!targets.Contains(target.Id)) continue;
                var forecast = rules.Forecast(origin, target, unit, target.Units[0]);
                double value = forecast.Damage / Math.Max(1, target.Units[0].MaxHp) * target.Units[0].Value
                    + forecast.KillChance * 20;
                value *= 1 + Math.Min(1, target.StrategicValue / (double)board.Policy.GarrisonValueThreshold) * .3;
                if (value > output || value == output && forecast.Counter < counterLoss)
                {
                    output = value;
                    counterLoss = forecast.Counter;
                }
            }
        }
        foreach (var enemy in mission.Enemies)
        {
            foreach (var attacker in enemy.Units)
            {
                if (!rules.Targets(enemy.Id, attacker).Contains(source.Id)) continue;
                incoming = Math.Max(incoming, rules.Forecast(enemy, source, attacker, unit).Damage);
            }
        }
        var result = new TacticalCapability(output, counterLoss, incoming,
            TacticalUnitStrength.Evaluate(unit).Durability,
            Math.Min(6, expansion), Math.Max(0, ring));
        capabilities[(source.Id, unit)] = result;
        return result;
    }

    /// <summary>Gross capability value; affordability, national reserves and
    /// acquisition cost are applied by the existing budget layer exactly once.</summary>
    internal double RecruitValue(TacticalCard acquisition)
    {
        var area = board.Areas[acquisition.Area];
        if (acquisition.Recruit is not { } unit)
            return Math.Min(acquisition.Power * .4, pressure[area.Id] * 1.5 + 55)
                + TacticalFrontline.RecruitBonus(board, area);
        var mission = Mission(area);
        var ability = Capability(area, unit);
        double cost = Math.Max(0, acquisition.Money + acquisition.Industry * 2d);
        double efficiency = 150 / (150 + cost);
        double defence = Math.Min(120, ability.Durability * .3
            + unit.Hp / Math.Max(5, ability.Incoming) * 10) * efficiency;
        double assault = Math.Max(0, ability.Output * 1.25 + ability.Durability * .08 - ability.CounterLoss * .45);
        double expansion = (ability.Expansion * 14 + (ability.Expansion > 0
            ? TacticalUnitStrength.MaximumMovement(unit) * 6 : 0)) * efficiency;
        // Very small idle value: quiet regions do not buy endless powerful
        // troops solely because their printed HP/attack is large.
        return TacticalFrontline.RecruitBonus(board, area) + 5 + overseas.RecruitBonus(area, unit)
            + board.Policy.RecruitAssaultWeight * mission.Assault * assault
            + board.Policy.RecruitDefenceWeight * mission.Defence * defence
            + board.Policy.RecruitExpansionWeight * mission.Expansion * expansion
            + board.Policy.RecruitEncirclementWeight * mission.Encirclement * Math.Min(100, ability.Encirclement)
            // A stalled front needs enough real strength to cross the formation
            // threshold, even if this new unit cannot fire on its birth tile.
            + (mission.FrontlineDeficit > 0 && !unit.Definition.IsNavy()
                ? Math.Min(100, Math.Min(mission.FrontlineDeficit, TacticalUnitStrength.EvaluatePower(unit)) * .8)
                    * efficiency : 0)
            + (unit.Definition.combat.movementRestoreAfterKill > 0 && ability.Output > 0
                ? board.Policy.RecruitHarvestWeight * mission.Harvest
                    * Math.Min(90, 20 + ability.Output * .6 + ability.Durability * .08)
                    * Math.Clamp(1 - ability.CounterLoss / Math.Max(1, unit.Hp), 0, 1) : 0);
    }

    internal double ImprovementValue(TacticalArea area, TacticalImprovement improvement)
    {
        if (improvement == null) return 0;
        var mission = Mission(area);
        double fighting = Math.Min(2, mission.Assault + mission.Defence);
        double value = 0;
        foreach (var after in improvement.Units)
        {
            var before = area.Units.FirstOrDefault(u => u.Key == after.Key);
            if (before == null) continue;
            var oldAbility = Capability(area, before);
            var newAbility = Capability(area, after);
            double healing = Math.Max(0, after.Hp - before.Hp) * before.Value / Math.Max(1, before.MaxHp);
            double offence = Math.Max(0, newAbility.Output - oldAbility.Output);
            double mitigation = Math.Max(0, oldAbility.Incoming - newAbility.Incoming)
                + Math.Max(0, oldAbility.CounterLoss - newAbility.CounterLoss);
            double durability = Math.Max(0, newAbility.Durability - oldAbility.Durability);
            // Harvesters can reuse attack and protection gains across several
            // engagements. Reward actual marginal benefits, not the card name:
            // upgrades/commanders granting the same stats follow this policy too.
            // Output already checks real local reachability and legal targets;
            // quiet rear units therefore receive no role-only purchase reward.
            double harvestPriority = board.PostAttackPlanning && fighting > 0
                && oldAbility.Output > 0 && before.Hp > 0
                && before.Definition.combat.movementRestoreAfterKill > 0 ? 1.75 : 1;
            // Promotion restores/increases HP as well as stats. Prefer promoting
            // a fighting harvester without giving ordinary supply cards that
            // same role bonus or inventing value for an ineffective promotion.
            double promotionPriority = after.Level > before.Level ? harvestPriority : 1;
            value += promotionPriority * healing * (.2 + fighting * .5)
                + harvestPriority * (offence * (.1 + mission.Assault * 1.4 + mission.Defence * .3)
                    + mitigation * (.1 + mission.Assault * .8 + mission.Defence * 1.8)
                    + durability * (.01 + mission.Assault * .08 + mission.Defence * .15))
                + Math.Max(0, after.Recovery - before.Recovery) * fighting * 3;
        }
        return value;
    }

    internal double EnhancementValue(TacticalCard acquisition)
    {
        var area = board.Areas[acquisition.Area];
        if (acquisition.Improvement != null) return ImprovementValue(area, acquisition.Improvement);
        // Old detached fixtures may describe a heal without resolved states.
        if (acquisition.Healing <= 0) return 0;
        var unit = area.Units.ElementAtOrDefault(acquisition.Slot);
        return unit == null ? 0 : ImprovementValue(area, new([unit with
            { Hp = Math.Min(unit.MaxHp, unit.Hp + acquisition.Healing) }]));
    }
}
