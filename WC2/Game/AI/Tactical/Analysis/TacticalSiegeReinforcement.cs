namespace WC2.AI;

/// <summary>A capability demand, independent of draft/upgrade/card IDs. A
/// profitable flank exchange counts as an available attack. Spent current AP
/// alone is not evidence that the formation cannot attack next turn.</summary>
internal sealed class TacticalSiegeReinforcement(TacticalSnapshot board, CancellationToken token, TacticalReadSet reads = null)
{
    private readonly TacticalRules rules = new(board, token, board.Policy.SiegeRecruitPlanningNodes, reads: reads);

    internal double Demand(int source, TacticalArea[] neighborhood, TacticalArea[] enemies)
    {
        if (!board.AdaptivePlanning || enemies.Length == 0) return 0;
        var operation = board.Operational?.ForArea(source);
        if (operation != null && (operation.Goal != StrategicGoal.Capture || operation.Approach == StrategicApproach.Hold)) return 0;
        bool persistentNeed = operation?.NeedsSiegeReinforcement == true;
        if (!persistentNeed && !enemies.Any(a => a.StrategicValue >= board.Policy.GarrisonValueThreshold
            || a.Units.Sum(u => u.Hp) >= board.Policy.GarrisonValueThreshold)) return 0;
        var scope = neighborhood.Select(a => a.Id).ToHashSet();
        var forces = neighborhood.Where(a => rules.Friendly(a) && !a.Busy)
            .SelectMany(a => a.Units.Where(u => u.Hp > 0).Select(u => (Area: a, Unit: u)))
            .OrderByDescending(p => TacticalUnitStrength.EvaluatePower(p.Unit)).ThenBy(p => p.Unit.Key).ToArray();
        if (forces.Length == 0) return persistentNeed ? 1 : 0;
        foreach (var (area, unit) in forces)
        {
            if (!rules.TryWork()) return persistentNeed ? 1 : 0;
            var ready = unit with { Active = true, Movement = TacticalUnitStrength.MaximumMovement(unit) };
            foreach (var route in rules.Reachable(area, ready, within: scope))
            {
                if (!ActionMovementRules.CanAttack(ready.Definition.combat.attack, route.Value.Remaining)) continue;
                var origin = rules.ReadArea(route.Key);
                foreach (var target in enemies)
                {
                    if (!rules.CanTarget(origin.Id, ready, target.Id)) continue;
                    var forecast = rules.Forecast(origin, target, ready, target.Units[0]);
                    if (forecast.Damage <= 0) continue;
                    double exchange = TacticalPreferences.HitValue(board.Policy, target, ready, forecast, default, 0, 0, false,
                        ActionMovementRules.ExhaustsNormalAttack(target.Installation, ready.Definition.combat.traits));
                    if (exchange > 0) return 0;
                }
            }
            if (rules.Exhausted) return persistentNeed ? 1 : 0;
        }
        return 1;
    }
}
