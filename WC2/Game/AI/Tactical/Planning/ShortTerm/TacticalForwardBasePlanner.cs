namespace WC2.AI;

/// <summary>Capture/airdrop -> reposition -> optional building -> recruit ->
/// fresh unit action. Future units are bound to real spawned objects by the
/// executor; previews grant neither ownership, money nor action points.</summary>
internal static class TacticalForwardBasePlanner
{
    internal const long ActorKey = -1000000;
    private const long RecruitKey = -1000001;

    internal static TacticalProposal Airborne(TacticalSnapshot board, TacticalCard drop, double[] pressure,
        AiBudgetState budget, CancellationToken token)
    {
        if (!board.PostAttackPlanning || drop.Footholds == null || drop.Recruit == null || drop.Deployment == null) return null;
        var target = board.Areas[drop.Area];
        if (!target.Enabled || target.Busy || target.Sea || target.Spectator || target.Owner == board.Country
            || !drop.Deployment.Capture || target.Units.Length > 0 || target.Owner >= 0
                && (target.Alliance == board.Alliance)) return null;
        int travel = new TacticalAirbornePlanner(board, pressure, token).LandTravel(target.Id);
        if (travel <= TacticalUnitStrength.MaximumMovement(drop.Recruit) + board.Policy.AirborneLandSearchOffset) return null;
        var actor = drop.Recruit with { Key = ActorKey, Slot = 0, Active = true };
        var areas = (TacticalArea[])board.Areas.Clone();
        areas[target.Id] = target with { Owner = board.Country, Alliance = board.Alliance, Units = [actor] };
        if (board.AdaptivePlanning && target.Owner != board.Country)
            TacticalDefeatRules.Settle(board, areas, target.Owner, board.Country);
        var prefix = new[] { new TacticalCommand(AiAction.Card, target.Id, target.Id, -1,
            Card: drop, ProducesUnitKey: ActorKey) };
        return ContinueFromEntry(board, areas, target.Id, actor, drop.Footholds, prefix, [drop], pressure, budget, token,
            TacticalPreferences.RemoteAccessValue(target.StrategicValue), drop);
    }

    internal static TacticalProposal Capture(TacticalSnapshot board, TacticalArea source, TacticalUnit unit,
        TacticalFootholdOptions options, double[] pressure, AiBudgetState budget, CancellationToken token,
        TacticalWorkBudget work = null) =>
        ContinueFromEntry(board, board.Areas, source.Id, unit, options, [], [], pressure, budget, token, 35, null, work);

