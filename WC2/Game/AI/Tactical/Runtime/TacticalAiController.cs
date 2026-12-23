using System.Diagnostics;

namespace WC2.AI;

internal readonly record struct AiPoll(bool Pending, ActionNode Action);

/// <summary>Main-thread lifecycle and command validation. A pending calculation is
/// distinct from an exhausted turn. Never Wait/Result on an unfinished worker task.</summary>
internal sealed class TacticalAiController(CGameManager manager, CScene scene)
{
    private CCountry country;
    private TacticalCapture capture;
    private CancellationTokenSource cancellation;
    private Task<TacticalPlan> job;
    private TacticalPlan plan;
    private int proposalIndex;
    private TacticalCaptureContext captureContext;
    private TacticalPlanningCache planningCache;
    private int contextTurn = -1;
    private readonly TacticalTurnProgress progress = new();
    private TacticalOrderBatch batch;
    private bool finishingTurn;
    private readonly Queue<TacticalOrderBatch> finalStacks = new();
    private readonly TacticalRearCommand rearCommand = new();
    private int pendingFoothold = -1;
    internal bool Continuing { get; private set; }
    // Resume sliced main-thread work within SkipMode's frame budget, but yield
    // immediately for unfinished worker jobs instead of busy-polling them.
    internal bool CanPump => job == null || job.IsCompleted;
    private (TacticalCard Card, int Money, int Industry, int Times)? receipt;
    private bool replanAfterRecruit;
    private bool activeBatchRecruitsForCombat;
    internal string Status { get; private set; } = "idle";
    internal int Progress(CCountry actor, int turn)
    {
        progress.Begin(actor, turn);
        return progress.Read();
    }

