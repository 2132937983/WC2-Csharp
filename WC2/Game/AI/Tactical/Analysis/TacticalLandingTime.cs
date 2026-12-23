namespace WC2.AI;

internal readonly record struct TacticalLandingTime(int ExtraTurns, bool Complete);

/// <summary>Expected time beyond sailing and one real occupation move. Forecasts
/// share combat/range/AP rules and never roll dice. Future enemy reinforcements
/// are unknown; this is a bounded estimate, not a promised battle outcome.</summary>
internal sealed class TacticalLandingTimeEstimator(TacticalSnapshot board, int[] members, CancellationToken token)
{
    private const int ForecastRounds = 16;
    private readonly TacticalWorkBudget work = new(board.Policy.LandingRoutePlanningNodes);
    private readonly Dictionary<int, int[]> distances = new();
    private sealed record Shooter(TacticalUnit Unit, int Origin, int Arrival);

    internal TacticalLandingTime Estimate(TacticalArea target, int sailing, int workLimit)
    {
        if (target.Units.All(u => u.Hp <= 0) || target.Owner == board.Country) return new(0, true);
        var rules = new TacticalRules(board, token, workLimit, sharedBudget: work);
        var shooters = new List<Shooter>();
        foreach (int sourceId in members)
        foreach (var unit in board.Areas[sourceId].Units.Where(u => u.Hp > 0))
        {
            if (!rules.TryWork()) return new(TacticalLandingClusters.Far, false);
            int ap = TacticalUnitStrength.MaximumMovement(unit);
            if (!ActionMovementRules.CanAttack(unit.Definition.combat.attack, ap)) continue;
            var reach = SeaDistances(sourceId);
            int origin = rules.FiringOrigins(target.Id, unit)
                .Where(id => board.Areas[id].Sea && reach[id] < TacticalLandingClusters.Far
                    && id != target.Id && (board.Areas[id].Owner == board.Country || board.Areas[id].Units.Length == 0
                        || board.Areas[id].Alliance != board.Alliance))
                .OrderBy(id => reach[id]).ThenBy(id => id).FirstOrDefault(-1);
            if (rules.Exhausted) return new(TacticalLandingClusters.Far, false);
            if (origin < 0) continue;
            shooters.Add(new(unit, origin, reach[origin]));
        }
        if (shooters.Count == 0) return new(TacticalLandingClusters.Far, true);
        var defenders = target.Units.Where(u => u.Hp > 0).ToList();
        // Count an already available generic strike as route-clearing work.
        // A blocker that takes one or two attacks should be comparable to an
        // equally long empty route; this is only an estimate, not execution.
        if (target.Sea && defenders.Count > 0)
        {
            var methodRules = new TacticalRules(board, token, workLimit, sharedBudget: work);
            foreach (var method in TacticalStrategyAttackRules.Methods(board)
                .Where(m => m.Money <= board.Money && m.Industry <= board.Industry)
                .OrderByDescending(m => TacticalStrategyAttackRules.Value(m.Operation, target with { Units = defenders.ToArray() }, methodRules)))
            {
                if (!methodRules.TryWork()) return new(TacticalLandingClusters.Far, false);
                var projected = TacticalStrategyAttackRules.Project(method.Operation, target with { Units = defenders.ToArray() });
                if (projected.Units.Sum(u => u.Hp) >= defenders.Sum(u => u.Hp)
                    && projected.Units.Length >= defenders.Count) continue;
                defenders = projected.Units.Where(u => u.Hp > 0).ToList();
                break;
            }
        }
        var actors = shooters.Select(s => s.Unit).ToArray();
        int first = shooters.Min(s => s.Arrival);
        for (int round = first; round < first + ForecastRounds; round++)
        {
            var ap = shooters.Select((s, i) => actors[i].Hp <= 0 || round < s.Arrival ? 0
                : round == 0 ? (actors[i].Active ? actors[i].Movement : 0)
                : TacticalUnitStrength.MaximumMovement(actors[i])).ToArray();
            // A sea move consumes its turn. Arrival n first permits fire in
            // turn n+1 (zero-based round n); already-positioned troops can fire now.
            while (defenders.Count > 0)
            {
                int best = -1;
                double benefit = double.NegativeInfinity;
                CombatForecast selected = default;
                for (int i = 0; i < actors.Length; i++)
                {
                    if (!ActionMovementRules.CanAttack(actors[i].Definition.combat.attack, ap[i])) continue;
                    if (!rules.TryWork()) return new(TacticalLandingClusters.Far, false);
                    var forecast = rules.Forecast(board.Areas[shooters[i].Origin], target with { Units = defenders.ToArray() },
                        actors[i] with { Movement = ap[i] }, defenders[0]);
                    double value = forecast.Damage - forecast.Counter * .5;
                    if (forecast.Damage > 0 && value > benefit)
                    { best = i; benefit = value; selected = forecast; }
                }
                if (best < 0) break;
                var actor = actors[best];
                int damage = Math.Max(0, (int)Math.Round(selected.Damage));
                bool kill = damage >= defenders[0].Hp;
                int hp = Math.Max(0, actor.Hp - (int)Math.Round(selected.Counter));
                var combat = actor.Definition.combat;
                ap[best] = hp == 0 ? 0 : combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE
                    ? ActionMovementRules.AfterAttack(combat.attack, combat.traits, target.Installation, ap[best])
                    : ActionMovementRules.SettleNormalBattle(ap[best],
                        ActionMovementRules.ExhaustsNormalAttack(target.Installation, combat.traits),
                        TacticalUnitStrength.MaximumMovement(actor), combat.movementRestoreAfterKill, kill, 0, 0).Remaining;
                actors[best] = actor with { Hp = hp };
                if (kill) defenders.RemoveAt(0);
                else defenders[0] = defenders[0] with { Hp = defenders[0].Hp - damage };
                if (damage == 0) ap[best] = 0;
                // Ordinary sea combat can occupy the cleared sea tile in the
                // same attack. Cross-shore occupation remains a separate move.
                if (defenders.Count == 0 && target.Sea && hp > 0
                    && combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
                    && (combat.traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) == 0)
                    return new(Math.Max(0, round + 1 - sailing), true);
            }
            if (defenders.Count > 0) continue;
            // Clearing and occupying are different actions across sea/land.
            // A surviving transport with AP and a legal shore entry may land
            // now; otherwise landing requires at least the following turn.
            int occupation = int.MaxValue;
            foreach (int id in members)
            foreach (var original in board.Areas[id].Units.Where(u => u.Hp > 0 && (target.Sea || !u.Definition.IsNavy())))
            {
                int index = shooters.FindIndex(s => s.Unit.Key == original.Key);
                var unit = index < 0 ? original : actors[index];
                if (unit.Hp <= 0 || !rules.CanEnter(target with { Units = [] }, unit, board.Country, board.Alliance)) continue;
                int arrival = target.Neighbors.Where(n => board.Areas[n].Sea)
                    .Select(n => SeaDistances(id)[n]).DefaultIfEmpty(TacticalLandingClusters.Far).Min();
                if (arrival >= TacticalLandingClusters.Far) continue;
                bool readyNow = arrival <= round && (index < 0
                    ? round > 0 || unit.Active && unit.Movement > 0 : ap[index] > 0);
                occupation = Math.Min(occupation, Math.Max(arrival + 1, round + (readyNow ? 1 : 2)));
            }
            return occupation == int.MaxValue ? new(TacticalLandingClusters.Far, true)
                : new(Math.Max(0, occupation - sailing), true);
        }
        return new(TacticalLandingClusters.Far, false);
    }

    private int[] SeaDistances(int source)
    {
        if (distances.TryGetValue(source, out var saved)) return saved;
        var result = Enumerable.Repeat(TacticalLandingClusters.Far, board.Areas.Length).ToArray();
        var queue = new Queue<int>(); result[source] = 0; queue.Enqueue(source);
        while (queue.TryDequeue(out int id))
        {
            token.ThrowIfCancellationRequested();
            foreach (int next in board.Areas[id].Neighbors)
            {
                var area = board.Areas[next];
                if (!area.Enabled || area.Spectator || area.Busy || !area.Sea
                    || area.Owner != board.Country && area.Alliance == board.Alliance && area.Units.Length > 0
                    || result[next] <= result[id] + 1) continue;
                result[next] = result[id] + 1; queue.Enqueue(next);
            }
        }
        return distances[source] = result;
    }
}
