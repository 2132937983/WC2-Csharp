namespace WC2.AI;

/// <summary>Local land protection by current survival and real counter range.
/// Prefer sorting an existing screen, or bringing nearby cover; deterministic
/// moves can carry the fragile member along. Combat plans keep their own order.</summary>
internal sealed class TacticalProtectionPlanner(TacticalSnapshot board, double[] pressure, CancellationToken token)
{
    private TacticalRules rules = new(board, token, Math.Max(1, board.Policy.ProtectionPlanningNodes / 2));
    private readonly Dictionary<int, (int Origin, TacticalUnit Unit)[]> threats = new();
    private readonly Dictionary<(int Area, TacticalUnit Unit), double> exposure = new();
    private bool Covers(TacticalUnit screen, TacticalUnit unit) => TacticalCoverGuard.Screen(screen, unit, board.Policy)
        && screen.Hp >= unit.Hp * board.Policy.ProtectionCoverRatio;
    private bool Reserved(TacticalUnit unit) => (board.GarrisonReserved ?? []).Contains(unit.Key);

    internal void BeginCoordination() => rules = new(board, token, Math.Max(1, board.Policy.ProtectionPlanningNodes / 2));

    private double Exposure(TacticalArea area, TacticalUnit unit)
    {
        if (exposure.TryGetValue((area.Id, unit), out double saved)) return saved;
        if (!threats.TryGetValue(area.Id, out var incoming))
        {
            var scope = rules.Distances(area.Id, 2).Select(p => p.Id).ToHashSet();
            var list = new List<(int Origin, TacticalUnit Unit)>();
            foreach (var enemy in scope.Order().Select(rules.ReadArea).Where(a => rules.Hostile(a) && !a.Busy))
            foreach (var attacker in enemy.Units)
            {
                if (!rules.TryWork()) return double.NaN;
                var ready = attacker with { Movement = TacticalUnitStrength.MaximumMovement(attacker), Active = true };
                int origin = ActionMovementRules.CanAttack(ready.Definition.combat.attack, ready.Movement)
                    && rules.CanTarget(enemy.Id, ready, area.Id) ? enemy.Id : rules.Reachable(enemy, ready, within: scope).Where(p =>
                        ActionMovementRules.CanAttack(ready.Definition.combat.attack, p.Value.Remaining)
                        && rules.CanTarget(p.Key, ready, area.Id)).Select(p => p.Key).FirstOrDefault(-1);
                if (origin >= 0) list.Add((origin, ready));
            }
            if (rules.Exhausted) return double.NaN;
            threats[area.Id] = incoming = list.ToArray();
        }
        double damage = 0;
        foreach (var threat in incoming)
        {
            if (!rules.TryWork()) return double.NaN;
            damage += rules.Forecast(rules.ReadArea(threat.Origin), area, threat.Unit, unit).Damage;
        }
        if (rules.Exhausted) return double.NaN;
        return exposure[(area.Id, unit)] = damage;
    }

    private double AtRisk(TacticalArea area, TacticalUnit unit)
    {
        double damage = Exposure(area, unit);
        return double.IsNaN(damage) ? 0 : Math.Clamp(damage / Math.Max(1, unit.Hp), 0, 1) * unit.Value;
    }

    /// <summary>Only the exposure left after existing cover needs another
    /// escort. Pooling current cover prevents reserving a second strong unit
    /// when one is already sufficient; no army class has a fixed escort quota.</summary>
    private double ResidualRisk(TacticalArea area, TacticalUnit unit, long excluding = -1, TacticalUnit additional = null)
    {
        var screens = area.Units.Where(u => u.Key != excluding && Covers(u, unit))
            .Concat(additional != null && additional.Key != excluding && Covers(additional, unit) ? [additional] : [])
            .DistinctBy(u => u.Key).ToArray();
        var front = screens.OrderByDescending(u => u.Hp).FirstOrDefault() ?? unit;
        double incoming = Exposure(area, front);
        if (double.IsNaN(incoming)) return 0;
        double uncovered = Math.Max(0, incoming - screens.Sum(u => u.Hp) * board.Policy.ProtectionExposureTolerance);
        return Math.Clamp(uncovered / Math.Max(1, unit.Hp), 0, 1) * unit.Value;
    }

    private double Opportunity(TacticalUnit unit) => TacticalUnitStrength.EvaluatePower(unit) * board.Policy.ProtectionOpportunityWeight;

