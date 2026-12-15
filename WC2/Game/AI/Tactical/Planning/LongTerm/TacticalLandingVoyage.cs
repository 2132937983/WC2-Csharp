namespace WC2.AI;

/// <summary>Persist timing, not executable orders. Every revision recomputes
/// occupancy-aware sea paths. Allied obstruction is never a combat objective.</summary>
internal static class TacticalLandingVoyage
{
    internal static AiOperation Review(TacticalSnapshot board, AiOperation operation, CancellationToken token)
    {
        if (!board.AdaptivePlanning || operation == null) return operation;
        var rules = new TacticalRules(board, token, board.Policy.LandingRoutePlanningNodes);
        var passengers = board.Areas.Where(a => a.Enabled && a.Sea && !a.Spectator && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => u.Hp > 0 && !u.Definition.IsNavy() && !TacticalAmphibiousRoles.FireSupport(u))
                .Select(u => (Area: a, Unit: u))).ToArray();
        if (passengers.Length == 0) return operation with { RouteAreas = null, RouteBlocker = -1, RequiresBreakthrough = false };

        // Multi-source search represents the leading real assault wave. No
        // synthetic passenger at home can start/reset the voyage clock.
        int[] Path(bool allowEnemy)
        {
            var previous = Enumerable.Repeat(-1, board.Areas.Length).ToArray();
            var actors = new TacticalUnit[board.Areas.Length];
            var queue = new Queue<int>();
            foreach (var (area, unit) in passengers.OrderBy(p => p.Area.Id).ThenBy(p => p.Unit.Key))
            {
                if (actors[area.Id] != null) continue;
                actors[area.Id] = unit with { Cards = unit.Cards | (1 << (int)CARRIER) };
                queue.Enqueue(area.Id);
            }
            while (queue.TryDequeue(out int id))
            {
                if (!rules.TryWork()) return null;
                if (board.Areas[id].Neighbors.Contains(operation.Target))
                {
                    var path = new List<int>();
                    for (int node = id; node >= 0; node = previous[node]) path.Add(node);
                    path.Reverse(); return path.ToArray();
                }
                foreach (int next in board.Areas[id].Neighbors.Order())
                {
                    var area = board.Areas[next];
                    if (!area.Sea || !area.Enabled || area.Busy || area.Spectator || actors[next] != null) continue;
                    bool enter = rules.CanEnter(area, actors[id], board.Country, board.Alliance);
                    // Only genuinely hostile occupied cells can be relaxed.
                    // Friendly stacks, neutral ships and capacity stay blocked.
                    if (!enter && !(allowEnemy && rules.Hostile(area) && area.Units.Length > 0)) continue;
                    previous[next] = id; actors[next] = actors[id]; queue.Enqueue(next);
                }
            }
            return null;
        }
        var legal = Path(false);
        if (rules.Exhausted) return operation; // Incomplete search is not evidence of obstruction.
        var direct = Path(true);
        if (rules.Exhausted) return operation;
        var path = legal ?? direct;
        if (path == null)
        {
            // Cancel stale route immediately. The landing objective remains
            // eligible for a fresh route on the next board/turn.
            return operation with { RouteAreas = null, RouteBlocker = -1, RequiresBreakthrough = false,
                PredictedContactTurn = -1 };
        }
        int edges = path.Length - 1;
        int start = operation.VoyageStartedTurn >= 0 ? operation.VoyageStartedTurn : board.Turn;
        int initial = operation.InitialContactTurns >= 0 ? operation.InitialContactTurns : (direct ?? path).Length - 1;
        int predicted = board.Turn + Math.Max(0, edges - 1);
        int blocker = direct?.Skip(1).FirstOrDefault(id => rules.Hostile(board.Areas[id]) && board.Areas[id].Units.Length > 0, -1) ?? -1;
        bool breakthrough = blocker >= 0 && (legal == null
            || board.Turn - start + edges > initial + board.Policy.LandingRouteToleranceTurns);
        // Replacing RouteAreas discards any old friendly-blocked commitment;
        // the initial timing budget is deliberately retained across detours.
        return operation with
        {
            VoyageStartedTurn = start, InitialContactTurns = initial,
            ExpectedContactTurn = start + Math.Max(0, initial - 1), PredictedContactTurn = predicted,
            RouteAreas = breakthrough ? direct : legal, RouteBlocker = breakthrough ? blocker : -1,
            RequiresBreakthrough = breakthrough
        };
    }
}
