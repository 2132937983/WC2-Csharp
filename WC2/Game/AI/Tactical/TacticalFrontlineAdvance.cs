namespace WC2.AI;

/// <summary>Advance a locally superior formation into contact or one intervening
/// tile. Support must already cover the battle or be able to reach its assembly
/// tile; distant nominal strength is not a reason to send one unit forward.</summary>
internal sealed class TacticalFrontlineAdvance(TacticalRules rules)
{
    private readonly Dictionary<int, (TacticalArea Area, int Depth)[]> neighborhoods = new();

    private (TacticalArea Area, int Depth)[] Nearby(TacticalArea area)
    {
        if (neighborhoods.TryGetValue(area.Id, out var saved)) return saved;
        var result = rules.Distances(area.Id, 3, coastalRings: true)
            .Select(p => (rules.ReadArea(p.Id), p.Depth)).ToArray();
        if (!rules.Exhausted) neighborhoods[area.Id] = result;
        return result;
    }

    internal double Value(TacticalArea source, TacticalArea destination, TacticalUnit mover)
    {
        var board = rules.Snapshot;
        if (source.Sea || destination.Sea || source.Id == destination.Id
            || source.Units.Length == 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
            || TacticalPositioning.ContactEnemies(rules, source).Length > 0
            || TacticalPositioning.ContactRisk(rules, destination, mover) > 0) return 0;
        var local = Nearby(destination);
        var previous = Nearby(source);
        var targets = local.Where(p => p.Depth is > 0 and <= 2 && !p.Area.Sea
            && rules.Hostile(p.Area) && p.Area.Units.Length > 0
            && p.Depth < previous.Where(old => old.Area.Id == p.Area.Id)
                .Select(old => old.Depth).DefaultIfEmpty(4).First())
            .OrderBy(p => p.Depth).ThenBy(p => p.Area.Id).ToArray();
        if (rules.Exhausted || targets.Length == 0) return 0;
        var risk = TacticalOccupation.Assess(rules, source, destination, mover);
        if (!risk.Complete || risk.Damage >= (mover.Hp + destination.Units.Sum(u => u.Hp) * .4)
            * board.Policy.AdvanceLossTolerance) return 0;
        double best = 0;
        foreach (var (target, depth) in targets)
        {
            double friendly = TacticalUnitStrength.EvaluatePower(mover);
            int participants = 1;
            var support = board.PostAttackPlanning
                ? rules.Distances(target.Id, 2, coastalRings: true)
                    .Select(p => (Area: rules.ReadArea(p.Id), Depth: p.Depth)).ToArray()
                : local;
            foreach (var (area, distance) in support)
            {
                if (distance > 2 || !rules.Friendly(area) || area.Busy || area.Sea
                    || TacticalCoalition.Weight(board, area) <= 0) continue;
                var contacts = TacticalPositioning.ContactEnemies(rules, area);
                foreach (var unit in area.Units)
                {
                    if (unit.Key == mover.Key || unit.Definition.IsNavy()) continue;
                    if (!rules.TryWork()) return 0;
                    bool supports = TacticalCoalition.AvailableMovement(board, area, unit) > 0
                        && rules.Targets(area.Id, unit).Contains(target.Id);
                    bool joins = area.Owner == board.Country && (area.Id == destination.Id || unit.Active && unit.Movement > 0
                        && (area.Units.Length > 1 || area.StrategicValue < board.Policy.GarrisonValueThreshold)
                        && contacts.Length == 0 && rules.Reachable(area, unit).ContainsKey(destination.Id));
                    if (!supports && !joins) continue;
                    friendly += TacticalUnitStrength.EvaluatePower(unit) * TacticalCoalition.Weight(board, area);
                    participants++;
                }
            }
            double opposing = Math.Max(risk.Power, target.Units.Sum(TacticalUnitStrength.EvaluatePower));
            if (rules.Exhausted || participants < 2
                || friendly < Math.Max(1, opposing) * board.Policy.AdvanceStrengthRatio) continue;
            best = Math.Max(best, 35 + (3 - depth) * 12
                + Math.Min(20, (friendly / Math.Max(1, opposing) - board.Policy.AdvanceStrengthRatio) * 8));
        }
        return best;
    }
}