    internal IEnumerable<TacticalProposal> Proposals()
    {
        if (!board.AdaptivePlanning || board.Policy.ProtectionValueWeight <= 0) yield break;
        foreach (var area in board.Areas.Where(a => a.Owner == board.Country && a.Enabled && !a.Sea && !a.Busy
            && pressure[a.Id] > 0).OrderByDescending(a => TacticalEscortPriority.Area(a, pressure[a.Id])))
        foreach (var fragile in area.Units.Where(u => TacticalCoverGuard.NeedsScreen(u, board.Policy)).OrderByDescending(u => TacticalEscortPriority.Need(u)))
        {
            if (!rules.TryWork()) yield break;
            // A local screen below the firing unit should be put back on top,
            // not replaced by importing an even larger unit from next door.
            double threatened = area.Units[0].Key == fragile.Key ? AtRisk(area, fragile) : ResidualRisk(area, fragile);
            if (threatened <= 0) continue;
            var screens = area.Neighbors.Prepend(area.Id).Distinct().Select(rules.ReadArea)
                .Where(a => a.Owner == board.Country && !a.Sea && !a.Busy)
                .SelectMany(a => a.Units.Where(u => Covers(u, fragile)).Select(u => (Area: a, Unit: u)))
                .OrderBy(p => p.Area.Id == area.Id ? 0 : 1)
                .ThenByDescending(p => p.Unit.Hp).ThenByDescending(p => p.Unit.Defence).ThenBy(p => p.Unit.Key);
            foreach (var (source, screen) in screens)
            {
                if (!rules.TryWork()) yield break;
                if (source.Id != area.Id && (!screen.Active || screen.Movement <= 0 || Reserved(screen)
                    || source.Units.Length <= 1 && source.StrategicValue >= board.Policy.GarrisonValueThreshold
                    || pressure[source.Id] > 0 && source.Units.Any(u => u.Key != screen.Key && TacticalCoverGuard.NeedsScreen(u, board.Policy)))) continue;
                var orders = new List<TacticalCommand>();
                if (source.Id != area.Id)
                {
                    if (!rules.CanEnter(area, screen, board.Country, board.Alliance)
                        || !rules.Reachable(source, screen).TryGetValue(area.Id, out var route)) continue;
                    orders.Add(new(AiAction.Move, source.Id, route.First, screen.Key, area.Id));
                }
                else if (screen.Slot == 0) continue;
                double saved = threatened - ResidualRisk(area, fragile, additional: screen);
                double score = (saved - AtRisk(area, screen) * .25
                    - (source.Id == area.Id ? 0 : Opportunity(screen))) * board.Policy.ProtectionValueWeight;
                if (score <= 0 || rules.Exhausted) continue;
                orders.Add(new(AiAction.Front, area.Id, area.Id, screen.Key));
                var first = orders[0];
                yield return new(first.Action, first.Source, first.Target, screen.Slot, screen.Key, score,
                    "protect a vulnerable unit with a durable local screen", Destination: first.Destination, Sequence: new(orders));
                break;
            }
        }
    }

    internal TacticalProposal Coordinate(TacticalProposal proposal)
    {
        if (!board.AdaptivePlanning || board.Policy.ProtectionValueWeight <= 0 || proposal.Action != AiAction.Move
            || proposal.Sequence?.Commands.Count > 1 || proposal.Card != null || rules.Exhausted) return proposal;
        var source = board.Areas[proposal.Source];
        int destination = proposal.Destination >= 0 ? proposal.Destination : proposal.Target;
        var target = board.Areas[destination];
        if (source.Sea || target.Sea || source.Owner != board.Country || source.Units.Length < 2
            || Math.Max(pressure[source.Id], pressure[destination]) <= 0) return proposal;
        var actor = source.Units.FirstOrDefault(u => u.Key == proposal.UnitKey);
        if (actor == null) return proposal;
        TacticalUnit fragile, screen;
        if (TacticalCoverGuard.NeedsScreen(actor, board.Policy))
        {
            fragile = actor;
            if (ResidualRisk(target, fragile) <= 0 || rules.Exhausted) return proposal;
            screen = source.Units.Where(u => Covers(u, fragile))
                .OrderBy(u => ResidualRisk(target, fragile, additional: u)).ThenBy(Opportunity)
                .ThenByDescending(u => u.Hp).FirstOrDefault();
            if (screen == null) return proposal;
        }
        else
        {
            screen = actor;
            fragile = source.Units.Where(u => TacticalCoverGuard.NeedsScreen(u, board.Policy) && Covers(screen, u))
                .OrderByDescending(u => TacticalEscortPriority.Need(u)).FirstOrDefault();
            if (fragile == null || ResidualRisk(source, fragile, excluding: screen.Key) <= 0 || rules.Exhausted) return proposal;
        }
        double risk = actor.Key == fragile.Key ? ResidualRisk(target, fragile)
            : ResidualRisk(source, fragile, excluding: screen.Key);
        if (risk <= 0 || rules.Exhausted) return proposal;
        TacticalProposal Unpaired() => proposal with { Score = proposal.Score
            - Math.Max(0, risk - Opportunity(screen)) * board.Policy.ProtectionValueWeight };
        if (!screen.Active || screen.Movement <= 0 || !fragile.Active || fragile.Movement <= 0 || Reserved(screen) || Reserved(fragile)
            || source.Units.Length <= 2 && source.StrategicValue >= board.Policy.GarrisonValueThreshold) return Unpaired();
        if (!rules.Reachable(source, screen).TryGetValue(destination, out var coverRoute)) return Unpaired();
        var areas = (TacticalArea[])board.Areas.Clone();
        areas[source.Id] = source with { Units = source.Units.Where(u => u.Key != screen.Key).ToArray() };
        areas[destination] = target with { Owner = board.Country, Alliance = board.Alliance, Units = target.Units.Append(screen).ToArray() };
        var projected = rules.Project(board with { Areas = areas });
        if (!projected.CanEnter(areas[destination], fragile, board.Country, board.Alliance)
            || !projected.Reachable(areas[source.Id], fragile).TryGetValue(destination, out var passengerRoute)
            || rules.Exhausted) return Unpaired();
        var orders = new TacticalCommand[] { new(AiAction.Move, source.Id, coverRoute.First, screen.Key, destination),
            new(AiAction.Move, source.Id, passengerRoute.First, fragile.Key, destination),
            new(AiAction.Front, destination, destination, screen.Key) };
        return proposal with { UnitKey = screen.Key, Slot = screen.Slot, Target = coverRoute.First, Destination = destination,
            Sequence = new(orders), Score = proposal.Score + risk * board.Policy.ProtectionValueWeight * .25,
            Reason = "move a durable screen and vulnerable land unit together" };
    }
}