    internal AiPoll Poll(CCountry actor)
    {
        if (country != actor || contextTurn != manager.currentTurnNumMinusOne
            || capture != null && (capture.Revision != manager.ActionRevision
            || capture.Turn != manager.currentTurnNumMinusOne)) Reset();
        CommitFoothold(actor);
        if (RefreshLandingOwnership(actor, scene)) Reset();
        country = actor;
        contextTurn = manager.currentTurnNumMinusOne;
        progress.Begin(actor, contextTurn);
        actor.AiBudget.Begin(manager.currentTurnNumMinusOne, actor);
        AcknowledgeCard();
        Continuing = false;
        if (batch != null)
        {
            var continuation = batch.Poll(actor);
            if (continuation.HasValue)
            {
                if (continuation.Value.Action != null) CommitFoothold(actor);
                if (continuation.Value.Action?.actionType == ActionNode.MOVE_NODE && batch.SupportUnitKey >= 0)
                    captureContext?.SupportMoved.Add(batch.SupportUnitKey);
                Continuing = batch.Continuing;
                if (continuation.Value.Action?.actionType == ActionNode.CARD_NODE && batch.LastCard is { } paid)
                {
                    receipt = (paid, actor.money, actor.industry, actor.GetCardTimes(paid.Id));
                    if (activeBatchRecruitsForCombat && paid.Recruit != null)
                        replanAfterRecruit = true;
                }
                return continuation.Value;
            }
            batch = null;
            activeBatchRecruitsForCombat = false;
            pendingFoothold = -1;
            if (replanAfterRecruit)
            {
                replanAfterRecruit = false;
                ReleasePlan();
                return new(true, null);
            }
        }
        if (finishingTurn)
        {
            if (finalStacks.TryDequeue(out batch))
                return batch.Poll(actor) ?? new AiPoll(true, null);
            progress.Complete();
            return new(false, null);
        }
        if (capture == null)
        {
            if (rearCommand.Select(manager, scene, actor) is { } rearAction)
            {
                Status = "rear unit command";
                return new(false, rearAction);
            }
            capture = new(manager, scene, actor, captureContext ??= new());
            Status = "copying";
        }
        if (job == null)
        {
            if (!capture.Step()) return new(true, null);
            var snapshot = capture.Snapshot;
            progress.Observe(capture.Bindings.Values);
            var budget = actor.AiBudget.Copy();
            cancellation = new();
            var token = cancellation.Token;
            var previous = planningCache;
            job = Task.Run(() => TacticalPlanner.Plan(snapshot, budget, token, previous), token);
            // Observe faults even if an abandoned job finishes after a country/map switch.
            _ = job.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            Status = "planning";
            return new(true, null);
        }
        if (!job.IsCompleted) return new(true, null);
        if (plan == null)
        {
            if (job.IsCanceled || job.IsFaulted)
            {
                bool cancelled = job.IsCanceled || job.Exception?.GetBaseException() is OperationCanceledException;
                int failedTurn = contextTurn;
                Log($"Tactical AI stopped: {(job.Exception?.GetBaseException().Message ?? "cancelled")} actor={actor.id} turn={contextTurn} revision={manager.ActionRevision} captureRevision={capture?.Revision} jobCanceled={job.IsCanceled} jobFaulted={job.IsFaulted} proposals={(plan?.Proposals.Length ?? -1)} exception={job.Exception}");
                Reset();
                // Cancellation during long planning is a retryable invalidation
                // while this country still owns the same turn. Returning false
                // here incorrectly ended the country's AI turn after a few
                // actions and caused the observed low-action stalls.
                if (cancelled && manager.GetCurCountry() == actor
                    && manager.currentTurnNumMinusOne == failedTurn)
                    return new(true, null);
                return new(false, null);
            }
            plan = job.GetAwaiter().GetResult();
            if (actor.Ai.PersistentPlanning && plan.CampaignState != null)
            {
                LogPlanChanges(actor, plan.CampaignState);
                foreach (var operation in plan.CampaignState.StrategicOperations)
                {
                    var previousOperation = actor.AiCampaign.StrategicOperations.FirstOrDefault(o => o.Anchor == operation.Anchor);
                    if (previousOperation?.Target != operation.Target || previousOperation?.Goal != operation.Goal
                        || previousOperation?.Approach != operation.Approach)
                        Log($"Tactical AI [{actor.id}] operation {operation.Goal}/{operation.Approach} anchor={operation.Anchor} target={operation.Target}: {operation.Reason}");
                }
                actor.AiCampaign = plan.CampaignState;
                if (actor.Ai.OrganizedPlanning && Environment.GetEnvironmentVariable("WC2_AI_FORCE_TRACE") == "1")
                    Log($"FORCES [{actor.id}] turn={contextTurn} next={actor.AiCampaign.Forces.NextId} "
                        + string.Join(';', actor.AiCampaign.Forces.Clusters.Select(c =>
                            $"{c.Id}:{c.Role}:target={c.Target}:priority={c.Priority:0.00}:units={c.Units.Length}")));
            }
            planningCache = plan.Cache;
            if (Environment.GetEnvironmentVariable("WC2_AI_PLAN_TRACE") == "1")
            {
                var actions = plan.Proposals.GroupBy(p => p.Action)
                    .Select(g => $"{g.Key}={g.Count()}");
                var sources = plan.Proposals.Where(p => p.Action is not (AiAction.Hold or AiAction.Front))
                    .Select(p => p.Source).Distinct().Count();
                var cards = plan.Proposals.Count(p => TacticalCoverGuard.Commands(p).Any(c => c.Card != null));
                Log($"PLAN TRACE [{actor.id}] turn={contextTurn} proposals={plan.Proposals.Length} "
                    + $"active={plan.CampaignState?.Plans.Count(p => p.Activity == AiPlanActivity.Active) ?? 0} "
                    + $"sources={sources} cards={cards} actions={string.Join(',', actions)}");
            }
            if (Environment.GetEnvironmentVariable("WC2_AI_BUDGET_TRACE") == "1" && plan.Funding is { } funding)
                Log($"PLAN BUDGET [{actor.id}] turn={contextTurn} treasury={capture.Snapshot.Money}/{capture.Snapshot.Industry} "
                    + $"requests={funding.Requests.Length} grants=" + string.Join(';', funding.Grants.Select(g =>
                        $"{g.Request.Plan}:{g.Request.Use}/{g.Request.Purpose}:{g.Money}/{g.Industry}:value={g.Request.Value:0.0}"
                        + $":purpose={g.Request.Description}:condition={g.Request.Condition}:shared={g.Request.SharedKey}"
                        + $":pressure={g.Request.Priority?.Pressure:0.00}:progress={g.Request.Priority?.Momentum:0.00}"
                        + $":stall={g.Request.Priority?.Stagnation:0.00}:difficulty={g.Request.Priority?.Difficulty:0.00}"
                        + $":beneficiaries={string.Join(',', g.Beneficiaries ?? [])}")));
            Status = $"{plan.Zones} zones, {plan.ReusedZones} reused, {plan.ReusedThreats} threat projections reused, {plan.Milliseconds:0.0} ms worker time";
        }
        var clock = Stopwatch.StartNew();
        int invalidCandidates = 0, submittedCandidates = 0;
        while (proposalIndex < plan.Proposals.Length)
        {
            var candidate = plan.Proposals[proposalIndex++];
            if (Validate(candidate, actor))
            {
                IEnumerable<TacticalCommand> orders = candidate.Sequence?.Commands;
                if (capture.Snapshot.AdaptivePlanning && candidate.Card?.Recruit != null)
                    orders = TacticalDeterministicBatch.Collect(capture.Snapshot with { CompetingBudgets = plan.Funding != null }, actor.AiBudget, candidate,
                        plan.Proposals.Skip(proposalIndex), id => !ActionOutcomeRules.RequiresObservation(
                            ActionOutcomeRules.Card(CObjectDef.Instance().GetCardDef((CARD_ID)id))), actor.Ai.Policy.CaptureMilliseconds);
                if (orders == null && candidate.Action == AiAction.Hold && capture.Snapshot.PostAttackPlanning)
                    orders = TacticalIdleBatch.Orders(plan, candidate, capture.Snapshot);
                if (candidate.Reason == "safe expansion" && candidate.Action == AiAction.Move)
                    orders = ExpansionOrders(plan, candidate);
                if (orders == null && candidate.Action == AiAction.Move && candidate.Destination >= 0)
                    orders = [new(AiAction.Move, candidate.Source, candidate.Target, candidate.UnitKey, candidate.Destination)];
                if (plan.Proposals.All(p => p.Action is AiAction.Hold or AiAction.Front)
                    && !capture.Snapshot.Areas.Any(a => a.Busy))
                    orders = plan.Proposals.Where(p => p.Action == AiAction.Front).DistinctBy(p => p.Source)
                        .SelectMany(p => p.Sequence?.Commands
                            ?? new[] { new TacticalCommand(p.Action, p.Source, p.Target, p.UnitKey) })
                        .Concat(plan.Proposals.Where(p => p.Action == AiAction.Hold).DistinctBy(p => p.UnitKey)
                            .Select(p => new TacticalCommand(p.Action, p.Source, p.Target, p.UnitKey)));
                if (orders != null)
                {
                    Log($"Tactical AI [{actor.id}] submit {candidate.Reason} ({plan.Milliseconds:0.0} ms worker, {plan.ReusedZones}/{plan.Zones} zones reused, {plan.ReusedThreats} threats reused)");
                    submittedCandidates++;
                    var submitted = orders.ToArray();
                    TraceMaritime(candidate, submitted);
                    if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1"
                        && candidate.Reason.Contains("transport", StringComparison.OrdinalIgnoreCase))
                        Log($"TRANSPORT SEQUENCE [{actor.id}] turn={contextTurn} reason={candidate.Reason} "
                            + string.Join(" | ", submitted.Select(c => $"{c.Action}:{c.Source}->{c.Target}:unit={c.UnitKey}:card={c.Card?.Id}:embark={c.Embarkation}:dest={c.Destination}")));
                    pendingFoothold = actor.Ai.PersistentPlanning && (capture.Snapshot.Areas[candidate.Source].Sea
                        || candidate.Card?.Deployment != null || submitted.Any(c => c.Card?.Deployment != null)) ? candidate.FootholdTarget : -1;
                    batch = new(manager, scene, actor, capture.Snapshot with { LandingRegion = plan.LandingRegion,
                        CompetingBudgets = plan.Funding != null }, capture.Bindings, submitted,
                        followCamera: submitted.Any(c => c.Action is AiAction.Attack or AiAction.Card));
                    activeBatchRecruitsForCombat = candidate.Card?.Recruit != null
                        && candidate.CombatFunding?.Family?.StartsWith("combat/", StringComparison.Ordinal) == true;
                    var initial = batch.Poll(actor);
                    if (initial.HasValue)
                    {
                        if (initial.Value.Action != null) CommitFoothold(actor);
                        if (initial.Value.Action?.actionType == ActionNode.MOVE_NODE && batch.SupportUnitKey >= 0)
                            captureContext?.SupportMoved.Add(batch.SupportUnitKey);
                        Continuing = batch.Continuing;
                        if (initial.Value.Action?.actionType == ActionNode.CARD_NODE && batch.LastCard is { } paid)
                        {
                            receipt = (paid, actor.money, actor.industry, actor.GetCardTimes(paid.Id));
                            if (activeBatchRecruitsForCombat && paid.Recruit != null)
                                replanAfterRecruit = true;
                        }
                        ReleasePlan();
                        return initial.Value;
                    }
                    bool cleaned = batch.AppliedImmediate;
                    batch = null;
                    pendingFoothold = -1;
                    if (cleaned)
                    {
                        ReleasePlan();
                        return new(true, null);
                    }
                    // A rejected sequence must not fall through to its first
                    // raw action (e.g. buying transport without embarking, or
                    // embarking after the live land-objective guard rejected it).
                    if (clock.Elapsed.TotalMilliseconds >= actor.Ai.Policy.CaptureMilliseconds) return new(true, null);
                    continue;
                }
                if (candidate.Card != null)
                    receipt = (candidate.Card, actor.money, actor.industry, actor.GetCardTimes(candidate.Card.Id));
                var result = Node(candidate);
                TraceMaritime(candidate, TacticalCoverGuard.Commands(candidate));
                Log($"Tactical AI [{actor.id}] {candidate.Action} {candidate.Source}->{candidate.Target}: {candidate.Reason} ({plan.Milliseconds:0.0} ms worker, {plan.ReusedZones}/{plan.Zones} zones reused, {plan.ReusedThreats} threats reused)");
                ReleasePlan();
                return new(false, result);
            }
            invalidCandidates++;
            if (clock.Elapsed.TotalMilliseconds >= actor.Ai.Policy.CaptureMilliseconds) return new(true, null);
        }
        if (Environment.GetEnvironmentVariable("WC2_AI_PLAN_TRACE") == "1")
            Log($"PLAN TRACE [{actor.id}] turn={contextTurn} submitted={submittedCandidates} invalid={invalidCandidates} remaining=0");
        bool settling = capture.Snapshot.Areas.Any(a => a.Owner == capture.Snapshot.Country && a.Busy);
        if (!settling)
        {
            // This is the actual turn-exhaustion boundary: every tactical
            // candidate has been tried. IsActionFinish only means animation idle.
            // Freeze one complete ordering per stack; never replan between its
            // individual move-to-front operations.
            var snapshot = capture.Snapshot;
            foreach (var area in snapshot.Areas.Where(a => a.Enabled && a.Owner == snapshot.Country
                         && !a.Busy && a.Units.Length > 1))
            {
                var rules = new TacticalRules(snapshot, CancellationToken.None, snapshot.Policy.PlanningNodes);
                if (TacticalPositioning.Guard(rules, area, []) is { Sequence: { } sequence })
                {
                    Log($"Tactical AI [{actor.id}] final stack order turn={contextTurn} area={area.Id}");
                    finalStacks.Enqueue(new(manager, scene, actor, snapshot, capture.Bindings,
                        sequence.Commands, followCamera: false));
                }
            }
            finishingTurn = true;
        }
        ReleasePlan();
        return new(settling || finalStacks.Count > 0, null);
    }

    private bool Validate(TacticalProposal action, CCountry actor)
    {
        var source = scene.GetArea(action.Source);
        var target = scene.GetArea(action.Target);
        if (source == null || target == null || !source.info.enable || !target.info.enable
            || UnitMovementRange.IsBusy(source) || UnitMovementRange.IsBusy(target)) return false;
        if (action.Card != null)
        {
            var card = CObjectDef.Instance().GetCardDef((CARD_ID)action.Card.Id);
            if (card == null || !actor.CanBuyCard(card)) return false;
            if (action.Card.Deployment != null)
                return !target.info.sea && target.country?.IsSpectator != true
                    && (target.country == actor || target.armyCount == 0
                        && (target.country == null || target.country.alliance != actor.alliance))
                    && actor.CheckCardTargetArea(card, target.id);
            if (action.Card.Category == AiSpend.Strike)
                return target.country != null && target.country.alliance != actor.alliance && actor.CheckCardTargetArea(card, target.id);
            if (target.country != actor) return false;
            return action.Card.UnitKey >= 0 ? SameUnit(action) && actor.CheckCardTargetArmy(card, target.id, action.Slot)
                : actor.CheckCardTargetArea(card, target.id);
        }
        if (source.country != actor || !SameUnit(action)) return false;
        var unit = source.GetArmy(action.Slot);
        if (actor.Ai.AdaptivePlanning && action.Sequence == null && source.armyCount > 1
            && action.Action is AiAction.Move or AiAction.Attack
            && (CombatCounterRules.ContainsDistance(unit.basicAbilities.combat.counter.range, 0, actor.AirstrikeRadius())
                || unit.hp >= actor.Ai.Policy.ProtectionAbsoluteCoverHp)
            && !new TacticalLiveBoard(manager, scene, capture.Snapshot, capture.Bindings)
                .AllowsCoverDeparture(TacticalCoverGuard.Commands(action))) return false;
        if (action.Action == AiAction.Move && !source.info.sea && target.info.sea && !unit.IsNavy()
            && action.Sequence?.Commands.Any(c => c.Embarkation && c.UnitKey == action.UnitKey) != true) return false;
        if (action.Action == AiAction.Front) return action.Slot > 0 || action.Sequence != null;
        if (!unit.active || unit.movement <= 0) return false;
        return action.Action switch
        {
            AiAction.Hold => true,
            AiAction.Front => action.Slot > 0,
            AiAction.Move => scene.CheckAdjacent(source.id, target.id)
                && !(target.country != null && target.country != actor && target.country.alliance == actor.alliance && !target.info.sea)
                && scene.CheckMoveable(source.id, target.id, action.Slot),
            AiAction.Attack => target.country != null
                && target.country.alliance != actor.alliance
                && ActionMovementRules.CanAttack(unit, unit.movement) && scene.CheckAttackable(source.id, target.id, action.Slot),
            _ => false
        };
    }

    /// <summary>Independent quiet occupations share one captured plan. Each route
    /// still validates actual occupancy and movement costs at every hop.</summary>
    internal static TacticalCommand[] ExpansionOrders(TacticalPlan plan, TacticalProposal first)
    {
        var units = new HashSet<long>();
        var endpoints = new HashSet<int>();
        var orders = new List<TacticalCommand>();
        foreach (var proposal in new[] { first }.Concat(plan.Proposals))
        {
            if (proposal.Action != AiAction.Move || proposal.Reason != "safe expansion"
                || proposal.Destination < 0 || units.Contains(proposal.UnitKey)
                || endpoints.Contains(proposal.Source) || endpoints.Contains(proposal.Destination)) continue;
            units.Add(proposal.UnitKey);
            endpoints.Add(proposal.Source);
            endpoints.Add(proposal.Destination);
            orders.Add(new(AiAction.Move, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination));
            if (orders.Count == 16) break;
        }
        return orders.ToArray();
    }

    private bool SameUnit(TacticalProposal proposal) => capture.Bindings.TryGetValue(proposal.UnitKey, out var unit)
        && ReferenceEquals(scene.GetArea(proposal.Source)?.GetArmy(proposal.Slot), unit) && unit.hp > 0;

    /// <summary>Ownership/alliance changes can invalidate the destination of an
    /// already prepared convoy or v5 land assault. Drop stale steps immediately;
    /// completing our own capture still permits its paired build/recruit steps.</summary>
    internal static bool RefreshLandingOwnership(CCountry actor, CScene scene)
    {
        if (!actor.Ai.PersistentPlanning) return false;
        var world = new LivePlanWorld(g_GameManager, scene, actor, g_GameManager.currentTurnNumMinusOne);
        var reviewed = AiLongTermLifecycle.ReviewOwnership(actor.AiCampaign, world);
        LogPlanChanges(actor, reviewed.State);
        actor.AiCampaign = reviewed.State;
        return reviewed.CancelActions;
    }

    private static void LogPlanChanges(CCountry actor, AiCampaignState state)
    {
        if (ReferenceEquals(state.Transitions, actor.AiCampaign.Transitions)) return;
        foreach (var transition in state.Transitions.Except(actor.AiCampaign.Transitions)
            .Where(t => t.Outcome != AiPlanOutcome.Progress))
            Log($"Tactical AI [{actor.id}] plan {transition.PlanKey} {transition.Outcome}/{transition.Stage} target={transition.Target}: {transition.Reason}");
    }

    private void CommitFoothold(CCountry actor)
    {
        if (pendingFoothold < 0) return;
        if (CompleteReachedFoothold(actor, scene, pendingFoothold, manager.currentTurnNumMinusOne)) pendingFoothold = -1;
    }

    /// <summary>Only real ownership completes an opportunistic landing. Keep
    /// local development independent, and release the voyage slot for a fresh
    /// search. Failed dispatches must not retarget the original commitment.</summary>
    internal static bool CompleteReachedFoothold(CCountry actor, CScene scene, int target, int turn)
    {
        if (!actor.Ai.PersistentPlanning || target < 0 || target >= scene.areaCount) return false;
        var area = scene.GetArea(target);
        if (!area.info.enable || area.info.sea || area.country != actor || UnitMovementRange.IsBusy(area)) return false;
        // Reinforcing an existing local base must not reset its holding round
        // or cancel an independent voyage already assigned to another wave.
        if (actor.AiCampaign.Operations.Any(o => o.Target == target
            && o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion)) return true;
        var previous = actor.AiCampaign.Operations.FirstOrDefault(o => o.Kind == AiOperationKind.Landing);
        var landed = previous == null ? new AiOperation(AiOperationKind.Landing, target, target, turn, turn, 0, 0)
            : previous with { Origin = target, Target = target, LastProgressTurn = turn, BestDistance = 0, TargetHp = 0 };
        var reached = ReachedOperation(landed, actor, scene, turn);
        var state = AiLongTermLifecycle.Record(actor.AiCampaign, previous ?? landed,
            AiPlanOutcome.Transitioned, turn, "actual landing completed; independent local development begins", reached);
        var next = AiLongTermLifecycle.Publish(state,
            state.Operations.Where(o => o.Kind != AiOperationKind.Landing
                && !((o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion) && o.Target == target))
                .Append(reached), regional: false, turn) with { LandingLossTurn = -1 };
        LogPlanChanges(actor, next);
        actor.AiCampaign = next;
        return true;
    }

    private static AiOperation ReachedOperation(AiOperation operation, CCountry actor, CScene scene, int turn) =>
        AiLongTermLifecycle.Reached(operation, new LivePlanWorld(g_GameManager, scene, actor, turn));

    private static ActionNode Node(TacticalProposal p) => new()
    {
        actionType = p.Action switch
        {
            AiAction.Attack => ActionNode.ATTACK_NODE, AiAction.Front => ActionNode.MOVE_FRONT_NODE,
            AiAction.Card => ActionNode.CARD_NODE, _ => ActionNode.MOVE_NODE
        },
        startAreaId = p.Source, targetAreaId = p.Target, armyIndex = p.Slot,
        cardId = p.Card == null ? INVALID_CARD : (CARD_ID)p.Card.Id
    };

    private void AcknowledgeCard()
    {
        if (receipt is not { } paid) return;
        if (country.GetCardTimes(paid.Card.Id) > paid.Times)
        {
            country.AiBudget.MoneySpent[(int)paid.Card.Category] += Math.Max(0, paid.Money - country.money);
            country.AiBudget.IndustrySpent[(int)paid.Card.Category] += Math.Max(0, paid.Industry - country.industry);
            if (paid.Card.Category == AiSpend.Strike)
                country.AiBudget.Strikes[paid.Card.Area] = country.AiBudget.Strikes.GetValueOrDefault(paid.Card.Area) + 1;
        }
        receipt = null;
    }

    private void ReleasePlan()
    {
        cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
        capture?.Dispose(); capture = null; job = null; plan = null; proposalIndex = 0;
    }

    private void TraceMaritime(TacticalProposal proposal, IEnumerable<TacticalCommand> commands)
    {
        if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") != "1") return;
        var submitted = commands.ToArray();
        var departures = submitted.Where(c => c.Action == AiAction.Move && c.Embarkation && !capture.Snapshot.Areas[c.Source].Sea).ToArray();
        var moves = submitted.Where(c => c.Action == AiAction.Move && c.Destination >= 0
            && capture.Snapshot.Areas[c.Source].Sea
            && capture.Snapshot.Areas[c.Source].Units.Any(u => u.Key == c.UnitKey && u.Definition.IsNavy())).ToArray();
        if (moves.Length == 0 && departures.Length == 0) return;
        var board = TacticalLongTermPlanning.Prepare(capture.Snapshot with { CampaignState = country.AiCampaign }, CancellationToken.None);
        var access = TacticalLandingAccess.Resolve(board);
        foreach (var departure in departures)
        {
            var source = board.Areas[departure.Source];
            Log($"EMBARK DECISION [{country.id}] turn={contextTurn} source={departure.Source} destination={departure.Destination} "
                + $"adjacentEnemy={source.Neighbors.Any(id => !board.Areas[id].Sea && board.Areas[id].Owner >= 0 && board.Areas[id].Alliance != board.Alliance)} "
                + $"landEnemyDistance={access.Departure?.NearestEnemy(source.Id)} willingness={access.Departure?.NormalLikelihood(source.Id):0.00} "
                + $"bypass={departure.LandingBypassTarget} encirclement={departure.EncirclementTarget} reason={proposal.Reason}");
        }
        foreach (var move in moves)
        {
            var source = board.Areas[move.Source];
            var unit = source.Units.First(u => u.Key == move.UnitKey);
            var cluster = board.LandingRegion?.ClusterAt(source.Id);
            var rules = new TacticalRules(board with { Policy = board.Policy with { OccupationThreatMode = 1 } },
                CancellationToken.None, 100000);
            var before = TacticalOccupation.Assess(rules, source, source, unit);
            var after = TacticalOccupation.Assess(rules, source, board.Areas[move.Destination], unit);
            Log($"NAVAL INTENT [{country.id}] turn={contextTurn} reason={proposal.Reason} unit={unit.Definition.name} "
                + $"{move.Source}->{move.Destination} depth={cluster?.FaceDepth[move.Source]}->{cluster?.FaceDepth[move.Destination]} "
                + $"damage={before.Damage:0.0}->{after.Damage:0.0} complete={before.Complete}/{after.Complete} "
                + $"faces={string.Join(',', cluster?.Faces ?? [])} fireTarget={board.Campaign?.FireSupportTarget}");
        }
    }

    internal void Reset()
    {
        if (country != null && (country.id == "ru" || Environment.GetEnvironmentVariable("WC2_AI_RESET_TRACE") == "1"))
            Log($"TACTICAL RESET actor={country.id} turn={contextTurn} managerTurn={manager.currentTurnNumMinusOne} revision={manager.ActionRevision} captureRevision={capture?.Revision} job={(job != null ? (job.IsCanceled ? "canceled" : job.IsCompleted ? "done" : "running") : "none")} batch={(batch != null)} stack={new StackTrace(1, true).GetFrame(0)?.GetMethod()?.Name}");
        FlushBudget();
        ReleasePlan(); receipt = null; country = null; Status = "idle";
        captureContext = null; planningCache = null; contextTurn = -1;
        rearCommand.Reset();
        batch = null; pendingFoothold = -1; Continuing = false;
        replanAfterRecruit = false;
        activeBatchRecruitsForCombat = false;
        finishingTurn = false; finalStacks.Clear();
    }

    internal void FlushBudget()
    {
        if (country != null && receipt is { } pending && country.GetCardTimes(pending.Card.Id) > pending.Times)
            AcknowledgeCard();
    }
}
