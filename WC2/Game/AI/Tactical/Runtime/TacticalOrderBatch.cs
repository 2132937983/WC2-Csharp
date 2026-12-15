namespace WC2.AI;

/// <summary>One submitted tactical sequence, executed through normal game actions.
/// Each step checks legality; uncertain results reopen tactical ordering.
/// Risk growth, changed ownership,
/// invalid routes or unexpected external actions cancel the remaining sequence.</summary>
internal sealed partial class TacticalOrderBatch
{
    private readonly CGameManager manager;
    private readonly CScene scene;
    private readonly CCountry owner;
    private readonly int turn;
    private readonly List<TacticalCommand> commands;
    private readonly TacticalLiveBoard live;
    private readonly PlayerMovementOrder route = new();
    private long expectedRevision;
    private int dispatched;
    private readonly bool followCamera;
    private readonly bool adaptive;
    private bool outcomeReviewPending;
    private (int Target, CArmy Defender, int Dice)? pendingCombatObservation;
    private (int Key, int Area, TacticalUnit Template, HashSet<CArmy> Before)? pendingProduced;
    internal bool Continuing { get; private set; }
    internal TacticalCard LastCard { get; private set; }
    internal bool AppliedImmediate { get; private set; }
    internal int SupportUnitKey { get; }
    internal int OutcomeReviewCount { get; private set; }
    internal int LiveForecastComputations => live.ForecastComputations;

    internal TacticalOrderBatch(CGameManager manager, CScene scene, CCountry owner, TacticalSnapshot board,
        Dictionary<int, CArmy> bindings, IEnumerable<TacticalCommand> commands, bool followCamera = true)
    {
        this.manager = manager; this.scene = scene; this.owner = owner;
        turn = manager.currentTurnNumMinusOne; expectedRevision = manager.ActionRevision;
        this.commands = commands.Take(256).ToList();
        SupportUnitKey = this.commands.Count == 1 && this.commands[0].Action == AiAction.Move
            ? this.commands[0].UnitKey : -1;
        this.followCamera = followCamera;
        adaptive = board.AdaptivePlanning;
        outcomeReviewPending = this.commands.Any(c => c.Action == AiAction.Attack);
        live = new(manager, scene, board, bindings);
    }

