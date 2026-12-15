namespace WC2.AI;

internal sealed record TacticalMission(double Assault, double Expansion, double Defence, double Encirclement,
    IReadOnlySet<int> Neighborhood, TacticalArea[] Enemies, double Harvest = 0, double FrontlineDeficit = 0,
    TacticalHarvestScope HarvestScope = null, double HarvestEnemyPower = 0, double SiegeReinforcementNeed = 0);

internal sealed record TacticalHarvestScope(IReadOnlySet<int> Areas, TacticalArea[] Enemies);

internal readonly record struct TacticalCapability(double Output, double CounterLoss, double Incoming,
    double Durability, double Expansion, double Encirclement, double AttackContinuity = 0);

/// <summary>Task demand -> marginal capability value. No card names, faction
/// names or fixed army classes: any acquisition mechanism can submit a recruit
/// or a set of improved unit states to this evaluator. Each worker owns its caches.</summary>
internal sealed partial class TacticalProcurement
{
    private readonly TacticalSnapshot board;
    private readonly double[] pressure;
    private readonly TacticalRules rules;
    private readonly TacticalOverseasSupport overseas;
    private readonly TacticalSiegeReinforcement siegeReinforcement;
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
        siegeReinforcement = new(board, token, reads);
    }

    internal TacticalMission Mission(TacticalArea area)
    {
        if (missions.TryGetValue(area.Id, out var saved)) return saved;
        var local = rules.Distances(area.Id, 2, coastalRings: true).Select(p => rules.ReadArea(p.Id)).ToArray();
        var enemies = local.Where(a => rules.Hostile(a) && a.Units.Length > 0).ToArray();
        double hostile = enemies.Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower));
        double friendly = local.Where(rules.Friendly)
            .Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower) * TacticalCoalition.WeightAgainst(board, a, enemies.Select(e => e.Id)));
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
        TacticalHarvestScope harvestScope = null;
        if (board.PersistentPlanning)
        {
            var region = rules.Distances(area.Id, board.Policy.RecruitHarvestRadius, coastalRings: true)
                .Select(p => rules.ReadArea(p.Id)).Where(a => !a.Spectator).ToArray();
            harvestScope = new(region.Select(a => a.Id).ToHashSet(), region.Where(a => rules.Hostile(a)
                && a.Units.Any(u => u.Hp > 0)).ToArray());
            if (!rules.Exhausted && harvestScope.Enemies.Length > 0)
            {
                int present = region.Where(a => a.Owner == board.Country && !a.Busy).Sum(a => a.Units.Count(u =>
                    u.Definition.combat.movementRestoreAfterKill > 0 && !TacticalTransportPlanner.PassengerAtSea(a, u)
                    && u.Hp >= u.MaxHp * .25 && HarvestCapability(a, u, harvestScope).Output > 0));
                if (!rules.Exhausted && HarvestRoll(board.Country, board.Turn, present)
                    < HarvestProbability(harvestScope.Enemies.Sum(a => a.Units.Count(u => u.Hp > 0)), present, board.Policy)) harvest = 1;
            }
        }
        else if (board.PostAttackPlanning && enemies.Length > 0)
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
            local.Select(a => a.Id).ToHashSet(), enemies, harvest, frontlineDeficit, harvestScope,
            harvest > 0 ? (harvestScope?.Enemies ?? enemies).SelectMany(a => a.Units).Where(u => u.Hp > 0)
                .Select(TacticalUnitStrength.EvaluatePower).DefaultIfEmpty(0).Average() : 0,
            siegeReinforcement.Demand(area.Id, local, enemies));
        missions[area.Id] = result;
        return result;
    }

    /// <summary>Successive harvesters require 5,6,7,... additional enemy units by
    /// default: cumulative guarantees are 5,11,18,... . Between guarantees the
    /// next role is requested with linearly interpolated probability.</summary>
    internal static double HarvestProbability(int enemyUnits, int present, AiPolicy policy) =>
        TacticalPreferences.HarvestProbability(enemyUnits, present, policy);

    /// <summary>Stable per country, turn and role ordinal, including save/load.
    /// Revision and recruiting tile are excluded so replanning or comparing
    /// several factories cannot repeatedly roll the same role until it succeeds.</summary>
    internal static double HarvestRoll(int country, int turn, int present) =>
        TacticalPreferences.HarvestRoll(country, turn, present);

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
        double output = 0, counterLoss = 0, incoming = 0, expansion = 0, ring = 0, continuity = 0;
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
            if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, route.Remaining)) continue;
            var targets = rules.Targets(id, unit);
            foreach (var target in mission.Enemies)
            {
                if (!targets.Contains(target.Id)) continue;
                var forecast = rules.Forecast(origin, target, unit, target.Units[0]);
                double value = TacticalPreferences.DamageCapability(target.Units[0], forecast);
                value *= 1 + Math.Min(1, target.StrategicValue / (double)board.Policy.GarrisonValueThreshold) * .3;
                int after = ActionMovementRules.AfterAttack(unit.Definition.combat.attack, unit.Definition.combat.traits,
                    target.Installation, route.Remaining);
                double followup = board.PostAttackPlanning && ActionMovementRules.CanAttack(unit.Definition.combat.attack, after)
                    ? value * Math.Min(1, after / (double)Math.Max(1, mobile.Movement)) : 0;
                double effective = value + followup * board.Policy.RecruitAttackContinuityWeight;
                double bestEffective = output + continuity * board.Policy.RecruitAttackContinuityWeight;
                if (effective > bestEffective || effective == bestEffective && forecast.Counter < counterLoss)
                {
                    output = value;
                    counterLoss = forecast.Counter;
                    continuity = followup;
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
            Math.Min(6, expansion), Math.Max(0, ring), continuity);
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
        var harvestAbility = board.PersistentPlanning && mission.Harvest > 0
            && unit.Definition.combat.movementRestoreAfterKill > 0 ? HarvestCapability(area, unit, mission.HarvestScope) : ability;
        double contextBonus = TacticalFrontline.RecruitBonus(board, area) + 5 + overseas.RecruitBonus(area, unit)
            + LandingRecruitValue(acquisition) + (board.Operational?.RecruitBonus(area.Id, unit) ?? 0);
        return TacticalPreferences.RecruitValue(board.Policy, acquisition, mission, ability, harvestAbility, contextBonus);
    }

    internal double ImprovementValue(TacticalArea area, TacticalImprovement improvement)
    {
        if (improvement == null) return 0;
        var mission = Mission(area);
        double value = 0;
        foreach (var after in improvement.Units)
        {
            var before = area.Units.FirstOrDefault(u => u.Key == after.Key);
            if (before == null) continue;
            var oldAbility = Capability(area, before);
            var newAbility = Capability(area, after);
            value += TacticalPreferences.ImprovementValue(board.PostAttackPlanning, mission,
                before, after, oldAbility, newAbility, board.Policy);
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
