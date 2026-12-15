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
    private readonly TacticalRearCommand rearCommand = new();
    private int pendingFoothold = -1;
    internal bool Continuing { get; private set; }
    // Resume sliced main-thread work within SkipMode's frame budget, but yield
    // immediately for unfinished worker jobs instead of busy-polling them.
    internal bool CanPump => job == null || job.IsCompleted;
    private (TacticalCard Card, int Money, int Industry, int Times)? receipt;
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
                    receipt = (paid, actor.money, actor.industry, actor.GetCardTimes(paid.Id));
                return continuation.Value;
            }
            batch = null;
            pendingFoothold = -1;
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
                Log("Tactical AI stopped: " + (job.Exception?.GetBaseException().Message ?? "cancelled"));
                Reset(); return new(false, null);
            }
            plan = job.GetAwaiter().GetResult();
            if (actor.Ai.PersistentPlanning && plan.CampaignState != null)
            {
                foreach (var operation in plan.CampaignState.StrategicOperations)
                {
                    var previousOperation = actor.AiCampaign.StrategicOperations.FirstOrDefault(o => o.Anchor == operation.Anchor);
                    if (previousOperation?.Target != operation.Target || previousOperation?.Goal != operation.Goal
                        || previousOperation?.Approach != operation.Approach)
                        Log($"Tactical AI [{actor.id}] operation {operation.Goal}/{operation.Approach} anchor={operation.Anchor} target={operation.Target}: {operation.Reason}");
                }
                actor.AiCampaign = plan.CampaignState;
            }
            planningCache = plan.Cache;
            Status = $"{plan.Zones} zones, {plan.ReusedZones} reused, {plan.ReusedThreats} threat projections reused, {plan.Milliseconds:0.0} ms worker time";
        }
        var clock = Stopwatch.StartNew();
        while (proposalIndex < plan.Proposals.Length)
        {
            var candidate = plan.Proposals[proposalIndex++];
            if (Validate(candidate, actor))
            {
                IEnumerable<TacticalCommand> orders = candidate.Sequence?.Commands;
                if (capture.Snapshot.AdaptivePlanning && candidate.Card?.Recruit != null)
                    orders = TacticalDeterministicBatch.Collect(capture.Snapshot, actor.AiBudget, candidate,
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
                    var submitted = orders.ToArray();
                    pendingFoothold = actor.Ai.PersistentPlanning && (capture.Snapshot.Areas[candidate.Source].Sea
                        || candidate.Card?.Deployment != null) ? candidate.FootholdTarget : -1;
                    batch = new(manager, scene, actor, capture.Snapshot, capture.Bindings, submitted,
                        followCamera: submitted.Any(c => c.Action is AiAction.Attack or AiAction.Card));
                    var initial = batch.Poll(actor);
                    if (initial.HasValue)
                    {
                        if (initial.Value.Action != null) CommitFoothold(actor);
                        if (initial.Value.Action?.actionType == ActionNode.MOVE_NODE && batch.SupportUnitKey >= 0)
                            captureContext?.SupportMoved.Add(batch.SupportUnitKey);
                        Continuing = batch.Continuing;
                        if (initial.Value.Action?.actionType == ActionNode.CARD_NODE && batch.LastCard is { } paid)
                            receipt = (paid, actor.money, actor.industry, actor.GetCardTimes(paid.Id));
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
                Log($"Tactical AI [{actor.id}] {candidate.Action} {candidate.Source}->{candidate.Target}: {candidate.Reason} ({plan.Milliseconds:0.0} ms worker, {plan.ReusedZones}/{plan.Zones} zones reused, {plan.ReusedThreats} threats reused)");
                ReleasePlan();
                return new(false, result);
            }
            if (clock.Elapsed.TotalMilliseconds >= actor.Ai.Policy.CaptureMilliseconds) return new(true, null);
        }
        bool settling = capture.Snapshot.Areas.Any(a => a.Owner == capture.Snapshot.Country && a.Busy);
        if (!settling) progress.Complete();
        ReleasePlan();
        return new(settling, null);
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
        var units = new HashSet<int>();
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
        // Complete only after the real ownership change. Keep any already
        // executing post-entry purchase batch intact while changing its task kind.
        bool Completed(AiOperation operation)
        {
            if (operation.Kind != AiOperationKind.Landing || operation.Target < 0 || operation.Target >= scene.areaCount)
                return false;
            var target = scene.GetArea(operation.Target);
            return target.info.enable && !target.info.sea && target.country == actor;
        }
        if (actor.AiCampaign.Operations.Any(Completed))
            actor.AiCampaign = actor.AiCampaign with { Operations = actor.AiCampaign.Operations.Select(operation =>
                Completed(operation) ? ReachedOperation(operation, actor, scene, g_GameManager.currentTurnNumMinusOne)
                : operation).DistinctBy(o => (o.Kind, o.Target)).ToArray() };
        bool Invalid(AiOperation operation)
        {
            if (operation.Kind != AiOperationKind.Landing
                && !(actor.Ai.AdaptivePlanning && operation.Kind == AiOperationKind.Land)) return false;
            if (operation.Target < 0 || operation.Target >= scene.areaCount) return true;
            var target = scene.GetArea(operation.Target);
            if (operation.Kind == AiOperationKind.Land && (target.country == null || target.country == actor)) return true;
            return !target.info.enable || target.info.sea || target.country?.IsSpectator == true
                || target.country != actor && target.country != null
                    && (target.country.alliance == actor.alliance);
        }
        bool InvalidStrategic(TacticalStrategicOperation operation)
        {
            if (!actor.Ai.AdaptivePlanning) return false;
            if (operation.Anchor < 0 || operation.Anchor >= scene.areaCount
                || scene.GetArea(operation.Anchor).country != actor) return true;
            if (operation.Target < 0 || operation.Target >= scene.areaCount) return true;
            var target = scene.GetArea(operation.Target);
            if (!target.info.enable || target.country?.IsSpectator == true) return true;
            if (operation.Approach is StrategicApproach.Withdraw or StrategicApproach.Hold)
                return target.country != actor;
            return target.country == null || target.country == actor
                || target.country.alliance == actor.alliance;
        }
        bool invalidLanding = actor.AiCampaign.Operations.Any(o => o.Kind == AiOperationKind.Landing && Invalid(o));
        if (!actor.AiCampaign.Operations.Any(Invalid) && !actor.AiCampaign.StrategicOperations.Any(InvalidStrategic)) return false;
        bool OwnTarget(int id) => id >= 0 && id < scene.areaCount
            && scene.GetArea(id).info.enable && scene.GetArea(id).country == actor;
        bool cancelBatch = actor.AiCampaign.Operations.Any(o => Invalid(o) && !OwnTarget(o.Target))
            || actor.AiCampaign.StrategicOperations.Any(o => InvalidStrategic(o)
                && !((o.Goal is StrategicGoal.Capture or StrategicGoal.ExpandAdvantage) && OwnTarget(o.Target) && OwnTarget(o.Anchor)));
        actor.AiCampaign = actor.AiCampaign with
        {
            Operations = actor.AiCampaign.Operations.Where(o => !Invalid(o)).ToArray(),
            StrategicOperations = actor.AiCampaign.StrategicOperations.Where(o => !InvalidStrategic(o)).ToArray(),
            LandingLossTurn = invalidLanding ? -1 : actor.AiCampaign.LandingLossTurn
        };
        return cancelBatch;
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
        actor.AiCampaign = actor.AiCampaign with
        {
            Operations = actor.AiCampaign.Operations.Where(o => o.Kind != AiOperationKind.Landing
                && !((o.Kind is AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion) && o.Target == target))
                .Append(ReachedOperation(landed, actor, scene, turn)).ToArray(),
            LandingLossTurn = -1
        };
        return true;
    }

    private static AiOperation ReachedOperation(AiOperation operation, CCountry actor, CScene scene, int turn) => operation with
    {
        Kind = actor.Ai.AdaptivePlanning ? AiOperationKind.BridgeheadExpansion : AiOperationKind.Foothold,
        Origin = operation.Target, BestDistance = 0, LastProgressTurn = Math.Max(operation.LastProgressTurn, turn),
        ExpansionRing = actor.Ai.AdaptivePlanning ? Enumerable.Range(0, scene.GetNumAdjacentAreas(operation.Target))
            .Select(n => scene.GetAdjacentAreaID(operation.Target, n)).Where(id => scene.GetArea(id) is { } area
                && area.info.enable && !area.info.sea && area.country?.IsSpectator != true
               ).Distinct().Order().ToArray() : null,
        RingSecuredTurn = -1, RouteAreas = null, RouteBlocker = -1, RequiresBreakthrough = false
    };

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

    internal void Reset()
    {
        FlushBudget();
        ReleasePlan(); receipt = null; country = null; Status = "idle";
        captureContext = null; planningCache = null; contextTurn = -1;
        rearCommand.Reset();
        batch = null; pendingFoothold = -1; Continuing = false;
    }

    internal void FlushBudget()
    {
        if (country != null && receipt is { } pending && country.GetCardTimes(pending.Card.Id) > pending.Times)
            AcknowledgeCard();
    }
}
