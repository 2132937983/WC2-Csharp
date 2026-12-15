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
        if (board.Operational != null)
            foreach (var area in board.Areas.Where(a => a.Enabled && a.Owner == board.Country))
            {
                double need = board.Operational.Demand[area.Id];
                if (need <= 0) continue;
                demand[area.Id] = need;
                queue.Enqueue(area.Id, -need);
            }
        foreach (var coast in board.Campaign?.AssemblyCoasts() ?? board.Maritime?.Coasts ?? new Dictionary<int, int>())
        {
            double need = TacticalPreferences.CoastalAssemblyDemand(coast.Value);
            demand[coast.Key] = need;
            queue.Enqueue(coast.Key, -need);
        }
        foreach (var area in board.Areas.Where(a => a.Enabled && a.Owner == board.Country))
        {
            token.ThrowIfCancellationRequested();
            bool front = area.Neighbors.Any(n => board.Areas[n].Owner >= 0
                && board.Areas[n].Alliance != board.Alliance);
            if (!front) continue;
            double defence = area.Units.Sum(TacticalCombatPlanner.Strength);
            double need = TacticalPreferences.FrontReinforcementDemand(pressure[area.Id], defence);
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
        double[] demand, double[] pressure) =>
        TacticalPreferences.ReinforcementGain(source, destination, unit, demand, pressure);
}
