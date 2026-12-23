namespace WC2.AI;

/// <summary>Execute one geographic naval intent through normal attacks, sea
/// moves and legal purchases. Production compares real matchup benefit rather
/// than a fixed ship class, price ordering or a maximum-HP shopping list.</summary>
internal static class TacticalSeaControlPlanner
{
    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        var control = TacticalSeaControlPlan.Resolve(board, token);
        if (control == null)
            yield break;
        var rules = new TacticalRules(board, token, board.Policy.SeaControlPlanningNodes);
        foreach (var mission in control.Missions)
        {
            if (mission.Operation.Activity == AiPlanActivity.Suspended) continue;
            foreach (var capture in ClearedPorts(board, rules, mission)) yield return capture;
            var approaches = new List<TacticalProposal>();
            foreach (var (source, unit) in mission.Fleet.Where(p => p.Unit.Active && p.Unit.Movement > 0))
            {
                foreach (var target in mission.Enemies)
                {
                    if (!rules.TryWork())
                        yield break;
                    if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, unit.Movement)
                        || !rules.CanTarget(source.Id, unit, target.Id) || target.Busy || target.Units.Length == 0)
                        continue;
                    var forecast = rules.Forecast(source, target, unit, target.Units[0]);
                    double value = TacticalCombatPlanner.HitUtility(board, rules, source, target, unit, forecast);
                    if (value <= 0)
                        continue;
                    yield return new(AiAction.Attack, source.Id, target.Id, unit.Slot, unit.Key, value + 120,
                        "contest regional sea control with useful naval fire", Sequence: new([new(AiAction.Attack,
                            source.Id, target.Id, unit.Key, ExpectedCounter: forecast.Counter, ExpectedDeath: forecast.DeathChance)]), OperationPriority: 2);
                }
                if (mission.Satisfied(board.Policy.SeaControlStrengthRatio))
                    continue;
                foreach (var proposal in Approach(board, rules, source, unit, mission.Enemies.Select(a => a.Id).ToArray(),
                    "concentrate assigned regional navy before landing"))
                    approaches.Add(proposal);
            }
            var formation = new List<TacticalCommand>();
            var projected = board;
            foreach (var approach in approaches)
            {
                var after = TacticalProposalProjection.Apply(projected, approach, rules.Project(projected));
                if (after == null)
                    continue;
                projected = after;
                formation.AddRange(approach.Sequence.Commands);
            }
            if (formation.Count > 0 && SafeArrival(projected, formation, mission, rules))
            {
                var first = formation[0];
                yield return new(AiAction.Move, first.Source, first.Target,
                    board.Areas[first.Source].Units.First(u => u.Key == first.UnitKey).Slot, first.UnitKey,
                    450 + formation.Count * 10, "advance a regional naval formation with real arrival capacity",
                    Destination: first.Destination, Sequence: new(formation), OperationPriority: 2,
                    NavalRegion: mission.Operation.SeaControl.Region);
            }
            if (mission.Satisfied(board.Policy.SeaControlStrengthRatio))
                continue;
            TacticalProposal best = null;
            if (mission.Committed + mission.Allied >= mission.Enemy * board.Policy.SeaControlStrengthRatio)
                continue;
            foreach (var draft in Drafts(board).Where(c => control.MissionDistance(mission, c.Area)
                <= board.Policy.SeaControlReinforcementRadius || control.HomePort(mission, c.Area)))
            {
                if (!rules.TryWork())
                    yield break;
                if (!budget.Allows(draft, board, true) || !rules.CanEnter(board.Areas[draft.Area], draft.Recruit, board.Country, board.Alliance))
                    continue;
                double value = RecruitValue(board, rules, draft, mission.Enemies,
                    Math.Max(0, mission.Enemy * board.Policy.SeaControlStrengthRatio - mission.Committed - mission.Allied));
                if (value <= 0 || best != null && best.Score >= value)
                    continue;
                best = new(AiAction.Card, draft.Area, draft.Area, 0, -1, value + 150,
                    "reinforce regional fleet for naval matchup benefit", draft,
                    Sequence: new([new(AiAction.Card, draft.Area, draft.Area, -1, Card: draft)]), OperationPriority: 2,
                    NavalRegion: mission.Operation.SeaControl.Region);
            }
            if (best != null)
                yield return best;
            if (mission.Operation.SeaControl.Mode != AiSeaControlMode.Oceanic)
                foreach (var capture in PortSupport(board, rules, control, mission, budget))
                    yield return capture;
        }
        foreach (var meeting in control.Assembly)
        {
            var source = board.Areas.FirstOrDefault(a => a.Owner == board.Country && a.Units.Any(u => u.Key == meeting.Key));
            var ship = source?.Units.FirstOrDefault(u => u.Key == meeting.Key);
            if (ship == null || !ship.Active || ship.Movement <= 0)
                continue;
            foreach (var move in Approach(board, rules, source, ship, [meeting.Value],
                "assemble naval cover at the coast before troops embark", exact: true))
                yield return move;
        }
    }

    private static IEnumerable<TacticalProposal> ClearedPorts(TacticalSnapshot board, TacticalRules rules,
        TacticalSeaControlPlan.Mission mission)
    {
        foreach (var (source, ship) in mission.Fleet.Where(p => p.Unit.Active && p.Unit.Movement > 0))
        foreach (int id in source.Neighbors)
        {
            if (!rules.TryWork()) yield break;
            var port = rules.ReadArea(id);
            if (port.Type != PORT || !mission.Sea.Contains(id) || port.Units.Length > 0
                || port.Owner == board.Country || port.Owner >= 0 && !rules.Hostile(port)
                || !rules.CanEnter(port, ship, board.Country, board.Alliance)) continue;
            var proposal = new TacticalProposal(AiAction.Move, source.Id, id, ship.Slot, ship.Key,
                180 + port.StrategicValue, "secure a cleared port within the assigned naval region", Destination: id,
                Sequence: new([new(AiAction.Move, source.Id, id, ship.Key, id)]), OperationPriority: 2,
                NavalRegion: mission.Operation.SeaControl.Region);
            var after = TacticalProposalProjection.Apply(board, proposal, rules);
            if (after == null) continue;
            var lead = after.Areas[id].Units[0];
            var risk = TacticalOccupation.Assess(rules.Project(after), after.Areas[id], after.Areas[id], lead);
            if (!risk.Complete || risk.Damage >= ship.Hp * board.Policy.AdvanceLossTolerance) continue;
            yield return proposal;
        }
    }

    private static bool SafeArrival(TacticalSnapshot projected, IReadOnlyList<TacticalCommand> moves,
        TacticalSeaControlPlan.Mission mission, TacticalRules rules)
    {
        var query = rules.Project(projected);
        double supporting = 0;
        foreach (var area in projected.Areas.Where(a => a.Owner == projected.Country && a.Units.Any(TacticalSeaControlPlan.Navy)))
            foreach (var unit in area.Units.Where(TacticalSeaControlPlan.Navy))
            {
                if (!query.TryWork())
                    return false;
                if (mission.Enemies.Any(enemy => query.CanTarget(area.Id, unit, enemy.Id)))
                    supporting += TacticalUnitStrength.EvaluatePower(unit);
            }
        if (supporting + mission.Allied >= mission.Enemy * projected.Policy.SeaControlStrengthRatio)
            return true;
        foreach (var move in moves)
        {
            var area = projected.Areas[move.Destination];
            var actor = area.Units.First(u => u.Key == move.UnitKey);
            double incoming = 0;
            foreach (var enemy in mission.Enemies)
                foreach (var ship in enemy.Units.Where(TacticalSeaControlPlan.Navy))
                {
                    if (!query.TryWork())
                        return false;
                    if (!query.CanTarget(enemy.Id, ship, area.Id))
                        continue;
                    int hits = ActionMovementRules.AttackOpportunities(ship.Definition.combat.attack,
                        ship.Definition.combat.traits, area.Installation, TacticalUnitStrength.MaximumMovement(ship));
                    incoming += query.Forecast(enemy, area, ship, actor).Damage * hits;
                }
            if (incoming >= actor.Hp * projected.Policy.SeaControlArrivalLossTolerance)
                return false;
        }
        return !rules.Exhausted;
    }

    private static IEnumerable<TacticalProposal> Approach(TacticalSnapshot board, TacticalRules rules, TacticalArea source,
        TacticalUnit ship, int[] targets, string reason, bool exact = false)
    {
        var goals = exact ? targets.ToHashSet() : targets.SelectMany(id => rules.FiringOrigins(id, ship))
            .Where(id => board.Areas[id].Sea && (id == source.Id || rules.CanEnter(board.Areas[id], ship, board.Country, board.Alliance))).ToHashSet();
        if (goals.Count == 0 || goals.Contains(source.Id))
            yield break;
        var incoming = TacticalTopologyIndex.Resolve(board).Incoming;
        var distance = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
        var pending = new Queue<int>();
        foreach (int id in goals)
        {
            distance[id] = 0;
            pending.Enqueue(id);
        }
        while (pending.TryDequeue(out int id))
        {
            if (!rules.TryWork())
                yield break;
            foreach (int previous in incoming[id])
            {
                var area = board.Areas[previous];
                if (!area.Sea || !area.Enabled || area.Spectator || distance[previous] <= distance[id] + 1
                    || previous != source.Id && !rules.CanEnter(area, ship, board.Country, board.Alliance))
                    continue;
                distance[previous] = distance[id] + 1;
                pending.Enqueue(previous);
            }
        }
        var reachable = rules.Reachable(source, ship);
        int destination = reachable.Keys.Where(id => id != source.Id && board.Areas[id].Sea && distance[id] < distance[source.Id])
            .OrderBy(id => distance[id]).ThenBy(id => id).FirstOrDefault(-1);
        if (destination < 0 || rules.Exhausted)
            yield break;
        yield return new(AiAction.Move, source.Id, reachable[destination].First, ship.Slot, ship.Key, 400,
            reason, Destination: destination, Sequence: new([new(AiAction.Move, source.Id, reachable[destination].First,
                ship.Key, destination)]), OperationPriority: 2, NavalRegion: exact ? targets[0] : -1);
    }

    internal static IEnumerable<TacticalCard> Drafts(TacticalSnapshot board) => board.Cards.Where(c => c.Recruit != null
            && c.Deployment == null && TacticalSeaControlPlan.Navy(c.Recruit))
        .Concat((board.Expeditions?.Ports ?? new()).Where(p => board.Areas[p.Key].Owner == board.Country)
            .SelectMany(p => p.Value.Choices.Where(c => c.Recruit != null && TacticalSeaControlPlan.Navy(c.Recruit)).Select(c => Draft(p.Key, c))))
        .DistinctBy(c => (c.Area, c.Id));

    private static TacticalCard Draft(int area, TacticalRecruitCost c) => new(c.CardId, area, 0, -1, AiSpend.Reinforcement,
        c.Money, c.Industry, c.ArmyId, c.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: c.Recruit, Repeatable: c.Repeatable);

    internal static double RecruitValue(TacticalSnapshot board, TacticalRules rules, TacticalCard draft, TacticalArea[] enemies, double deficit)
    {
        var unit = draft.Recruit;
        double output = 0, loss = 0;
        foreach (var enemy in enemies)
            foreach (var target in enemy.Units.Where(TacticalSeaControlPlan.Navy))
            {
                if (!rules.TryWork())
                    return 0;
                var hit = rules.Forecast(board.Areas[draft.Area], enemy, unit, target);
                double benefit = TacticalPreferences.DamageCapability(target, hit);
                if (benefit <= output)
                    continue;
                output = benefit;
                loss = hit.Counter / Math.Max(1, unit.MaxHp) * unit.Value;
            }
        if (output <= 0)
            return 0;
        double useful = Math.Min(deficit, TacticalUnitStrength.EvaluatePower(unit));
        return output * 3 + useful * .5 - loss * board.Policy.LossWeight
            - (draft.Money + draft.Industry * 2d) * board.Policy.SeaControlRecruitCostWeight;
    }

    private static IEnumerable<TacticalProposal> PortSupport(TacticalSnapshot board, TacticalRules rules,
        TacticalSeaControlPlan control, TacticalSeaControlPlan.Mission mission, AiBudgetState budget)
    {
        if (!mission.Home.Quiet)
            yield break; // A threatened mainland keeps its land defenders.
        foreach (int id in mission.Home.Coasts)
        {
            var source = board.Areas[id];
            if (source.Busy)
                continue;
            foreach (var unit in source.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()
                && !(board.GarrisonReserved ?? []).Contains(u.Key)))
                foreach (int portId in source.Neighbors.Where(n => mission.Sea.Contains(n) && board.Areas[n].Type == PORT))
                {
                    if (!rules.TryWork())
                        yield break;
                    var port = board.Areas[portId];
                    if (port.Owner == board.Country || port.Units.Length > 0 || port.Owner >= 0 && !rules.Hostile(port))
                        continue;
                    bool carried = (unit.Cards & (1 << (int)CARRIER)) != 0;
                    var transport = carried ? null : (board.TransportCards ?? []).Concat(board.Cards)
                        .FirstOrDefault(c => c.Area == id && c.UnitKey == unit.Key && c.Buff == (int)CARRIER);
                    if (!carried && (transport == null || !budget.Allows(transport, board, false)))
                        continue;
                    if (!rules.CanEnter(port, unit with
                    {
                        Cards = unit.Cards | (1 << (int)CARRIER)
                    }, board.Country, board.Alliance))
                        continue;
                    var orders = new List<TacticalCommand>();
                    if (transport != null)
                        orders.Add(new(AiAction.Card, id, id, unit.Key, Card: transport));
                    orders.Add(new(AiAction.Move, id, portId, unit.Key, portId, Embarkation: true));
                    var current = board with
                    {
                        Money = board.Money - (transport?.Money ?? 0),
                        Industry = board.Industry - (transport?.Industry ?? 0)
                    };
                    TacticalCard purchase = null;
                    double benefit = 0;
                    if (board.Expeditions?.Ports.TryGetValue(portId, out var choices) == true)
                        foreach (var choice in choices.Choices.Where(c => c.Recruit != null))
                        {
                            var draft = Draft(portId, choice);
                            if (!budget.Allows(draft, current, false))
                                continue;
                            double value = RecruitValue(board, rules, draft, mission.Enemies, mission.Enemy);
                            if (value > benefit)
                            {
                                purchase = draft;
                                benefit = value;
                            }
                        }
                    if (purchase != null)
                    {
                        const int produced = -9100000;
                        orders.Add(new(AiAction.Card, portId, portId, -1, Card: purchase, ProducesUnitKey: produced));
                        orders.Add(new(AiAction.Front, portId, portId, produced));
                    }
                    else
                    {
                        var areas = (TacticalArea[])board.Areas.Clone();
                        areas[id] = source with
                        {
                            Units = source.Units.Where(u => u.Key != unit.Key).ToArray()
                        };
                        areas[portId] = port with
                        {
                            Owner = board.Country,
                            Alliance = board.Alliance,
                            Units = [unit with { Movement = 0, Cards = unit.Cards | (1 << (int)CARRIER) }]
                        };
                        var observed = rules.Project(board with
                        {
                            Areas = areas
                        });
                        var risk = TacticalOccupation.Assess(observed, areas[portId], areas[portId], areas[portId].Units[0]);
                        if (!risk.Complete || risk.Damage >= unit.Hp * board.Policy.AdvanceLossTolerance)
                            continue;
                    }
                    var first = orders[0];
                    yield return new(first.Action, id, first.Target, unit.Slot, unit.Key, 180 + benefit,
                        "secure a local port to support regional naval control", first.Card, Destination: first.Destination,
                        Sequence: new(orders), OperationPriority: 2);
                }
        }
    }
}
