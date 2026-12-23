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
    private readonly bool organized;
    private readonly Dictionary<long, long> commandOwners = new();
    private AiForceState forceState;
    private bool outcomeReviewPending;
    // Buying a unit enhancement (notably a transport card) increments the
    // scene action revision.  That revision is produced by this batch itself,
    // so it must not invalidate the remaining move in the same sequence.
    // External changes still invalidate the batch as before.
    private bool revisionChangedByCard;
    private readonly Dictionary<int, int> landingCounts = new();
    private readonly int landingBatchSize;
    private (int Target, CArmy Defender, int Dice)? pendingCombatObservation;
    private (long Key, int Area, TacticalUnit Template, HashSet<CArmy> Before, long Cluster)? pendingProduced;
    internal bool Continuing
    {
        get; private set;
    }
    internal TacticalCard LastCard
    {
        get; private set;
    }
    internal bool AppliedImmediate
    {
        get; private set;
    }
    internal long SupportUnitKey
    {
        get;
    }
    internal int OutcomeReviewCount
    {
        get; private set;
    }
    internal int LiveForecastComputations => live.ForecastComputations;

    internal TacticalOrderBatch(CGameManager manager, CScene scene, CCountry owner, TacticalSnapshot board,
        Dictionary<long, CArmy> bindings, IEnumerable<TacticalCommand> commands, bool followCamera = true)
    {
        this.manager = manager;
        this.scene = scene;
        this.owner = owner;
        organized = owner.Ai.OrganizedPlanning;
        forceState = owner.AiCampaign.Forces;
        if (organized)
            foreach (var cluster in forceState.Clusters)
                foreach (long id in cluster.Units) commandOwners.Add(id, cluster.Id);
        turn = manager.currentTurnNumMinusOne;
        expectedRevision = manager.ActionRevision;
        this.commands = (board.Campaign?.SeaControl?.ProtectEmbarkation(commands.Take(256))
            ?? commands.Take(256).ToArray()).ToList();
        if (organized)
            this.commands = this.commands.Select(c => c.ClusterId == 0 && c.UnitKey > 0
                ? c with { ClusterId = commandOwners.GetValueOrDefault(c.UnitKey) } : c).ToList();
        SupportUnitKey = this.commands.Count == 1 && this.commands[0].Action == AiAction.Move
            ? this.commands[0].UnitKey : -1;
        this.followCamera = followCamera;
        adaptive = board.AdaptivePlanning;
        landingBatchSize = board.Policy.LandingBatchSize;
        outcomeReviewPending = this.commands.Any(c => c.Action == AiAction.Attack);
        live = new(manager, scene, board, bindings);
    }

    internal AiPoll? Poll(CCountry actor)
    {
        if (actor != owner || turn != manager.currentTurnNumMinusOne || expectedRevision != manager.ActionRevision
            || owner.defeated || manager.result)
        {
            if (actor == owner && turn == manager.currentTurnNumMinusOne
                && !owner.defeated && !manager.result
                && revisionChangedByCard && expectedRevision != manager.ActionRevision)
            {
                expectedRevision = manager.ActionRevision;
                revisionChangedByCard = false;
            }
            else
            {
                if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1" && actor == owner
                    && expectedRevision != manager.ActionRevision)
                    Log($"BATCH INVALIDATED [{owner.id}] turn={turn} expectedRevision={expectedRevision} actual={manager.ActionRevision} remaining={commands.Count}");
                return null;
            }
        }
        else if (revisionChangedByCard)
        {
            // Some card effects are committed without changing the revision
            // (for example in skip mode).  Do not let the one-shot exception
            // survive into a later, unrelated external update.
            revisionChangedByCard = false;
        }
        if (!owner.IsActionFinish())
            return new(true, null);
        if (organized && !ReferenceEquals(forceState, owner.AiCampaign.Forces)) return null;
        if (pendingProduced is { } product)
        {
            var area = scene.GetArea(product.Area);
            if (area?.country != owner)
                return null;
            if (UnitMovementRange.IsBusy(area))
                return new(true, null);
            var produced = Enumerable.Range(0, area.armyCount).Select(area.GetArmy)
                .Where(u => !product.Before.Contains(u) && u.basicAbilities.id == product.Template.Definition.id).ToArray();
            if (produced.Length != 1 || !live.BindProduced(product.Key, produced[0], product.Template, product.Area))
                return null;
            if (organized && product.Cluster > 0)
            {
                long id = produced[0].instanceId;
                if (!forceState.Clusters.Any(c => c.Id == product.Cluster) || commandOwners.ContainsKey(id)) return null;
                forceState = forceState with { Clusters = forceState.Clusters.Select(c => c.Id == product.Cluster
                    ? c with { Units = c.Units.Append(id).Order().ToArray() } : c).ToArray() };
                owner.AiCampaign = owner.AiCampaign with { Forces = forceState };
                commandOwners[id] = product.Cluster;
            }
            pendingProduced = null;
        }
        var slice = System.Diagnostics.Stopwatch.StartNew();
        while (commands.Count > 0)
        {
            if (slice.Elapsed.TotalMilliseconds >= 2)
                return new(true, null);
            var command = commands[0];
            if (organized && command.UnitKey != -1 && live.Unit(command.UnitKey) is { } commanded
                && (command.ClusterId <= 0 || commandOwners.GetValueOrDefault(commanded.instanceId) != command.ClusterId))
                return null;
            if (route.IsActive)
            {
                CountryAction hop = null;
                route.Advance(scene, owner, turn, action => hop = action);
                if (hop != null)
                {
                    // The initial route check cannot authorize leaving every
                    // intermediate stack. A later hop may take its last screen.
                    var step = command with
                    {
                        Source = hop.startAreaId,
                        Target = hop.targetAreaId,
                        Destination = hop.targetAreaId
                    };
                    var remaining = new[] { step }.Concat(commands.Skip(1)).ToArray();
                    if (adaptive && !live.AllowsCoverDeparture(remaining))
                    {
                        Log($"Tactical AI [{owner.id}] keep last close-counter screen at route hop {hop.startAreaId}->{hop.targetAreaId}");
                        return null;
                    }
                    return Dispatch(new ActionNode
                    {
                        actionType = ActionNode.MOVE_NODE,
                        startAreaId = hop.startAreaId,
                        targetAreaId = hop.targetAreaId,
                        armyIndex = hop.armyIndex
                    });
                }
                if (route.IsActive)
                    return new(true, null);
                if (!live.Locate(command.UnitKey, command.Destination, out int end, out _) || end != command.Destination)
                    return null;
                commands.RemoveAt(0);
                continue;
            }
            if (adaptive && DropCompletedStep(command))
                continue;
            // Deterministic steps retain the accepted plan. Only the initial
            // boundary and settled uncertain outcomes reopen tactical ordering.
            if (!adaptive || outcomeReviewPending)
            {
                int suppressionTarget = adaptive ? ReadSuppressionOpportunity() : -1;
                int focus = adaptive && command.ReviewRecruitTarget >= 0 ? command.ReviewRecruitTarget
                    : commands.FirstOrDefault(c => c.Action == AiAction.Attack)?.Target ?? -1;
                if (adaptive)
                {
                    outcomeReviewPending = false;
                    OutcomeReviewCount++;
                }
                bool allowOrdinary = adaptive && (command.Action == AiAction.Move || command.Card?.Recruit != null || suppressionTarget == focus);
                if (PromoteFinisher(focus, allowOrdinary)
                    || adaptive && suppressionTarget == focus && PromoteAfterSuppression(focus))
                    command = commands[0];
            }
            if (command.Action == AiAction.Card && command.UnitKey < 0 && command.Card is { } areaCard)
            {
                if (!live.AllowsMaritimePurchase(areaCard, owner))
                    return null;
                if (command.ReviewRecruitTarget >= 0)
                {
                    if (!adaptive && !HasDefender(command.ReviewRecruitTarget))
                        return null;
                    if (!adaptive && PromoteFinisher(command.ReviewRecruitTarget, true))
                        continue;
                }
                var area = scene.GetArea(command.Target);
                var definition = CObjectDef.Instance().GetCardDef((CARD_ID)areaCard.Id);
                if (area == null || !area.info.enable || area.country?.IsSpectator == true || !owner.CanBuyCard(definition))
                    return null;
                if (command.RequiresSparseEnemyArea && !TacticalExpansionDensity.Assess(scene, owner, area.id).Sparse(owner.Ai.Policy))
                    return null;
                // Air operations may target a foreign area. Ordinary building
                // and draft commands still require an already-owned target.
                bool remote = definition.effects.Any(e => e is AirborneDeployEffectDef or StrategicStrikeEffectDef);
                if (area.country != owner && (!remote || area.country != null
                    && (area.country.alliance == owner.alliance)))
                    return null;
                if (UnitMovementRange.IsBusy(area))
                    return new(true, null);
                if (!owner.CheckCardTargetArea(definition, area.id))
                    return null;
                if (command.ProducesUnitKey < -1)
                {
                    if (areaCard.Recruit == null)
                        return null;
                    pendingProduced = (command.ProducesUnitKey, area.id, areaCard.Recruit,
                        Enumerable.Range(0, area.armyCount).Select(area.GetArmy).ToHashSet(), command.ClusterId);
                }
                LastCard = areaCard;
                if (ActionOutcomeRules.RequiresObservation(ActionOutcomeRules.Card(definition)))
                    RememberCombatTarget(command.Target);
                commands.RemoveAt(0);
                return Dispatch(new ActionNode
                {
                    actionType = ActionNode.CARD_NODE,
                    startAreaId = area.id,
                    targetAreaId = area.id,
                    armyIndex = 0,
                    cardId = (CARD_ID)areaCard.Id
                }, ActionOutcomeRules.Card(definition));
            }
            if (!live.Locate(command.UnitKey, command.Source, out int source, out int slot))
                return null;
            var army = live.Unit(command.UnitKey);
            if (scene.GetArea(source).country != owner || !scene.GetArea(source).info.enable)
                return null;
            if (UnitMovementRange.IsBusy(scene.GetArea(source)))
                return new(true, null);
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
                if (adaptive && destination?.info.sea == true
                    && !live.AllowsVoyageMove(source, command.Destination, command.UnitKey))
                {
                    if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1")
                        Log($"TRANSPORT VOYAGE BLOCKED [{owner.id}] {source}->{command.Destination} unit={command.UnitKey} carrier="
                            + (army.cards & (1 << (int)CARRIER)));
                    return null;
                }
                bool landingStep = adaptive && scene.GetArea(source).info.sea && destination?.info.sea == false && !army.IsNavy();
                if (landingStep && (landingCounts.GetValueOrDefault(command.Destination) >= landingBatchSize
                    || !live.AllowsLandingSpace(source, command.Destination, command.UnitKey, owner)))
                    return null;
                if (command.Embarkation && command.RequiresEmbarkEscort && !scene.GetArea(source).info.sea)
                {
                    bool destinationEscort = destination?.country == owner
                        && Enumerable.Range(0, destination.armyCount).Select(destination.GetArmy)
                            .Any(u => u.hp > 0 && u.IsNavy());
                    bool adjacentEscort = live.IsLandingDeparture(source)
                        && Enumerable.Range(0, scene.GetNumAdjacentAreas(destination.id))
                            .Select(i => scene.GetArea(scene.GetAdjacentAreaID(destination.id, i)))
                            .Any(a => a.info.sea && a.country == owner
                                && Enumerable.Range(0, a.armyCount).Select(a.GetArmy)
                                    .Any(u => u.hp > 0 && u.IsNavy()));
                    if (!destinationEscort && !adjacentEscort)
                        return null;
                }
                if (!scene.GetArea(source).info.sea && destination?.info.sea == true && !army.IsNavy()
                    && (!command.Embarkation || !scene.CheckAdjacent(source, destination.id)
                        || (command.EncirclementTarget >= 0
                            ? !TacticalCoastalEncirclement.CanComplete(scene, owner, source, destination.id, command.EncirclementTarget)
                            : command.LandingBypassTarget >= 0 ? !live.AllowsLandingBypass(command.LandingBypassTarget, source)
                            : !live.IsLandingDeparture(source, army, command.LandingObjective)
                                && TacticalTransportPlanner.HasLandObjective(scene, owner, source, army))))
                {
                    if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1")
                        Log($"TRANSPORT MOVE BLOCKED [{owner.id}] {source}->{command.Destination} unit={command.UnitKey} "
                            + $"bypass={command.LandingBypassTarget} landObjective={TacticalTransportPlanner.HasLandObjective(scene, owner, source, army)}");
                    return null;
                }
                if (!route.BeginMove(scene, owner, source, command.Destination, slot, turn))
                    return null;
                if (landingStep)
                    landingCounts[command.Destination] = landingCounts.GetValueOrDefault(command.Destination) + 1;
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
                    || current.DeathChance > Math.Max(.2, command.ExpectedDeath + .15))
                    return null;
                commands.RemoveAt(0);
                RememberCombatTarget(command.Target);
                return Dispatch(new ActionNode
                {
                    actionType = ActionNode.ATTACK_NODE,
                    startAreaId = source,
                    targetAreaId = command.Target,
                    armyIndex = slot
                }, ActionOutcomeRules.Attack(army.basicAbilities));
            }
            if (command.Action == AiAction.Hold)
            {
                commands.RemoveAt(0);
                if (!army.active)
                    continue;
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
                if (!live.AllowsMaritimePurchase(card, owner))
                {
                    if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1") Log($"TRANSPORT CARD BLOCKED funding [{owner.id}] area={command.Source} unit={command.UnitKey} card={card.Id}");
                    return null;
                }
                var embark = commands.FirstOrDefault(c => c.UnitKey == command.UnitKey && c.Embarkation);
                if (adaptive && card.Buff == (int)CARRIER && embark != null
                    && !live.AllowsVoyageMove(source, embark.Destination, command.UnitKey))
                    {
                        if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1") Log($"TRANSPORT CARD BLOCKED voyage [{owner.id}] area={command.Source} unit={command.UnitKey} card={card.Id}");
                        return null;
                    }
                if (card.Buff == (int)CARRIER && embark != null && !scene.GetArea(source).info.sea
                        && (embark.EncirclementTarget >= 0
                        ? !TacticalCoastalEncirclement.CanComplete(scene, owner, source, embark.Destination, embark.EncirclementTarget)
                            : embark.LandingBypassTarget >= 0 ? !live.AllowsLandingBypass(embark.LandingBypassTarget, source)
                            : !live.IsLandingDeparture(source, army, embark.LandingObjective)
                                && TacticalTransportPlanner.HasLandObjective(scene, owner, source, army)))
                    {
                        if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1") Log($"TRANSPORT CARD BLOCKED land-objective [{owner.id}] area={command.Source} unit={command.UnitKey} card={card.Id}");
                        return null;
                    }
                var definition = CObjectDef.Instance().GetCardDef((CARD_ID)card.Id);
                if (!owner.CanBuyCard(definition) || !owner.CheckCardTargetArmy(definition, source, slot))
                {
                    if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1") Log($"TRANSPORT CARD BLOCKED target [{owner.id}] area={source} slot={slot} unit={command.UnitKey} card={card.Id} canbuy={owner.CanBuyCard(definition)}");
                    return null;
                }
                LastCard = card;
                if (ActionOutcomeRules.RequiresObservation(ActionOutcomeRules.Card(definition)))
                    RememberCombatTarget(source);
                commands.RemoveAt(0);
                return Dispatch(new ActionNode
                {
                    actionType = ActionNode.CARD_NODE,
                    startAreaId = source,
                    targetAreaId = source,
                    armyIndex = slot,
                    cardId = (CARD_ID)card.Id
                }, ActionOutcomeRules.Card(definition));
            }
            return null;
        }
        return null;
    }

    private AiPoll Dispatch(ActionNode action, ActionRandomness randomness = ActionRandomness.None)
    {
        if (Environment.GetEnvironmentVariable("WC2_AI_MARITIME_TRACE") == "1"
            && action.actionType is ActionNode.MOVE_NODE or ActionNode.ATTACK_NODE
            && scene.GetArea(action.startAreaId) is { info.sea: true } seaSource)
        {
            var actor = seaSource.GetArmy(action.armyIndex);
            string stack = string.Join(';', Enumerable.Range(0, seaSource.armyCount).Select(i =>
            {
                var u = seaSource.GetArmy(i);
                return $"{u.basicAbilities.name}:hp={u.hp}:ap={u.movement}:navy={u.IsNavy()}";
            }));
            Log($"SEA ACTION [{owner.id}] turn={turn} action={action.actionType} unit={actor?.basicAbilities.name} {action.startAreaId}->{action.targetAreaId} stack={stack}");
        }
        if (adaptive && ActionOutcomeRules.RequiresObservation(randomness))
            outcomeReviewPending = true;
        Continuing = dispatched++ > 0 || !followCamera;
        // Transport enhancement cards are the one card type whose next
        // command is a movement of the same army.  Allow that movement to
        // survive the card's revision update; other cards retain the normal
        // invalidation/observation boundary.
        if (action.actionType == ActionNode.CARD_NODE && LastCard?.Buff == (int)CARRIER)
            revisionChangedByCard = true;
        expectedRevision++;
        if (!manager.SkipMode || dispatched == 1 || commands.Count == 0)
            Log($"Tactical AI [{owner.id}] batch {action.startAreaId}->{action.targetAreaId}, {commands.Count} orders left, support={SupportUnitKey}");
        return new(false, action);
    }
}
