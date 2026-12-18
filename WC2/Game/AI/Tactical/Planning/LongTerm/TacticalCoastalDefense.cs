namespace WC2.AI;

/// <summary>Pre-contact coastal defense only. Enemy sea formations already
/// adjoining our land are handled by ordinary combat and land defense.</summary>
internal static class TacticalCoastalDefense
{
    internal static AiOperation[] Plan(TacticalSnapshot board, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.Policy.CoastalDefensePreference <= 0 || board.Policy.CoastalDefenseMaxPlans == 0) return [];
        var rules = new TacticalRules(board, token, board.Policy.CoastalDefensePlanningNodes);
        var plans = new Dictionary<int, (AiOperation Operation, double Value)>();
        foreach (var wave in board.Areas.Where(a => a.Enabled && a.Sea && !a.Spectator && rules.Hostile(a) && a.Units.Length > 0
            && !a.Neighbors.Any(id => board.Areas[id].Enabled && !board.Areas[id].Sea && board.Areas[id].Owner == board.Country))
            .OrderByDescending(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower)).ThenBy(a => a.Id))
        {
            if (!rules.TryWork()) break;
            var queue = new Queue<(int Id, int Depth)>(); queue.Enqueue((wave.Id, 0));
            var seen = new HashSet<int> { wave.Id };
            while (queue.TryDequeue(out var node))
            {
                if (!rules.TryWork()) break;
                if (node.Depth > 0)
                    foreach (int coastId in board.Areas[node.Id].Neighbors)
                    {
                        var coast = board.Areas[coastId];
                        if (!coast.Enabled || coast.Sea || coast.Spectator || coast.Owner != board.Country) continue;
                        bool landingTransport = wave.Units.Any(u => u.Hp > 0 && !u.Definition.IsNavy());
                        double value = TacticalPreferences.ProtectedAreaValue(coast, board.Policy)
                            + wave.Units.Sum(TacticalUnitStrength.EvaluatePower)
                            + (landingTransport ? 80 : 0) - node.Depth * 8;
                        var previous = board.CampaignState?.Operations.FirstOrDefault(o => o.Kind == AiOperationKind.CoastalDefense
                            && o.Origin == coastId && o.ThreatArea == wave.Id);
                        var operation = new AiOperation(AiOperationKind.CoastalDefense, coastId, node.Id,
                            previous?.StartedTurn ?? board.Turn, board.Turn, node.Depth, (int)Math.Min(int.MaxValue, wave.Units.Sum(u => (long)u.Hp)),
                            ThreatArea: wave.Id);
                        if (!plans.TryGetValue(coastId, out var old) || value > old.Value) plans[coastId] = (operation, value);
                    }
                if (node.Depth >= board.Policy.CoastalDefenseRadius - 1) continue;
                foreach (int next in board.Areas[node.Id].Neighbors)
                    if (board.Areas[next].Enabled && board.Areas[next].Sea && !board.Areas[next].Spectator && seen.Add(next))
                        queue.Enqueue((next, node.Depth + 1));
            }
            if (rules.Exhausted) break;
        }
        return plans.Values.OrderByDescending(p => p.Value).ThenBy(p => p.Operation.Origin)
            .Take(Math.Min(board.Policy.CoastalDefenseMaxPlans, board.Policy.MaxOperations)).Select(p => p.Operation).ToArray();
    }
}
