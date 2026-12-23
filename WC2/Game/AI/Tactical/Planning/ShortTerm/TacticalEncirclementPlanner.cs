namespace WC2.AI;

/// <summary>Small coordinated ring completion. Score the whole deployment, not
/// just the first low-value step. Execution still validates every actual route.</summary>
internal static class TacticalEncirclementPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, int[] members, double[] pressure)
    {
        var board = rules.Snapshot;
        foreach (int id in members.SelectMany(n => board.Areas[n].Neighbors).Distinct().Order())
        {
            var target = rules.ReadArea(id);
            if (!rules.Hostile(target) || target.Units.Length == 0 || target.Busy) continue;
            rules.Reads?.Ring(board, id);
            var gaps = target.Neighbors.Select(rules.ReadArea)
                .Where(a => !EncirclementRules.Evaluate(target.Alliance,
                    [new(a.Owner < 0 ? null : a.Alliance, a.Units.Length > 0, a.Spectator)]).Encircled).ToArray();
            if (gaps.Length is 0 or > 6) continue;
            var actors = members.Concat(target.Neighbors)
                .Concat(target.Neighbors.SelectMany(n => board.Areas[n].Neighbors)).Distinct()
                .Select(rules.ReadArea).Where(a => a.Owner == board.Country && !a.Busy)
                .SelectMany(a => a.Units.Where(u => u.Active && u.Movement > 0)
                    .Select(u => (Area: a, Unit: u))).OrderByDescending(p => p.Unit.Movement)
                .ThenByDescending(p => TacticalUnitStrength.Evaluate(p.Unit).Power)
                .ThenBy(p => p.Unit.Key).Take(12).ToArray();
            var options = gaps.Select(gap => (Gap: gap, Options: actors.Where(p =>
                    // Never open another hole or strip a valuable last guard.
                    !(p.Area.Units.Length == 1 && (target.Neighbors.Contains(p.Area.Id)
                        || !p.Area.Sea && p.Area.StrategicValue >= board.Policy.GarrisonValueThreshold))
                    && !(gap.Sea && !p.Area.Sea && !p.Unit.Definition.IsNavy())
                    && pressure[gap.Id] < p.Unit.Hp * 2)
                .Select(p => (p.Area, p.Unit, Routes: rules.Reachable(p.Area, p.Unit)))
                .Where(p => p.Routes.ContainsKey(gap.Id) && p.Area.Id != gap.Id)
                .OrderByDescending(p => p.Routes[gap.Id].Remaining).ThenBy(p => p.Unit.Key).ToArray()))
                .OrderBy(p => p.Options.Length).ThenBy(p => p.Gap.Id).ToArray();
            if (rules.Exhausted) yield break;
            if (options.Any(p => p.Options.Length == 0)) continue;
            var areas = (TacticalArea[])board.Areas.Clone();
            var used = new HashSet<long>();
            var orders = new List<TacticalCommand>();
            double exposure = 0;
            TacticalProposal first = null;
            if (!Place(0)) continue;
            var changed = orders.SelectMany(c => new[] { c.Source, c.Destination }).ToArray();
            double gain = TacticalEncirclement.Change(board, areas, changed);
            double score = TacticalPreferences.RingDeploymentValue(gain, exposure, target.StrategicValue);
            if (gain >= 20 && score > 0)
                yield return first with { Score = score, Sequence = new(orders), EncirclementTarget = target.Id };

            bool Place(int index)
            {
                if (!rules.TryWork()) return false;
                if (index == options.Length)
                    return EncirclementRules.Evaluate(target.Alliance, target.Neighbors.Select(n =>
                    {
                        var neighbor = areas[n];
                        return new EncirclementNeighbor(neighbor.Owner < 0 ? null : neighbor.Alliance,
                            neighbor.Units.Length > 0, neighbor.Spectator);
                    })).Encircled;
                var gap = options[index];
                foreach (var choice in gap.Options)
                {
                    if (used.Contains(choice.Unit.Key)
                        || !areas[choice.Area.Id].Units.Any(u => u.Key == choice.Unit.Key)
                        || areas[choice.Area.Id].Units.Length <= 1 && (target.Neighbors.Contains(choice.Area.Id)
                            || !choice.Area.Sea && choice.Area.StrategicValue >= board.Policy.GarrisonValueThreshold)) continue;
                    var projected = rules.Project(board with { Areas = areas });
                    var reachable = projected.Reachable(areas[choice.Area.Id], choice.Unit);
                    if (projected.Exhausted) return false;
                    if (!reachable.TryGetValue(gap.Gap.Id, out var route)) continue;
                    var savedAreas = (TacticalArea[])areas.Clone();
                    var savedFirst = first;
                    double savedExposure = exposure;
                    used.Add(choice.Unit.Key);
                    areas[choice.Area.Id] = areas[choice.Area.Id] with
                        { Units = areas[choice.Area.Id].Units.Where(u => u.Key != choice.Unit.Key).ToArray() };
                    var destination = areas[gap.Gap.Id];
                    areas[gap.Gap.Id] = destination with { Owner = board.Country, Alliance = board.Alliance,
                        Units = destination.Units.Append(choice.Unit with { Movement = route.Remaining }).ToArray() };
                    orders.Add(new(AiAction.Move, choice.Area.Id, route.First, choice.Unit.Key, gap.Gap.Id));
                    first ??= new(AiAction.Move, choice.Area.Id, route.First, choice.Unit.Slot, choice.Unit.Key,
                        0, "coordinated encirclement", Destination: gap.Gap.Id);
                    exposure += Math.Min(25, pressure[gap.Gap.Id] * .1)
                        + (choice.Unit.Movement - route.Remaining) * 2;
                    if (Place(index + 1)) return true;
                    areas = savedAreas; first = savedFirst; exposure = savedExposure;
                    orders.RemoveAt(orders.Count - 1); used.Remove(choice.Unit.Key);
                }
                return false;
            }
        }
    }
}
