namespace WC2.AI;

internal readonly record struct AiPlanReview(AiLongTermPlan Before, AiLongTermPlan After, AiPlanOutcome Outcome,
    string Reason, bool CancelActions = false);

internal readonly record struct AiPlanReviewBatch(AiCampaignState State, bool CancelActions);

/// <summary>Shared lifecycle contract: continue, progress, transition, complete,
/// cancel or fail with an explicit reason. Strategic scoring remains in the
/// domain planners. State transitions never dispatch tactical actions.</summary>
internal static class AiLongTermLifecycle
{
    internal static T SetActivity<T>(T plan, AiPlanActivity activity, int turn, string reason = "") where T : AiLongTermPlan
    {
        int since = plan.SuspendedSinceTurn;
        int paused = plan.SuspendedTurns;
        if (activity == AiPlanActivity.Suspended && since < 0)
            since = turn;
        if (activity == AiPlanActivity.Active && since >= 0)
        {
            paused += Math.Max(0, turn - Math.Max(since, plan.LastProgressTurn));
            since = -1;
        }
        return (T)(plan with
        {
            Activity = activity,
            SuspensionReason = activity == AiPlanActivity.Suspended ? reason : "",
            SuspendedSinceTurn = since,
            SuspendedTurns = paused
        });
    }
    private static bool Valid(IAiPlanWorld world, int id) => id >= 0 && id < world.AreaCount;
    private static bool Own(IAiPlanWorld world, int id) => Valid(world, id)
        && world.Area(id) is { Enabled: true, Spectator: false } area && area.Owner == world.Country;

    internal static AiOperation Reached(AiOperation voyage, IAiPlanWorld world)
    {
        bool connected = ConnectedToHome(world, voyage.Target, voyage.Origin);
        bool bridgehead = world.Adaptive && !connected;
        return voyage with
        {
            Kind = bridgehead ? AiOperationKind.BridgeheadExpansion : AiOperationKind.Foothold,
            Origin = voyage.Target,
            LastProgressTurn = Math.Max(voyage.LastProgressTurn, world.Turn),
            BestDistance = 0,
            ExpansionRing = bridgehead ? world.Neighbors(voyage.Target).Where(id =>
                world.Area(id) is { Enabled: true, Sea: false, Spectator: false }).Distinct().Order().ToArray() : null,
            RingSecuredTurn = -1,
            RouteAreas = null,
            RouteBlocker = -1,
            RequiresBreakthrough = false,
            SecondFront = false,
            Activity = AiPlanActivity.Active,
            SuspensionReason = "",
            SuspendedSinceTurn = -1,
            SuspendedTurns = 0
        };
    }

    private static bool ConnectedToHome(IAiPlanWorld world, int target, int home)
    {
        if (!Valid(world, target) || !Valid(world, home)
            || world.Area(target).Owner != world.Country
            || world.Area(home).Owner != world.Country)
            return false;
        if (target == home) return true;
        var seen = new HashSet<int> { target };
        var queue = new Queue<int>(); queue.Enqueue(target);
        while (queue.TryDequeue(out int id))
            foreach (int next in world.Neighbors(id))
            {
                if (!seen.Add(next) || world.Area(next) is not { Enabled: true, Sea: false, Spectator: false } area)
                    continue;
                if (area.Owner != world.Country) continue;
                if (next == home) return true;
                queue.Enqueue(next);
            }
        return false;
    }

