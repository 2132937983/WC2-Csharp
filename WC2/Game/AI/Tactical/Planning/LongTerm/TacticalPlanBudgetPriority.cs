namespace WC2.AI;

internal sealed record TacticalBudgetPriority(double Pressure, double Momentum, double Stagnation,
    double Difficulty, double Feasibility, double Multiplier = 1);

/// <summary>One policy for every funding purpose and plan kind. Domain plans
/// supply facts; neither a defensive label nor a naval action tier buys priority.</summary>
internal sealed class TacticalPlanBudgetPriority(TacticalSnapshot board, CancellationToken token)
{
    private readonly Dictionary<int, (double Own, double Enemy)> neighborhoods = new();
    private readonly Dictionary<int, int> hostileDistances = new();
    private readonly Dictionary<string, int> expansionDistances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TacticalSeaControlPlan.Mission> naval = (board.Campaign?.SeaControl?.Missions ?? [])
        .ToDictionary(m => m.Operation.PlanKey, StringComparer.Ordinal);

    internal static TacticalBudgetPriority Evaluate(AiPolicy policy, TacticalBudgetPriority facts)
    {
        double multiplier = Math.Max(.05, 1 + policy.BudgetPressureWeight * facts.Pressure
            + policy.BudgetProgressWeight * facts.Momentum
            + policy.BudgetStallWeight * facts.Stagnation * facts.Feasibility
            - policy.BudgetDifficultyWeight * facts.Difficulty);
        return facts with { Multiplier = multiplier };
    }

    internal TacticalFundingRequest Apply(TacticalFundingRequest request)
    {
        int area = request.Area >= 0 ? request.Area : request.Proposal?.Source ?? -1;
        AiLongTermPlan intent = request.Intent ?? (request.Landing == null && area >= 0 ? board.Operational?.ForArea(area) : null);
        double own = 0, enemy = 0, threat = 0, travel = 0;
        if (intent is TacticalStrategicOperation operation)
        {
            own = operation.OwnPower; enemy = operation.EnemyPower; threat = operation.Threat;
        }
        else if (intent != null && naval.TryGetValue(intent.PlanKey, out var mission))
        {
            own = mission.Committed + mission.Allied; enemy = mission.Enemy; threat = enemy;
        }
        else if (area >= 0 && area < board.Areas.Length)
        {
            (own, enemy) = Nearby(area); threat = enemy;
        }
        if (request.Landing is { } landing)
        {
            own = Math.Max(own, landing.AssaultPower + landing.SupportPower);
            enemy = Math.Max(enemy, board.Areas[landing.Target].Units.Sum(TacticalUnitStrength.EvaluatePower));
            threat = Math.Max(threat, landing.LossBudget);
            travel = Math.Max(0, landing.EstablishmentTime);
        }
        if (intent is TacticalStrategicOperation { Goal: StrategicGoal.ExpandAdvantage } expansion)
        {
            // Expansion is evaluated from the regional frontier, not from the
            // currently selected cluster. A far cluster must not make a nearby
            // expansion appear expensive, and two clusters must share one
            // distance estimate for the same plan.
            travel = ExpansionDistance(expansion);
        }
        double addition = request.Proposal == null ? 0 : TacticalCoverGuard.Commands(request.Proposal)
            .Where(c => c.Card?.Recruit != null).Sum(c => TacticalUnitStrength.EvaluatePower(c.Card.Recruit));
        int paused = intent == null ? 0 : intent.SuspendedTurns + (intent.Activity == AiPlanActivity.Suspended
            ? Math.Max(0, board.Turn - Math.Max(intent.LastProgressTurn, intent.SuspendedSinceTurn >= 0
                ? intent.SuspendedSinceTurn : intent.LastProgressTurn)) : 0);
        int stalled = intent == null ? 0 : Math.Max(0, board.Turn - Math.Max(intent.StartedTurn, intent.LastProgressTurn) - paused);
        var facts = new TacticalBudgetPriority(
            Pressure: Math.Max(0, threat) / Math.Max(1, own + Math.Max(0, threat)),
            Momentum: intent == null || intent.Activity == AiPlanActivity.Suspended ? 0 : 1d / (1 + stalled),
            Stagnation: intent == null || enemy <= 0 && threat <= 0 && travel <= 0 ? 0
                : Math.Clamp(stalled / (double)Math.Max(1, board.Policy.SiegeReinforceStallTurns), 0, 1),
            Difficulty: Math.Max(enemy / Math.Max(1, own + enemy), travel / (1 + travel)),
            Feasibility: enemy <= 0 ? 1 : Math.Clamp((own + addition) * board.Policy.ReinforceResistanceRatio / enemy, 0, 1));
        var priority = Evaluate(board.Policy, facts);
        // Frontline work must get a chance to act before distant support work.
        // Use a small distance-based bonus so this remains a tie-breaker for
        // genuinely urgent plans instead of starving the rear entirely.
        if (area >= 0 && area < board.Areas.Length)
        {
            int distance = HostileDistance(area);
            if (distance < int.MaxValue / 8)
            {
                double front = 1d / (1d + distance);
                priority = priority with { Multiplier = priority.Multiplier * (1d + .35 * front) };
            }
        }
        if (intent is TacticalStrategicOperation { Goal: StrategicGoal.ExpandAdvantage } expansionPlan)
        {
            int delay = Math.Max(0, board.Turn - expansionPlan.StartedTurn);
            double delayFactor = 1d / (1d + board.Policy.AdvantageDelayPenalty * delay);
            double distanceFactor = 1d / (1d + board.Policy.AdvantageDelayPenalty * travel);
            priority = priority with { Multiplier = priority.Multiplier * delayFactor * distanceFactor };
        }
        if (request.Use == TacticalFundingUse.Save && request.DelayTurns > 0)
        {
            double delayFactor = 1d / (1d + board.Policy.BudgetSaveDelayPenalty * request.DelayTurns);
            priority = priority with { Multiplier = priority.Multiplier * delayFactor };
        }
        return request with { Value = request.Value * priority.Multiplier, Priority = priority };
    }

