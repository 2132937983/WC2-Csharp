namespace WC2.AI;

/// <summary>Siege-only relief: create a bounded rear vacancy, withdraw a wounded
/// front unit, then bring a healthy reserve into the freed slot. No teleporting.</summary>
internal static class TacticalSiegeRelief
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalRules rules, int[] members)
    {
        var board = rules.Snapshot;
        foreach (int id in members.SelectMany(n => board.Areas[n].Neighbors).Distinct().Order())
        {
            var target = rules.ReadArea(id);
            if (target.StrategicValue < board.Policy.GarrisonValueThreshold || !rules.Siege(target).Overwhelming) continue;
            foreach (int frontId in target.Neighbors)
            {
                var front = rules.ReadArea(frontId);
                if (front.Owner != board.Country || front.Sea || front.Busy) continue;
                foreach (var wounded in front.Units.Where(u => u.Active && u.Movement > 0 && u.Hp < u.MaxHp * .4)
                    .OrderBy(u => u.Hp))
                foreach (int rearId in front.Neighbors)
                {
                    var rear = rules.ReadArea(rearId);
                    if (rear.Owner != board.Country || rear.Sea || rear.Busy
                        || TacticalPositioning.ContactEnemies(rules, rear).Length > 0) continue;
                    foreach (var elite in rear.Units.Where(u => u.Active && u.Movement > 0 && u.Hp >= u.MaxHp * .6
                        && TacticalUnitStrength.EvaluatePower(u) > TacticalUnitStrength.EvaluatePower(wounded)))
                    {
                        if (!rules.TryWork()) yield break;
                        var areas = (TacticalArea[])board.Areas.Clone();
                        var orders = new List<TacticalCommand>();
                        var protectedUnits = new HashSet<int> { wounded.Key, elite.Key };
                        var visiting = new HashSet<int>();
                        if (!MakeRoom(rearId, wounded, 2) || !Move(frontId, rearId, wounded.Key)
                            || !Move(rearId, frontId, elite.Key)) continue;
                        var first = orders[0];
                        var firstUnit = board.Areas[first.Source].Units.Single(u => u.Key == first.UnitKey);
                        yield return new(AiAction.Move, first.Source, first.Target, firstUnit.Slot, first.UnitKey,
                            55 + Math.Min(70, TacticalUnitStrength.EvaluatePower(elite)
                                - TacticalUnitStrength.EvaluatePower(wounded)) + Math.Min(30, target.StrategicValue * .1),
                            "siege relief with rear vacancy", Destination: first.Destination, Sequence: new(orders));
                        break;

                        bool Move(int from, int to, int key)
                        {
                            if (!rules.TryWork()) return false;
                            var source = areas[from];
                            var unit = source.Units.FirstOrDefault(u => u.Key == key);
                            var destination = areas[to];
                            if (unit == null || !unit.Active || unit.Movement <= 0 || !source.Neighbors.Contains(to)
                                || source.Owner != board.Country || destination.Owner != board.Country
                                || source.Sea || destination.Sea || source.Busy || destination.Busy
                                || !rules.Project(board with { Areas = areas }).CanEnter(destination, unit, board.Country, board.Alliance)) return false;
                            areas[from] = source with { Units = source.Units.Where(u => u.Key != key).ToArray() };
                            areas[to] = destination with { Units = destination.Units.Append(unit with { Movement = unit.Movement - 1 }).ToArray() };
                            orders.Add(new(AiAction.Move, from, to, key, to));
                            return true;
                        }

                        bool MakeRoom(int destination, TacticalUnit incoming, int depth)
                        {
                            if (!rules.TryWork()) return false;
                            if (rules.Project(board with { Areas = areas }).CanEnter(areas[destination], incoming, board.Country, board.Alliance)) return true;
                            if (depth == 0 || !visiting.Add(destination)) return false;
                            foreach (var resident in areas[destination].Units.Where(u => u.Active && u.Movement > 0
                                && !protectedUnits.Contains(u.Key)).OrderBy(u => u.Hp))
                            foreach (int parking in areas[destination].Neighbors)
                            {
                                var place = areas[parking];
                                if (visiting.Contains(parking) || place.Owner != board.Country || place.Sea || place.Busy
                                    || TacticalPositioning.ContactEnemies(rules, place).Length > 0) continue;
                                var saved = (TacticalArea[])areas.Clone(); int count = orders.Count;
                                if (MakeRoom(parking, resident, depth - 1) && Move(destination, parking, resident.Key))
                                { visiting.Remove(destination); return true; }
                                areas = saved; orders.RemoveRange(count, orders.Count - count);
                            }
                            visiting.Remove(destination);
                            return false;
                        }
                    }
                }
            }
        }
    }
}