    internal static AiPlanReview ReviewOwnership(AiLongTermPlan plan, IAiPlanWorld world)
    {
        AiPlanReview Keep() => new(plan, plan, AiPlanOutcome.Continue, "objective remains valid");
        AiPlanReview End(AiPlanOutcome outcome, string reason, bool cancel = true) => new(plan, null, outcome, reason, cancel);
        if (!Valid(world, plan.Target))
            return End(AiPlanOutcome.Cancelled, "target outside current map");
        var target = world.Area(plan.Target);
        if (plan is AiOperation objective)
        {
            if (objective.Kind == AiOperationKind.Elimination && objective.Elimination is { } goal)
            {
                if (world.OwnerName(objective.Target) == goal.Country && target.Enabled && !target.Spectator)
                    return Keep();
                if (world.CountryConquered(goal.Country))
                    return End(AiPlanOutcome.Completed, "country defeat condition fulfilled", false);
                int next = goal.CriticalAreas.FirstOrDefault(id => Valid(world, id) && world.OwnerName(id) == goal.Country, -1);
                if (next >= 0)
                    return new(plan, objective with
                    {
                        Target = next,
                        LastProgressTurn = Math.Max(world.Turn, objective.LastProgressTurn)
                    },
                    AiPlanOutcome.Redirected, "critical territory secured; continue remaining country objectives", target.Owner != world.Country);
                return End(AiPlanOutcome.Cancelled, "country acquired new requirements; reassess elimination objective");
            }
            if (objective.Kind == AiOperationKind.Land && !world.Adaptive)
                return Keep(); // v4 retention is reviewed on its next planning pass.
            if (objective.Kind == AiOperationKind.Landing && Own(world, objective.Target) && !target.Sea)
                return new(plan, Reached(objective, world), AiPlanOutcome.Transitioned, "landed; develop local base");
            if (!target.Enabled || target.Spectator)
                return End(AiPlanOutcome.Cancelled, "target disabled or observing");
            if (objective.Kind == AiOperationKind.SeaControl)
            {
                if (!Own(world, objective.Origin))
                    return End(AiPlanOutcome.Failed, "sea-control home anchor lost");
                if (!target.Sea)
                    return End(AiPlanOutcome.Cancelled, "sea-control region is no longer sea");
                int landing = objective.SeaControl?.LandingTarget ?? -1;
                if (Valid(world, landing) && world.Area(landing) is { Owner: >= 0 } shore && shore.Alliance == world.Alliance)
                    return End(AiPlanOutcome.Completed, "supported landing objective secured", false);
                return Keep();
            }
            if (objective.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion)
                return Own(world, objective.Target) && !target.Sea ? Keep()
                    : End(AiPlanOutcome.Failed, "local base lost");
            if (objective.Kind == AiOperationKind.CoastalDefense)
                return Own(world, objective.Origin) ? Keep() : End(AiPlanOutcome.Failed, "protected coast lost");
            if (target.Sea)
                return End(AiPlanOutcome.Cancelled, "land objective is now sea");
            if (target.Owner != -1 && target.Alliance == world.Alliance)
                return End(AiPlanOutcome.Completed, target.Owner == world.Country ? "objective captured" : "objective secured by ally",
                    target.Owner != world.Country);
            if (objective.Kind == AiOperationKind.Land && target.Owner == -1)
                return End(AiPlanOutcome.Cancelled, "land objective no longer hostile");
            return Keep();
        }
        if (plan is TacticalStrategicOperation regional)
        {
            if (!world.Adaptive)
                return Keep();
            if (!Own(world, regional.Anchor))
                return End(AiPlanOutcome.Failed, "regional anchor lost");
            if (!target.Enabled || target.Spectator)
                return End(AiPlanOutcome.Cancelled, "regional target disabled or observing");
            if (regional.Approach is StrategicApproach.Withdraw or StrategicApproach.Hold)
                return Own(world, regional.Target) ? Keep() : End(AiPlanOutcome.Failed, "holding or concentration position lost");
            if (target.Owner != -1 && target.Alliance == world.Alliance)
                return End(AiPlanOutcome.Completed, target.Owner == world.Country ? "regional objective captured" : "regional objective secured by ally",
                    target.Owner != world.Country);
            return target.Owner == -1 ? End(AiPlanOutcome.Cancelled, "regional objective no longer hostile") : Keep();
        }
        throw new InvalidDataException("Unregistered long-term plan type");
    }

    internal static AiPlanReviewBatch ReviewOwnership(AiCampaignState state, IAiPlanWorld world)
    {
        bool cancel = false, lostLanding = false;
        List<AiLongTermPlan> plans = null;
        List<AiPlanTransition> transitions = null;
        for (int index = 0; index < state.Plans.Length; index++)
        {
            var plan = state.Plans[index];
            var review = ReviewOwnership(plan, world);
            if (review.Outcome == AiPlanOutcome.Continue)
            {
                plans?.Add(plan);
                continue;
            }
            // Ownership is polled between many accelerated actions. The normal
            // unchanged case must not copy route arrays, history or plan lists.
            plans ??= state.Plans.Take(index).ToList();
            transitions ??= new(state.Transitions);
            if (review.After != null)
                plans.Add(review.After);
            cancel |= review.CancelActions;
            lostLanding |= plan is AiOperation { Kind: AiOperationKind.Landing } && review.After == null;
            Trace(transitions, review.Before, review.Outcome, world.Turn, review.Reason, review.After);
        }
        if (plans == null)
            return new(state, false);
        // A real capture transition and a pre-existing base can name the same
        // local task. Keep its already-established progress instead of resetting it.
        var distinct = plans.GroupBy(p => p.PlanKey).Select(g => g.OrderByDescending(p =>
            state.Plans.Any(old => ReferenceEquals(old, p))).First()).ToArray();
        return new(state with
        {
            Plans = distinct,
            Transitions = transitions.TakeLast(64).ToArray(),
            LandingLossTurn = lostLanding ? -1 : state.LandingLossTurn
        }, cancel);
    }