    private int HostileDistance(int start)
    {
        if (hostileDistances.TryGetValue(start, out int known)) return known;
        var distance = Enumerable.Repeat(int.MaxValue / 4, board.Areas.Length).ToArray();
        var queue = new Queue<int>();
        foreach (var area in board.Areas.Where(a => a.Enabled && !a.Spectator && !a.Sea
            && a.Owner >= 0 && a.Owner != board.Country && a.Alliance != board.Alliance))
        { distance[area.Id] = 0; queue.Enqueue(area.Id); }
        while (queue.TryDequeue(out int id))
            foreach (int next in board.Areas[id].Neighbors)
                if (next >= 0 && next < distance.Length && board.Areas[next].Enabled
                    && !board.Areas[next].Spectator && distance[next] > distance[id] + 1)
                { distance[next] = distance[id] + 1; queue.Enqueue(next); }
        for (int i = 0; i < distance.Length; i++) hostileDistances[i] = distance[i];
        return distance[start];
    }

    private int ExpansionDistance(TacticalStrategicOperation operation)
    {
        if (expansionDistances.TryGetValue(operation.PlanKey, out int saved)) return saved;
        var distance = Enumerable.Repeat(int.MaxValue / 4, board.Areas.Length).ToArray();
        var queue = new Queue<int>();
        var productionSites = board.Areas.Where(a => a.Enabled && !a.Sea && a.Owner == board.Country
            && board.Cards.Any(c => c.Area == a.Id
                && (c.Recruit != null || c.Construction != NO_CONSTRUCTION))).Select(a => a.Id);
        foreach (int id in operation.Members.Concat(productionSites).Distinct().Where(id => id >= 0 && id < board.Areas.Length
            && board.Areas[id].Enabled && !board.Areas[id].Sea && board.Areas[id].Owner == board.Country))
        { distance[id] = 0; queue.Enqueue(id); }
        while (queue.TryDequeue(out int id))
        {
            if (id == operation.Target) break;
            foreach (int next in board.Areas[id].Neighbors)
            {
                var area = board.Areas[next];
                if (!area.Enabled || area.Spectator || area.Sea || distance[next] <= distance[id] + 1) continue;
                if (next != operation.Target && area.Owner >= 0 && area.Owner != board.Country
                    && area.Alliance != board.Alliance) continue;
                distance[next] = distance[id] + 1;
                queue.Enqueue(next);
            }
        }
        saved = operation.Target >= 0 && operation.Target < distance.Length
            ? distance[operation.Target] : int.MaxValue / 4;
        if (saved >= int.MaxValue / 8) saved = board.Policy.OperationalRadius + board.Policy.ExpansionRelayRadius;
        return expansionDistances[operation.PlanKey] = saved;
    }

    private (double Own, double Enemy) Nearby(int area)
    {
        if (neighborhoods.TryGetValue(area, out var saved)) return saved;
        var rules = new TacticalRules(board, token);
        var scope = rules.Distances(area, board.Policy.OperationalRadius).Select(p => rules.ReadArea(p.Id)).ToArray();
        double own = scope.Where(rules.Friendly).Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower) * TacticalCoalition.Weight(board, a));
        double enemy = scope.Where(rules.Hostile).Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower));
        return neighborhoods[area] = (own, enemy);
    }
}
