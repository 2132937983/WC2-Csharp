namespace WC2.AI;

/// <summary>Capture/airdrop -> reposition -> optional building -> recruit ->
/// fresh unit action. Future units are bound to real spawned objects by the
/// executor; previews grant neither ownership, money nor action points.</summary>
internal static class TacticalForwardBasePlanner
{
    internal const int ActorKey = -1000000;
    private const int RecruitKey = -1000001;

    internal static TacticalProposal Airborne(TacticalSnapshot board, TacticalCard drop, double[] pressure,
        AiBudgetState budget, CancellationToken token)
    {
        if (!board.PostAttackPlanning || drop.Footholds == null || drop.Recruit == null || drop.Deployment == null) return null;
        var target = board.Areas[drop.Area];
        if (!target.Enabled || target.Busy || target.Sea || target.Spectator || target.Owner == board.Country
            || !drop.Deployment.Capture || target.Units.Length > 0 || target.Owner >= 0
                && (target.Alliance == board.Alliance || target.Alliance == (int)NEUTRAL)) return null;
        int travel = new TacticalAirbornePlanner(board, pressure, token).LandTravel(target.Id);
        if (travel <= TacticalUnitStrength.MaximumMovement(drop.Recruit) + board.Policy.AirborneLandSearchOffset) return null;
        var actor = drop.Recruit with { Key = ActorKey, Slot = 0, Active = true };
        var areas = (TacticalArea[])board.Areas.Clone();
        areas[target.Id] = target with { Owner = board.Country, Alliance = board.Alliance, Units = [actor] };
        var prefix = new[] { new TacticalCommand(AiAction.Card, target.Id, target.Id, -1,
            Card: drop, ProducesUnitKey: ActorKey) };
        return Plan(board, areas, target.Id, actor, drop.Footholds, prefix, [drop], pressure, budget, token,
            85 + Math.Min(80, target.StrategicValue * .3), drop);
    }

    internal static TacticalProposal Capture(TacticalSnapshot board, TacticalArea source, TacticalUnit unit,
        TacticalFootholdOptions options, double[] pressure, AiBudgetState budget, CancellationToken token,
        TacticalWorkBudget work = null) =>
        Plan(board, board.Areas, source.Id, unit, options, [], [], pressure, budget, token, 35, null, work);

    private static TacticalProposal Plan(TacticalSnapshot board, TacticalArea[] initial, int actorSource, TacticalUnit actor,
        TacticalFootholdOptions options, TacticalCommand[] prefix, TacticalCard[] paid, double[] pressure,
        AiBudgetState budget, CancellationToken token, double access, TacticalCard drop, TacticalWorkBudget work = null)
    {
        var rules = new TacticalRules(board with { Areas = initial }, token, Math.Max(128, board.Policy.PlanningNodes / 4), sharedBudget: work);
        var reachable = rules.Reachable(initial[actorSource], actor);
        TacticalProposal best = null;
        foreach (var option in options.Options)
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
            TacticalEncirclement.Refresh(areas, actorSource, destination.Id);
            var site = areas[option.Site];
            if (site.Owner != board.Country || site.Sea || site.Busy || site.Spectator) continue;
            if (option.Build != null)
            {
                site = site with { City = option.Build.Construction == CITY ? Math.Max(1, site.City) : site.City,
                    Industry = option.Build.Construction == INDUSTRY ? Math.Max(1, site.Industry) : site.Industry };
                areas[site.Id] = site;
            }
            foreach (var choice in option.Recruits.Choices.Where(c => c.Recruit != null && !c.Recruit.Definition.IsNavy()))
            {
                var draft = new TacticalCard(choice.CardId, site.Id, 0, -1, AiSpend.Reinforcement,
                    choice.Money, choice.Industry, choice.ArmyId, choice.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: choice.Recruit);
                var purchases = paid.Concat(option.Build == null ? [] : new[] { option.Build }).Append(draft).ToArray();
                var remaining = board;
                bool affordable = true;
                foreach (var purchase in purchases)
                {
                    if (!budget.Allows(purchase, remaining, false)) { affordable = false; break; }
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
                if (action.Orders.Length == 0 && !TacticalFrontline.Contact(observed, site)) continue;
                var actorRisk = TacticalOccupation.Assess(activeRules, reinforced[destination.Id], reinforced[destination.Id], stayingActor);
                var recruitRisk = action.Risk.Complete ? action.Risk
                    : TacticalOccupation.Assess(activeRules, reinforced[site.Id], reinforced[site.Id], recruit);
                if (!actorRisk.Complete || !recruitRisk.Complete
                    || actorRisk.Damage >= reinforced[destination.Id].Units.Sum(u => u.Hp) * board.Policy.AirborneLossTolerance
                    || recruitRisk.Damage >= reinforced[site.Id].Units.Sum(u => u.Hp) * board.Policy.AirborneLossTolerance) continue;
                double military = TacticalUnitStrength.EvaluatePower(recruit) * .5 + recruit.Hp * .1;
                double cost = purchases.Sum(c => (c.Money + c.Industry * 2) * board.Policy.CostWeight * budget.Pressure(c, board.Policy));
                double value = access + Math.Min(80, military) + action.Value + (option.Build == null ? 0 : 15)
                    + Math.Min(40, board.Areas[destination.Id].StrategicValue * .2) - cost
                    - (actor.Movement - route.Remaining) * 4;
                if (value <= 0 || best != null && best.Score >= value) continue;
                var orders = new List<TacticalCommand>(prefix);
                if (destination.Id != actorSource)
                    orders.Add(new(AiAction.Move, actorSource, route.First, actor.Key, destination.Id));
                if (option.Build != null) orders.Add(new(AiAction.Card, site.Id, site.Id, -1, Card: option.Build));
                orders.Add(new(AiAction.Card, site.Id, site.Id, -1, Card: draft,
                    ProducesUnitKey: action.Orders.Length == 0 ? -1 : RecruitKey));
                orders.AddRange(action.Orders);
                if (orders.Count == 0) continue;
                var first = orders[0];
                best = new(first.Action, first.Source, first.Target, drop == null ? actor.Slot : 0,
                    drop == null ? actor.Key : -1, value,
                    drop == null ? "capture build recruit and continue" : "airdrop reposition build recruit and continue",
                    first.Card, Destination: first.Destination, Sequence: new(orders));
            }
        }
        return best;
    }

    private static (double Value, TacticalCommand[] Orders, OccupationRisk Risk) FreshAction(TacticalRules rules, int sourceId, TacticalUnit recruit)
    {
        var board = rules.Snapshot;
        var source = rules.ReadArea(sourceId);
        (double Value, TacticalCommand[] Orders, OccupationRisk Risk) best = (0, [], default);
        foreach (var (id, route) in rules.Reachable(source, recruit))
        {
            if (!ActionMovementRules.CanAttack(recruit.Definition.combat.attack, route.Remaining)) continue;
            var origin = rules.ReadArea(id);
            foreach (int targetId in rules.Targets(id, recruit))
            {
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
                if (id != sourceId) orders.Add(new(AiAction.Move, sourceId, route.First, recruit.Key, id));
                orders.Add(new(AiAction.Attack, id, targetId, recruit.Key,
                    ExpectedCounter: forecast.Counter, ExpectedDeath: forecast.DeathChance));
                best = (value, orders.ToArray(), risk);
            }
            if (rules.Exhausted) break;
        }
        return best;
    }
}