    internal static AiPlanReview RetainObjective(AiOperation plan, int turn, int distance, int hp,
        int stallTurns, int unreachable, bool connected)
    {
        if (!connected || distance >= unreachable)
            return new(plan, null, AiPlanOutcome.Cancelled, "no reachable route to objective");
        bool progress = distance < plan.BestDistance || hp < plan.TargetHp;
        int last = progress ? turn : plan.LastProgressTurn;
        int paused = plan.SuspendedTurns + (plan.Activity == AiPlanActivity.Suspended
            ? Math.Max(0, turn - Math.Max(plan.LastProgressTurn, plan.SuspendedSinceTurn >= 0 ? plan.SuspendedSinceTurn : plan.LastProgressTurn)) : 0);
        if (!progress && turn - last - paused >= stallTurns)
            return new(plan, null, AiPlanOutcome.Cancelled, "objective stalled beyond retention limit");
        return new(plan, plan with
        {
            LastProgressTurn = last,
            SuspendedTurns = progress ? 0 : plan.SuspendedTurns,
            SuspendedSinceTurn = progress && plan.Activity == AiPlanActivity.Suspended ? turn : plan.SuspendedSinceTurn,
            BestDistance = Math.Min(distance, plan.BestDistance),
            TargetHp = hp
        },
            progress ? AiPlanOutcome.Progress : AiPlanOutcome.Continue, progress ? "distance or target HP improved" : "objective remains competitive");
    }

    internal static AiCampaignState Record(AiCampaignState state, AiLongTermPlan plan, AiPlanOutcome outcome, int turn,
        string reason, AiLongTermPlan after = null)
    {
        var transitions = new List<AiPlanTransition>(state.Transitions);
        Trace(transitions, plan, outcome, turn, reason, after);
        return state with
        {
            Transitions = transitions.TakeLast(64).ToArray()
        };
    }

    /// <summary>Publish one domain's selected intents into the same registry,
    /// retaining every other domain and its progress. Reasons remain observable
    /// even when a plan simply ceases to be selected by its domain evaluator.</summary>
    internal static AiCampaignState Publish(AiCampaignState state, IEnumerable<AiLongTermPlan> selected,
        bool regional, int turn)
    {
        var next = selected.ToArray();
        var before = state.Plans.Where(p => (p is TacticalStrategicOperation) == regional).ToArray();
        var byKey = before.GroupBy(p => p.PlanKey).ToDictionary(g => g.Key, g => g.First());
        var transitions = new List<AiPlanTransition>(state.Transitions);
        foreach (var plan in next)
        {
            if (!byKey.TryGetValue(plan.PlanKey, out var old))
                Trace(transitions, plan, AiPlanOutcome.Created, turn, "new objective selected");
            else if (old.Activity != plan.Activity)
                Trace(transitions, plan, plan.Activity == AiPlanActivity.Suspended ? AiPlanOutcome.Suspended : AiPlanOutcome.Resumed,
                    turn, plan.Activity == AiPlanActivity.Suspended ? plan.SuspensionReason : "required planning capability restored");
            else if (old.PlanKind != plan.PlanKind || old.Stage != plan.Stage)
                Trace(transitions, plan, AiPlanOutcome.Transitioned, turn, $"intent or stage changed from {old.PlanKind}/{old.Stage}");
            else if (old.Target != plan.Target)
                Trace(transitions, plan, AiPlanOutcome.Redirected, turn, $"retargeted from area {old.Target}");
            else if (old.LastProgressTurn < plan.LastProgressTurn)
                Trace(transitions, plan, AiPlanOutcome.Progress, turn, "progress observed");
        }
        var keys = next.Select(p => p.PlanKey).ToHashSet();
        foreach (var old in before.Where(p => !keys.Contains(p.PlanKey)))
            if (!transitions.Any(t => t.PlanKey == old.PlanKey && t.Turn == turn
                && t.Outcome is AiPlanOutcome.Completed or AiPlanOutcome.Cancelled or AiPlanOutcome.Failed or AiPlanOutcome.Transitioned))
                Trace(transitions, old, AiPlanOutcome.Cancelled, turn, "objective no longer selected by domain assessment");
        var all = regional ? state.Operations.Cast<AiLongTermPlan>().Concat(next)
            : next.Concat(state.StrategicOperations);
        return state with
        {
            Plans = all.ToArray(),
            Transitions = transitions.TakeLast(64).ToArray()
        };
    }

    private static void Trace(List<AiPlanTransition> history, AiLongTermPlan plan, AiPlanOutcome outcome, int turn,
        string reason, AiLongTermPlan after = null)
    {
        var result = after ?? plan;
        var entry = new AiPlanTransition(plan.PlanKey, result.PlanKind, result.Target, turn, outcome, reason, result.Stage);
        if (!history.Contains(entry))
            history.Add(entry);
    }
}
