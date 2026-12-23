namespace WC2.AI;

/// <summary>A stalled strategic intent requests a temporary assault capability.
/// Build real reinforcements at reachable sites, then accept greater exchange
/// losses only after an effective concentration exists. Never change combat rules.</summary>
internal static class TacticalSiegeAssaultPlanner
{
    internal static bool Stalled(TacticalSnapshot board, TacticalStrategicOperation operation) =>
        board.AdaptivePlanning && Stalled(board.Policy, board.Turn, operation)
        && TacticalLandAttackProgress.Stalled(board, operation, board.Policy.SiegeAssaultStallTurns);

    internal static bool Stalled(AiPolicy policy, int turn, TacticalStrategicOperation operation) =>
        operation is { Maritime: false, Goal: StrategicGoal.Capture, NeedsSiegeReinforcement: true }
        && operation.Approach != StrategicApproach.Hold
        && turn - Math.Max(operation.StartedTurn, operation.LastProgressTurn) >= policy.SiegeAssaultStallTurns;

    internal static bool InFront(TacticalSnapshot board, TacticalStrategicOperation operation, int target) =>
        Stalled(board, operation) && (target == operation.Target || operation.ProgressAreas?.Contains(target) == true);

    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, AiBudgetState budget, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.Operational == null || board.Policy.CombatDepth == 0) yield break;
        var allowance = new TacticalWorkBudget(board.Policy.ProductionPlanningNodes);
        var rules = new TacticalRules(board, token, sharedBudget: allowance);
        foreach (var operation in board.Operational.Operations.Where(o => Stalled(board, o)))
        {
            var target = rules.ReadArea(operation.Target);
            if (!rules.Hostile(target) || target.Units.Length == 0 || target.Busy) continue;
            var scope = rules.Distances(target.Id, 2).Select(p => p.Id).ToHashSet();
            var enemies = scope.Where(id => rules.Hostile(board.Areas[id]) && board.Areas[id].Units.Length > 0).ToHashSet();
            var siege = rules.Siege(target);
            if (rules.Exhausted) yield break;
            if (siege.ReadyAttackers >= board.Policy.SiegeMinimumAttackers
                && siege.FriendlyPower >= (siege.EnemyFront + siege.EnemyRear) * board.Policy.SiegeAssaultStrengthRatio)
            {
                // A separate candidate competes with the untouched ordinary
                // attack/encirclement plans. Poor flanks remain valid targets.
                var committed = board with { Policy = board.Policy with
                    { LossWeight = board.Policy.LossWeight * board.Policy.SiegeAssaultLossMultiplier } };
                var keys = scope.SelectMany(id => board.Areas[id].Owner == board.Country
                    ? board.Areas[id].Units.Select(u => u.Key) : []).ToHashSet();
                var battle = TacticalCombatPlanner.LocalBattle(committed, keys, enemies,
                    Math.Max(256, board.Policy.ProductionPlanningNodes / 4), token, allowance);
                if (battle.Value > 0 && battle.Orders.Length > 0 && TacticalCoverGuard.Allows(board, battle.Orders, token))
                {
                    var first = battle.Orders[0];
                    yield return new(first.Action, first.Source, first.Target,
                        board.Areas[first.Source].Units.FirstOrDefault(u => u.Key == first.UnitKey)?.Slot ?? 0,
                        first.UnitKey, battle.Value, "stalled front concentrated assault; accepts exchange losses",
                        Destination: first.Destination, Sequence: new(battle.Orders), OperationPriority: 1);
                    continue;
                }
            }

            TacticalProposal best = null;
            double existingOutput = 0, existingDurability = 0;
            foreach (int id in scope.Where(id => board.Areas[id].Owner == board.Country))
                foreach (var unit in board.Areas[id].Units)
                {
                    double output = Output(rules, board.Areas[id], unit, enemies).Damage;
                    if (output <= 0) continue;
                    existingOutput = Math.Max(existingOutput, output);
                    existingDurability = Math.Max(existingDurability, TacticalUnitStrength.Evaluate(unit).Durability);
                }
            foreach (var package in TacticalLocalProduction.Packages(board, budget, scope, rules))
            {
                // Compare quality, not repeated purchases of a useless body.
                if (package.Recruits.Length != 1) continue;
                var recruit = package.Recruits[0];
                int site = package.Purchases[0].Area;
                var projected = rules.Project(package.Board);
                var ability = Output(projected, package.Board.Areas[site], recruit, enemies);
                double durability = TacticalUnitStrength.Evaluate(recruit).Durability;
                if (ability.Damage <= 0 || ability.Damage <= existingOutput && durability <= existingDurability) continue;
                double value = TacticalPreferences.SiegeReinforcementValue(new(ability.Damage, ability.Counter,
                    0, durability, 0, 0), board.Policy) - package.Cost;
                if (value <= 0 || best != null && best.Score >= value) continue;
                var orders = package.Builds.Concat([new TacticalCommand(AiAction.Card, site, site, -1,
                    Card: package.Purchases[0], ProducesUnitKey: recruit.Key)]).ToList();
                // Only stage on an actually enterable owned firing tile. A
                // theoretical range circle must not manufacture a free slot.
                if (ability.Origin != site && recruit.Active && recruit.Movement > 0
                    && package.Board.Areas[ability.Origin].Owner == board.Country
                    && projected.Reachable(package.Board.Areas[site], recruit).TryGetValue(ability.Origin, out var route))
                    orders.Add(new(AiAction.Move, site, route.First, recruit.Key, ability.Origin));
                if (!TacticalCoverGuard.Allows(board, orders, token)) continue;
                var first = orders[0];
                best = new(first.Action, first.Source, first.Target, 0, -1, value,
                    "stalled front build stronger reachable assault reserve", first.Card,
                    Sequence: new(orders), OperationPriority: 1);
            }
            if (best != null) yield return best;
            if (rules.Exhausted) yield break;
        }
    }

    private static (double Damage, double Counter, int Origin) Output(TacticalRules rules, TacticalArea site,
        TacticalUnit unit, IReadOnlySet<int> targets)
    {
        var ready = unit with { Movement = TacticalUnitStrength.MaximumMovement(unit), Active = true };
        double best = 0;
        double counter = 0;
        int firing = site.Id;
        foreach (var (id, route) in rules.Reachable(site, ready, nextTurn: true))
        {
            if (!ActionMovementRules.CanAttack(ready.Definition.combat.attack, route.Remaining)) continue;
            foreach (int targetId in targets)
            {
                if (!rules.TryWork()) return (0, 0, site.Id);
                var target = rules.ReadArea(targetId);
                if (target.Units.Length == 0 || !rules.CanTarget(id, ready, targetId)) continue;
                var forecast = rules.Forecast(rules.ReadArea(id), target, ready, target.Units[0]);
                if (forecast.Damage <= best) continue;
                best = forecast.Damage;
                counter = forecast.Counter;
                firing = id;
            }
        }
        return (best, counter, firing);
    }
}
