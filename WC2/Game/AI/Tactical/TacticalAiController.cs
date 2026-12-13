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
                if (continuation.Value.Action?.actionType == ActionNode.MOVE_NODE && batch.SupportUnitKey >= 0)
                    captureContext?.SupportMoved.Add(batch.SupportUnitKey);
                Continuing = batch.Continuing;
                if (continuation.Value.Action?.actionType == ActionNode.CARD_NODE && batch.LastCard is { } paid)
                    receipt = (paid, actor.money, actor.industry, actor.GetCardTimes(paid.Id));
                return continuation.Value;
            }
            batch = null;
        }
        if (capture == null)
        {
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
                    batch = new(manager, scene, actor, capture.Snapshot, capture.Bindings, submitted,
                        followCamera: submitted.Any(c => c.Action is AiAction.Attack or AiAction.Card));
                    var initial = batch.Poll(actor);
                    if (initial.HasValue)
                    {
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
                        && (target.country == null || target.country.alliance != actor.alliance
                            && target.country.alliance != (int)NEUTRAL))
                    && actor.CheckCardTargetArea(card, target.id);
            if (action.Card.Category == AiSpend.Strike)
                return target.country != null && target.country.alliance != actor.alliance
                    && target.country.alliance != (int)NEUTRAL && actor.CheckCardTargetArea(card, target.id);
            if (target.country != actor) return false;
            return action.Card.UnitKey >= 0 ? SameUnit(action) && actor.CheckCardTargetArmy(card, target.id, action.Slot)
                : actor.CheckCardTargetArea(card, target.id);
        }
        if (source.country != actor || !SameUnit(action)) return false;
        var unit = source.GetArmy(action.Slot);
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
                && target.country.alliance != actor.alliance && target.country.alliance != (int)NEUTRAL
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
        batch = null; Continuing = false;
    }

    internal void FlushBudget()
    {
        if (country != null && receipt is { } pending && country.GetCardTimes(pending.Card.Id) > pending.Times)
            AcknowledgeCard();
    }
}
