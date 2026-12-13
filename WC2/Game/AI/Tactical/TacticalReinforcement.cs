namespace WC2.AI;

/// <summary>Demand gradient over owned, enabled territory. High fighting strength,
/// including commander bonuses, makes a unit more useful as mobile reinforcement.
/// No commander is permanently pinned to a quiet sector.</summary>
internal static class TacticalReinforcement
{
    internal static double[] Build(TacticalSnapshot board, double[] pressure, CancellationToken token)
    {
        var demand = new double[board.Areas.Length];
        var queue = new PriorityQueue<int, double>();
        foreach (var coast in board.Maritime?.Coasts ?? new Dictionary<int, int>())
        {
            double need = 50 - Math.Min(30, coast.Value * 2);
            demand[coast.Key] = need;
            queue.Enqueue(coast.Key, -need);
        }
        foreach (var area in board.Areas.Where(a => a.Enabled && a.Owner == board.Country))
        {
            token.ThrowIfCancellationRequested();
            bool front = area.Neighbors.Any(n => board.Areas[n].Owner >= 0
                && board.Areas[n].Alliance != board.Alliance && board.Areas[n].Alliance != (int)NEUTRAL);
            if (!front) continue;
            double defence = area.Units.Sum(TacticalCombatPlanner.Strength);
            double need = 10 + Math.Min(25, Math.Sqrt(Math.Max(0, pressure[area.Id] - defence * .5)) * 3);
            if (need <= demand[area.Id]) continue;
            demand[area.Id] = need;
            queue.Enqueue(area.Id, -need);
        }
        while (queue.TryDequeue(out int id, out double priority))
        {
            token.ThrowIfCancellationRequested();
            if (demand[id] != -priority) continue;
            foreach (int next in board.Areas[id].Neighbors)
            {
                var area = board.Areas[next];
                // A sea crossing consumes the rest of movement; do not route land
                // reserves through water just because two fronts touch by sea.
                if (!area.Enabled || area.Owner != board.Country || area.Sea != board.Areas[id].Sea) continue;
                double need = demand[id] - 3;
                if (need <= demand[next]) continue;
                demand[next] = need;
                queue.Enqueue(next, -need);
            }
        }
        return demand;
    }

    internal static double Gain(TacticalArea source, TacticalArea destination, TacticalUnit unit,
        double[] demand, double[] pressure)
    {
        double combatWeight = Math.Clamp(TacticalCombatPlanner.Strength(unit) / 20, .5, 3);
        double gain = (demand[destination.Id] - demand[source.Id]) * combatWeight;
        // Sending a commander is allowed; stripping the last effective guard from
        // a threatened tile carries the same loss cost as doing it with any unit.
        if (source.Units.Length == 1 && pressure[source.Id] > 0)
            gain -= Math.Min(20, pressure[source.Id] * .25);
        return gain;
    }
}