    /// <summary>Shared post-entry capability for sea landings, ordinary captures
    /// and airdrops. Entry commands and their prices are explicit; the remainder
    /// compares legal upgrade/recruit/airport continuations on one treasury.</summary>
    internal static TacticalProposal ContinueFromEntry(TacticalSnapshot board, TacticalArea[] initial, int actorSource, TacticalUnit actor,
        TacticalFootholdOptions options, TacticalCommand[] prefix, TacticalCard[] paid, double[] pressure,
        AiBudgetState budget, CancellationToken token, double access, TacticalCard drop, TacticalWorkBudget work = null)
    {
        var rules = new TacticalRules(board with { Areas = initial }, token, Math.Max(128, board.Policy.PlanningNodes / 4), sharedBudget: work);
        var reachable = rules.Reachable(initial[actorSource], actor);
        TacticalProposal best = null;
        foreach (var option in board.AdaptivePlanning ? TacticalProductionOptions.MinimalRecruitChains(options) : options.Options)
        {
            if (!rules.TryWork()) break;
            if (!reachable.TryGetValue(option.MoveDestination, out var route)) continue;
            var areas = (TacticalArea[])initial.Clone();
            var source = areas[actorSource];
            areas[source.Id] = source with { Units = source.Units.Where(u => u.Key != actor.Key).ToArray() };
            var destination = areas[option.MoveDestination];
            var moved = actor with { Movement = route.Remaining, Slot = destination.Units.Count(u => u.Key != actor.Key) };
            areas[destination.Id] = destination with { Owner = board.Country, Alliance = board.Alliance,
                Units = areas[destination.Id].Units.Where(u => u.Key != actor.Key).Append(moved).ToArray() };
            if (board.AdaptivePlanning && destination.Owner != board.Country)
                TacticalDefeatRules.Settle(board, areas, destination.Owner, board.Country);
            TacticalEncirclement.Refresh(areas, actorSource, destination.Id);
            var site = areas[option.Site];
            if (site.Owner != board.Country || site.Sea || site.Busy || site.Spectator) continue;
            if (option.Builds.Count > 0)
            {
                site = site with { City = option.ProjectedCity >= 0 ? option.ProjectedCity
                        : option.Build.Construction == CITY ? Math.Max(1, site.City) : site.City,
                    Industry = option.ProjectedIndustry >= 0 ? option.ProjectedIndustry
                        : option.Build.Construction == INDUSTRY ? Math.Max(1, site.Industry) : site.Industry };
                areas[site.Id] = site;
            }
            var entryOrders = new List<TacticalCommand>(prefix);
            if (destination.Id != actorSource)
                entryOrders.Add(new(AiAction.Move, actorSource, route.First, actor.Key, destination.Id));
            entryOrders.AddRange(option.Builds.Select(build => new TacticalCommand(AiAction.Card, site.Id, site.Id, -1, Card: build)));
            var sitePurchases = paid.Concat(option.Builds).ToArray();
            if (board.PersistentPlanning && destination.Id != actorSource && entryOrders.Count > 0 && sitePurchases.Length == 0)
            {
                var risk = TacticalOccupation.Assess(rules.Project(board with { Areas = areas }),
                    areas[destination.Id], areas[destination.Id], moved);
                double value = TacticalPreferences.VacantFootholdValue(access, destination);
                if (risk.Complete && risk.Damage < moved.Hp * board.Policy.AdvanceLossTolerance
                    && (best == null || value > best.Score))
                {
                    var first = entryOrders[0];
                    best = new(first.Action, first.Source, first.Target, actor.Slot, actor.Key, value,
                        "take an adjacent vacant foothold", first.Card, Destination: first.Destination,
                        Sequence: new(entryOrders), OperationPriority: initial[actorSource].Sea ? 3 : 0,
                        FootholdTarget: destination.Id);
                }
            }
            foreach (var operation in option.AirOperations ?? [])
            {
                var remaining = board with { Areas = areas, Campaign = null };
                bool affordable = true;
                foreach (var purchase in sitePurchases)
                {
                    if (!budget.Allows(purchase, remaining, board.PersistentPlanning)) { affordable = false; break; }
                    remaining = remaining with { Money = remaining.Money - purchase.Money, Industry = remaining.Industry - purchase.Industry };
                }
                if (!affordable) continue;
                var continuation = new TacticalExpeditionPlanner(remaining, pressure, token).Deployment(operation, budget);
                if (continuation == null) continue;
                var actorRisk = TacticalOccupation.Assess(rules.Project(remaining), areas[destination.Id], areas[destination.Id], moved);
                if (!actorRisk.Complete || actorRisk.Damage >= moved.Hp * board.Policy.AirborneLossTolerance) continue;
                double cost = sitePurchases.Sum(c => (c.Money + c.Industry * 2) * board.Policy.CostWeight * budget.Pressure(c, board.Policy));
                double value = TacticalPreferences.AirportContinuationValue(access, continuation.Score, option.EconomicGain, cost);
                if (value <= 0 || best != null && value <= best.Score) continue;
                var orders = entryOrders.Concat(continuation.Sequence?.Commands
                    ?? [new TacticalCommand(AiAction.Card, operation.Area, operation.Area, -1, Card: operation)]).ToArray();
                if (orders.Length == 0) continue;
                var first = orders[0];
                best = new(first.Action, first.Source, first.Target, drop == null ? actor.Slot : 0,
                    drop == null ? actor.Key : -1, value, "capture airport and continue with airborne foothold",
                    first.Card, Destination: first.Destination, Sequence: new(orders),
                    OperationPriority: board.PersistentPlanning && initial[actorSource].Sea ? 3 : 0,
                    FootholdTarget: board.PersistentPlanning ? destination.Id : -1);
            }
            foreach (var choice in option.Recruits.Choices.Where(c => c.Recruit != null && !c.Recruit.Definition.IsNavy()))
            {
                var draft = new TacticalCard(choice.CardId, site.Id, 0, -1, AiSpend.Reinforcement,
                    choice.Money, choice.Industry, choice.ArmyId, choice.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: choice.Recruit);
                var purchases = sitePurchases.Append(draft).ToArray();
                var remaining = board.PersistentPlanning ? board with { Campaign = null } : board;
                bool affordable = true;
                foreach (var purchase in purchases)
                {
                    if (!budget.Allows(purchase, remaining, board.PersistentPlanning)) { affordable = false; break; }
                    remaining = remaining with { Money = remaining.Money - purchase.Money, Industry = remaining.Industry - purchase.Industry };
                }
                if (!affordable) continue;
                var projected = rules.Project(board with { Areas = areas });
                var recruit = choice.Recruit with { Key = RecruitKey, Slot = site.Units.Length, Active = true };
                if (!projected.CanEnter(site, recruit, board.Country, board.Alliance)) continue;
                var reinforced = (TacticalArea[])areas.Clone();
                reinforced[site.Id] = site with { Units = site.Units.Append(recruit).ToArray() };
                TacticalEncirclement.Refresh(reinforced, site.Id, destination.Id);
                recruit = reinforced[site.Id].Units.First(u => u.Key == RecruitKey);
                var stayingActor = reinforced[destination.Id].Units.First(u => u.Key == actor.Key);
                var observed = board with { Areas = reinforced };
                var activeRules = rules.Project(observed);
                var action = FreshAction(activeRules, site.Id, recruit);
                if (rules.Exhausted) break;
                if (action.Orders.Length == 0 && !TacticalFrontline.Contact(observed, site) && !board.PersistentPlanning) continue;
                var actorRisk = TacticalOccupation.Assess(activeRules, reinforced[destination.Id], reinforced[destination.Id], stayingActor);
                var recruitRisk = action.Risk.Complete ? action.Risk
                    : TacticalOccupation.Assess(activeRules, reinforced[site.Id], reinforced[site.Id], recruit);
                if (!actorRisk.Complete || !recruitRisk.Complete
                    || actorRisk.Damage >= reinforced[destination.Id].Units.Sum(u => u.Hp) * board.Policy.AirborneLossTolerance
                    || recruitRisk.Damage >= reinforced[site.Id].Units.Sum(u => u.Hp) * board.Policy.AirborneLossTolerance) continue;
                double cost = purchases.Sum(c => (c.Money + c.Industry * 2) * board.Policy.CostWeight * budget.Pressure(c, board.Policy));
                double value = TacticalPreferences.FootholdRecruitValue(access, recruit, action.Value, option.Builds.Count,
                    option.EconomicGain, board.Areas[destination.Id].StrategicValue, cost, actor.Movement - route.Remaining);
                if (value <= 0 || best != null && best.Score >= value) continue;
                var orders = new List<TacticalCommand>(entryOrders);
                orders.Add(new(AiAction.Card, site.Id, site.Id, -1, Card: draft,
                    ProducesUnitKey: action.Orders.Length == 0 ? -1 : RecruitKey));
                orders.AddRange(action.Orders);
                if (orders.Count == 0) continue;
                var first = orders[0];
                best = new(first.Action, first.Source, first.Target, drop == null ? actor.Slot : 0,
                    drop == null ? actor.Key : -1, value,
                    drop == null ? "capture build recruit and continue" : "airdrop reposition build recruit and continue",
                    first.Card, Destination: first.Destination, Sequence: new(orders),
                    OperationPriority: board.PersistentPlanning && initial[actorSource].Sea ? 3 : 0,
                    FootholdTarget: board.PersistentPlanning ? destination.Id : -1);
            }
        }
        return best;
    }

