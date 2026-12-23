namespace WC2.AI;

/// <summary>Bounded one-turn land relay: capture, buy the cheapest useful local
/// production chain, recruit, and continue with the newborn's real movement.
/// Every stage shares one treasury. Partial affordable advances remain candidates.</summary>
internal static class TacticalExpansionRelayPlanner
{
    private sealed record State(TacticalSnapshot Board, int Source, TacticalUnit Actor, int Depth,
        TacticalCommand[] Orders, AiBudgetState Ledger, double Captured);

    internal static TacticalProposal Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.Policy.ExpansionRelayDepth == 0 || board.ExpansionSites?.Count is not > 0) return null;
        bool Open(TacticalArea a) => a.Enabled && !a.Busy && !a.Sea && !a.Spectator
            && (a.Owner == board.Country || a.Units.Length == 0 && (a.Owner < 0
                || a.Alliance != board.Alliance));
        var expansion = board.Operational?.Expansion ?? new TacticalAdvantageExpansion(board, token);
        var objectives = board.Operational?.Operations.Where(o => o.Goal == StrategicGoal.ExpandAdvantage)
            .Select(o => o.Target).ToHashSet();
        var goals = board.Areas.Where(a => Open(a) && a.Owner >= 0 && a.Owner != board.Country
            && a.Alliance != board.Alliance
            && a.StrategicValue >= board.Policy.GarrisonValueThreshold && (objectives == null || objectives.Contains(a.Id))
            && expansion.Allows(a.Id)).Select(a => a.Id).ToHashSet();
        if (goals.Count == 0) return null;
        var incoming = TacticalTopologyIndex.Resolve(board, token).Incoming;
        var distance = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
        var wave = new Queue<int>(goals);
        foreach (int goal in goals) distance[goal] = 0;
        while (wave.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            if (distance[id] >= board.Policy.ExpansionRelayRadius) continue;
            foreach (int next in incoming[id]) if (Open(board.Areas[next]) && distance[next] > distance[id] + 1)
            { distance[next] = distance[id] + 1; wave.Enqueue(next); }
        }
        var work = new TacticalWorkBudget(board.Policy.ExpansionRelayNodes);
        var land = board.Areas.Where(Open).Select(a => a.Id).ToHashSet();
        var queue = new PriorityQueue<State, double>();
        var reserved = (board.GarrisonReserved ?? []).ToHashSet();
        foreach (var source in board.Areas.Where(a => Open(a) && a.Owner == board.Country && distance[a.Id] < int.MaxValue))
        {
            if (board.Operational?.ForArea(source.Id) is { } intent && intent.Goal != StrategicGoal.ExpandAdvantage) continue;
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy() && !reserved.Contains(u.Key)))
                if (source.Units.Length > 1 || source.StrategicValue < board.Policy.GarrisonValueThreshold)
                    queue.Enqueue(new(board, source.Id, unit, 0, [], budget.Copy(), 0), distance[source.Id]);
        }
        TacticalProposal best = null;
        long nextKey = -9000000;
        // Keep resource Pareto alternatives, not one scalar 'shortest' route:
        // the cheapest-money route may need more industry than we possess.
        var labels = new Dictionary<(int Area, int Army, int Depth, string Prefix), List<(int Money, int Industry)>>();
        while (queue.TryDequeue(out var state, out _) && !work.Exhausted)
        {
            var rules = new TacticalRules(state.Board, token, sharedBudget: work);
            var routes = rules.Reachable(state.Board.Areas[state.Source], state.Actor, within: land);
            foreach (var destination in routes.Keys.Where(id => id != state.Source && state.Board.Areas[id].Owner != board.Country
                && distance[id] < distance[state.Source] && expansion.Allows(id)).OrderBy(id => distance[id]).ThenBy(id => id))
            {
                if (!rules.TryWork()) break;
                var current = state.Board;
                var orders = new List<TacticalCommand>(state.Orders);
                int at = state.Source;
                var actor = state.Actor;
                double captured = state.Captured;
                // Materialize each hop: intermediate land is really occupied,
                // rather than pretending a long move only changes its endpoint.
                while (at != destination && !work.Exhausted)
                {
                    var query = new TacticalRules(current, token, sharedBudget: work);
                    if (!query.Reachable(current.Areas[at], actor, within: land).TryGetValue(destination, out var route)) break;
                    int next = route.First;
                    if (next == at || current.Areas[next].Owner != board.Country && !expansion.Allows(next)) break;
                    var move = new TacticalCommand(AiAction.Move, at, next, actor.Key, next);
                    var step = new TacticalProposal(AiAction.Move, at, next, actor.Slot, actor.Key, 0, "relay step", Destination: next, Sequence: new([move]));
                    var projected = TacticalProposalProjection.Apply(current, step, query);
                    if (projected == null) break;
                    if (current.Areas[next].Owner != board.Country)
                        captured += TacticalPreferences.FreshCaptureValue(current.Areas[next].StrategicValue);
                    current = projected; at = next;
                    actor = current.Areas[at].Units.First(u => u.Key == actor.Key); orders.Add(move);
                }
                if (at != destination || work.Exhausted) continue;
                double spent = board.Money - current.Money + (board.Industry - current.Industry) * 2d;
                double score = captured - spent * board.Policy.CostWeight;
                var risk = TacticalOccupation.Assess(new(current, token, sharedBudget: work), current.Areas[at], current.Areas[at], actor);
                if (!risk.Complete) continue;
                double riskCost = risk.Damage / Math.Max(1, actor.Hp) * actor.Value * board.Policy.LossWeight;
                score -= riskCost;
                if (goals.Contains(at)) score += TacticalPreferences.RemoteAccessValue(board.Areas[at].StrategicValue);
                if (score > 0 && (best == null || score > best.Score))
                {
                    var first = orders[0];
                    best = new(first.Action, first.Source, first.Target, board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey).Slot,
                        first.UnitKey, score, goals.Contains(at) ? "land capture production relay to valuable vacancy" : "affordable partial land production relay",
                        Destination: first.Destination, Sequence: new(orders));
                }
                if (goals.Contains(at) || state.Depth >= board.Policy.ExpansionRelayDepth
                    || !board.ExpansionSites.TryGetValue(at, out var capability) || !expansion.Allows(at)) continue;
                foreach (var option in TacticalProductionOptions.MinimalRecruitChains(capability))
                foreach (var recruit in option.Recruits.Choices.Where(c => c.Recruit is { Active: true, Movement: > 0 }
                    && !c.Recruit.Definition.IsNavy()).OrderBy(c => c.Money + c.Industry * 2d).ThenByDescending(c => c.Recruit.Movement))
                {
                    if (!rules.TryWork()) break;
                    var card = new TacticalCard(recruit.CardId, at, 0, -1, AiSpend.Reinforcement, recruit.Money, recruit.Industry,
                        recruit.ArmyId, recruit.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: recruit.Recruit);
                    var remaining = current;
                    var ledger = state.Ledger.Copy();
                    bool affordable = true;
                    foreach (var purchase in option.Builds.Append(card))
                    {
                        // This is the execution branch of an already funded
                        // expansion plan. Do not reapply the ordinary national
                        // reserve floor after the plan has accumulated enough
                        // resources to perform the relay.
                        if (!ledger.Allows(purchase, remaining, emergency: true))
                        { affordable = false; break; }
                        remaining = remaining with { Money = remaining.Money - purchase.Money, Industry = remaining.Industry - purchase.Industry };
                        ledger.MoneySpent[(int)purchase.Category] += purchase.Money;
                        ledger.IndustrySpent[(int)purchase.Category] += purchase.Industry;
                    }
                    if (!affordable) continue;
                    var label = (at, recruit.ArmyId, state.Depth + 1,
                        string.Join(';', orders.Select(c => $"{c.Source}>{c.Target}:{c.Card?.Id ?? -1}:{c.UnitKey >= 0}")));
                    if (!labels.TryGetValue(label, out var costs)) labels.Add(label, costs = new());
                    if (costs.Any(c => c.Money >= remaining.Money && c.Industry >= remaining.Industry)) continue;
                    long key = nextKey--;
                    var purchases = option.Builds.Select(c => new TacticalCommand(AiAction.Card, at, at, -1, Card: c, RequiresSparseEnemyArea: true))
                        .Append(new(AiAction.Card, at, at, -1, Card: card, ProducesUnitKey: key, RequiresSparseEnemyArea: true)).ToArray();
                    var production = new TacticalProposal(AiAction.Card, at, at, 0, -1, 0, "relay production", Sequence: new(purchases));
                    var spawned = TacticalProposalProjection.Apply(current, production, new(current, token, sharedBudget: work));
                    if (spawned == null) continue;
                    costs.RemoveAll(c => c.Money <= remaining.Money && c.Industry <= remaining.Industry);
                    costs.Add((remaining.Money, remaining.Industry));
                    queue.Enqueue(new(spawned, at, spawned.Areas[at].Units.First(u => u.Key == key), state.Depth + 1,
                        orders.Concat(purchases).ToArray(), ledger, captured - riskCost), spent + recruit.Money + recruit.Industry * 2d);
                }
            }
        }
        return best;
    }
}