    internal AiPoll? Poll(CCountry actor)
    {
        if (actor != owner || turn != manager.currentTurnNumMinusOne || expectedRevision != manager.ActionRevision
            || owner.defeated || manager.result) return null;
        if (!owner.IsActionFinish()) return new(true, null);
        if (pendingProduced is { } product)
        {
            var area = scene.GetArea(product.Area);
            if (area?.country != owner) return null;
            if (UnitMovementRange.IsBusy(area)) return new(true, null);
            var produced = Enumerable.Range(0, area.armyCount).Select(area.GetArmy)
                .Where(u => !product.Before.Contains(u) && u.basicAbilities.id == product.Template.Definition.id).ToArray();
            if (produced.Length != 1 || !live.BindProduced(product.Key, produced[0], product.Template, product.Area)) return null;
            pendingProduced = null;
        }
        var slice = System.Diagnostics.Stopwatch.StartNew();
        while (commands.Count > 0)
        {
            if (slice.Elapsed.TotalMilliseconds >= 2) return new(true, null);
            var command = commands[0];
            if (route.IsActive)
            {
                CountryAction hop = null;
                route.Advance(scene, owner, turn, action => hop = action);
                if (hop != null)
                {
                    // The initial route check cannot authorize leaving every
                    // intermediate stack. A later hop may take its last screen.
                    var step = command with { Source = hop.startAreaId, Target = hop.targetAreaId, Destination = hop.targetAreaId };
                    var remaining = new[] { step }.Concat(commands.Skip(1)).ToArray();
                    if (adaptive && !live.AllowsCoverDeparture(remaining))
                    {
                        Log($"Tactical AI [{owner.id}] keep last close-counter screen at route hop {hop.startAreaId}->{hop.targetAreaId}");
                        return null;
                    }
                    return Dispatch(new ActionNode { actionType = ActionNode.MOVE_NODE,
                        startAreaId = hop.startAreaId, targetAreaId = hop.targetAreaId, armyIndex = hop.armyIndex });
                }
                if (route.IsActive) return new(true, null);
                if (!live.Locate(command.UnitKey, command.Destination, out int end, out _) || end != command.Destination) return null;
                commands.RemoveAt(0);
                continue;
            }
            if (adaptive && DropCompletedStep(command)) continue;
            // Deterministic steps retain the accepted plan. Only the initial
            // boundary and settled uncertain outcomes reopen tactical ordering.
            if (!adaptive || outcomeReviewPending)
            {
                int suppressionTarget = adaptive ? ReadSuppressionOpportunity() : -1;
                int focus = adaptive && command.ReviewRecruitTarget >= 0 ? command.ReviewRecruitTarget
                    : commands.FirstOrDefault(c => c.Action == AiAction.Attack)?.Target ?? -1;
                if (adaptive) { outcomeReviewPending = false; OutcomeReviewCount++; }
                bool allowOrdinary = adaptive && (command.Action == AiAction.Move || command.Card?.Recruit != null || suppressionTarget == focus);
                if (PromoteFinisher(focus, allowOrdinary)
                    || adaptive && suppressionTarget == focus && PromoteAfterSuppression(focus))
                    command = commands[0];
            }
            if (command.Action == AiAction.Card && command.UnitKey < 0 && command.Card is { } areaCard)
            {
                if (command.ReviewRecruitTarget >= 0)
                {
                    if (!adaptive && !HasDefender(command.ReviewRecruitTarget)) return null;
                    if (!adaptive && PromoteFinisher(command.ReviewRecruitTarget, true)) continue;
                }
                var area = scene.GetArea(command.Target);
                var definition = CObjectDef.Instance().GetCardDef((CARD_ID)areaCard.Id);
                if (area == null || !area.info.enable || area.country?.IsSpectator == true || !owner.CanBuyCard(definition)) return null;
                if (command.RequiresSparseEnemyArea && !TacticalExpansionDensity.Assess(scene, owner, area.id).Sparse(owner.Ai.Policy)) return null;
                // Air operations may target a foreign area. Ordinary building
                // and draft commands still require an already-owned target.
                bool remote = definition.effects.Any(e => e is AirborneDeployEffectDef or StrategicStrikeEffectDef);
                if (area.country != owner && (!remote || area.country != null
                    && (area.country.alliance == owner.alliance))) return null;
                if (UnitMovementRange.IsBusy(area)) return new(true, null);
                if (!owner.CheckCardTargetArea(definition, area.id)) return null;
                if (command.ProducesUnitKey < -1)
                {
                    if (areaCard.Recruit == null) return null;
                    pendingProduced = (command.ProducesUnitKey, area.id, areaCard.Recruit,
                        Enumerable.Range(0, area.armyCount).Select(area.GetArmy).ToHashSet());
                }
                LastCard = areaCard;
                if (ActionOutcomeRules.RequiresObservation(ActionOutcomeRules.Card(definition))) RememberCombatTarget(command.Target);
                commands.RemoveAt(0);
                return Dispatch(new ActionNode { actionType = ActionNode.CARD_NODE, startAreaId = area.id,
                    targetAreaId = area.id, armyIndex = 0, cardId = (CARD_ID)areaCard.Id }, ActionOutcomeRules.Card(definition));
            }
            if (!live.Locate(command.UnitKey, command.Source, out int source, out int slot)) return null;
            var army = live.Unit(command.UnitKey);
            if (scene.GetArea(source).country != owner || !scene.GetArea(source).info.enable) return null;
            if (UnitMovementRange.IsBusy(scene.GetArea(source))) return new(true, null);
            if (command.Action == AiAction.Move)
            {
                if (adaptive && !live.AllowsCoverDeparture(commands))
                {
                    Log($"Tactical AI [{owner.id}] keep last close-counter screen before move {source}->{command.Destination}");
                    return null;
                }
                if (adaptive && source == command.Destination)
                {
                    commands.RemoveAt(0);
                    continue;
                }
                var destination = scene.GetArea(command.Destination);
                if (!scene.GetArea(source).info.sea && destination?.info.sea == true && !army.IsNavy()
                    && (!command.Embarkation || !scene.CheckAdjacent(source, destination.id)
                        || (command.EncirclementTarget >= 0
                            ? !TacticalCoastalEncirclement.CanComplete(scene, owner, source, destination.id, command.EncirclementTarget)
                            : command.LandingBypassTarget >= 0 ? !live.AllowsLandingBypass(command.LandingBypassTarget)
                            : TacticalTransportPlanner.HasLandObjective(scene, owner, source, army)))) return null;
                if (!route.BeginMove(scene, owner, source, command.Destination, slot, turn)) return null;
                continue;
            }
            if (command.Action == AiAction.Attack)
            {
                if (adaptive && !live.AllowsCoverDeparture(commands))
                {
                    Log($"Tactical AI [{owner.id}] keep last close-counter screen before attack/occupation {source}->{command.Target}");
                    return null;
                }
                if (!live.Forecast(command, owner, out source, out slot, out var current)
                    || current.Counter > Math.Max(5, command.ExpectedCounter * 1.5 + 3)
                    || current.DeathChance > Math.Max(.2, command.ExpectedDeath + .15)) return null;
                commands.RemoveAt(0);
                RememberCombatTarget(command.Target);
                return Dispatch(new ActionNode { actionType = ActionNode.ATTACK_NODE,
                    startAreaId = source, targetAreaId = command.Target, armyIndex = slot }, ActionOutcomeRules.Attack(army.basicAbilities));
            }
            if (command.Action == AiAction.Hold)
            {
                commands.RemoveAt(0);
                if (!army.active) continue;
                owner.Action(new CountryAction(CountryAction.INACTIVATE_ACTION, NO_CARD, source, source, slot));
                AppliedImmediate = true;
                expectedRevision++;
                continue;
            }
            if (command.Action == AiAction.Front)
            {
                commands.RemoveAt(0);
                if (slot > 0)
                {
                    owner.Action(new CountryAction(CountryAction.MOVE_FRONT_ACTION, NO_CARD, source, source, slot));
                    AppliedImmediate = true;
                }
                continue;
            }
            if (command.Action == AiAction.Card && command.Card is { } card)
            {
                var embark = commands.FirstOrDefault(c => c.UnitKey == command.UnitKey && c.Embarkation);
                if (card.Buff == (int)CARRIER && embark != null && !scene.GetArea(source).info.sea
                    && (embark.EncirclementTarget >= 0
                        ? !TacticalCoastalEncirclement.CanComplete(scene, owner, source, embark.Destination, embark.EncirclementTarget)
                        : embark.LandingBypassTarget >= 0 ? !live.AllowsLandingBypass(embark.LandingBypassTarget)
                        : TacticalTransportPlanner.HasLandObjective(scene, owner, source, army))) return null;
                var definition = CObjectDef.Instance().GetCardDef((CARD_ID)card.Id);
                if (!owner.CanBuyCard(definition) || !owner.CheckCardTargetArmy(definition, source, slot)) return null;
                LastCard = card;
                if (ActionOutcomeRules.RequiresObservation(ActionOutcomeRules.Card(definition))) RememberCombatTarget(source);
                commands.RemoveAt(0);
                return Dispatch(new ActionNode { actionType = ActionNode.CARD_NODE,
                    startAreaId = source, targetAreaId = source, armyIndex = slot, cardId = (CARD_ID)card.Id }, ActionOutcomeRules.Card(definition));
            }
            return null;
        }
        return null;
    }

    private AiPoll Dispatch(ActionNode action, ActionRandomness randomness = ActionRandomness.None)
    {
        if (adaptive && ActionOutcomeRules.RequiresObservation(randomness)) outcomeReviewPending = true;
        Continuing = dispatched++ > 0 || !followCamera;
        expectedRevision++;
        if (!manager.SkipMode || dispatched == 1 || commands.Count == 0)
            Log($"Tactical AI [{owner.id}] batch {action.startAreaId}->{action.targetAreaId}, {commands.Count} orders left, support={SupportUnitKey}");
        return new(false, action);
    }
}