    internal static (double Value, TacticalCommand[] Orders, OccupationRisk Risk) FreshAction(TacticalRules rules, int sourceId, TacticalUnit recruit, IReadOnlySet<int> targets = null)
    {
        var board = rules.Snapshot;
        var source = rules.ReadArea(sourceId);
        (double Value, TacticalCommand[] Orders, OccupationRisk Risk) best = (0, [], default);
        if (!recruit.Active || recruit.Movement <= 0) return best;
        foreach (var (id, route) in rules.Reachable(source, recruit))
        {
            if (targets != null && !targets.Contains(id)) continue;
            if (!ActionMovementRules.CanAttack(recruit.Definition.combat.attack, route.Remaining)) continue;
            var origin = rules.ReadArea(id);
            foreach (int targetId in rules.Targets(id, recruit))
            {
                if (targets != null && !targets.Contains(targetId)) continue;
                var target = rules.ReadArea(targetId);
                if (!rules.Hostile(target) || target.Busy || target.Units.Length == 0) continue;
                var forecast = rules.Forecast(origin, target, recruit, target.Units[0]);
                if (forecast.Damage <= 0 || forecast.DeathChance > .2) continue;
                var risk = TacticalAttackAdvance.AfterShot(rules, source, origin, target, recruit, forecast);
                if (!risk.Complete) continue;
                double value = TacticalCombatPlanner.HitUtility(board, rules, origin, target,
                    recruit with { Movement = route.Remaining }, forecast) - (recruit.Movement - route.Remaining) * 4
                    - TacticalAttackAdvance.RiskCost(board, recruit, forecast, risk);
                if (value <= best.Value) continue;
                var orders = new List<TacticalCommand>();
                if (id != sourceId) orders.Add(new(AiAction.Move, sourceId, route.First, recruit.Key, id, FiringTarget: targetId));
                orders.Add(new(AiAction.Attack, id, targetId, recruit.Key,
                    ExpectedCounter: forecast.Counter, ExpectedDeath: forecast.DeathChance));
                best = (value, orders.ToArray(), risk);
            }
            if (rules.Exhausted) break;
        }
        if (best.Orders.Length == 0 && board.PersistentPlanning)
        {
            foreach (var (id, route) in rules.Reachable(source, recruit))
            {
                var target = rules.ReadArea(id);
                if (targets != null && !targets.Contains(id)) continue;
                if (id == sourceId || target.Sea || target.Units.Length > 0
                    || target.Owner >= 0 && !rules.Hostile(target)) continue;
                var areas = (TacticalArea[])board.Areas.Clone();
                areas[sourceId] = source with { Units = source.Units.Where(u => u.Key != recruit.Key).ToArray() };
                areas[id] = target with { Owner = board.Country, Alliance = board.Alliance,
                    Units = [recruit with { Movement = route.Remaining }] };
                var risk = TacticalOccupation.Assess(rules.Project(board with { Areas = areas }), areas[id], areas[id], recruit);
                if (!risk.Complete || risk.Damage >= recruit.Hp * board.Policy.AdvanceLossTolerance) continue;
                double value = TacticalPreferences.FreshCaptureValue(target.StrategicValue)
                    + (rules.WouldEliminate(target, true) ? board.Policy.ExtinctionBonus : 0);
                if (value <= best.Value) continue;
                best = (value, [new(AiAction.Move, sourceId, route.First, recruit.Key, id)], risk);
            }
        }
        return best;
    }
}
