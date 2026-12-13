namespace WC2.AI;

/// <summary>Short coastal geography identifies overseas pressure. Actual range,
/// radar, damage and counters decide whether a recruit can provide useful fire.</summary>
internal sealed class TacticalOverseasSupport(TacticalSnapshot board, CancellationToken token)
{
    private readonly Dictionary<int, TacticalArea[]> targets = new();
    private readonly TacticalRules rules = new(board, token, board.Policy.PlanningNodes / 4);
    private HashSet<int> shores;

    internal TacticalArea[] Targets(int source)
    {
        if (!board.PostAttackPlanning) return [];
        if (targets.TryGetValue(source, out var saved)) return saved;
        var result = new HashSet<int>();
        var seen = new HashSet<(int, bool)> { (source, board.Areas[source].Sea) };
        var pending = new Queue<(int Id, int Depth, bool Sea)>();
        pending.Enqueue((source, 0, board.Areas[source].Sea));
        int visited = 0;
        while (pending.TryDequeue(out var node))
        {
            token.ThrowIfCancellationRequested();
            if (visited++ >= board.Policy.SearchNodes || node.Depth >= 4) continue;
            foreach (int id in board.Areas[node.Id].Neighbors)
            {
                var next = board.Areas[id];
                if (!next.Enabled || next.Spectator || !seen.Add((id, node.Sea || next.Sea))) continue;
                if (node.Sea && rules.Hostile(next)) result.Add(id);
                if (next.Sea || !node.Sea && next.Owner == board.Country && node.Depth < 2)
                    pending.Enqueue((id, node.Depth + 1, node.Sea || next.Sea));
            }
        }
        return targets[source] = result.Order().Select(id => board.Areas[id]).ToArray();
    }

    internal double RecruitBonus(TacticalArea source, TacticalUnit unit)
    {
        if (!board.PostAttackPlanning || source.Sea || unit.Definition.IsNavy()) return 0;
        var enemies = Targets(source.Id).Where(a => a.Units.Length > 0).ToArray();
        if (enemies.Length == 0) return 0;
        double best = 0;
        var mobile = unit with { Movement = TacticalUnitStrength.MaximumMovement(unit) };
        foreach (var (id, route) in rules.Reachable(source, mobile))
        {
            if (route.Remaining <= 0 || board.Areas[id].Sea) continue;
            var range = rules.Targets(id, unit);
            foreach (var enemy in enemies)
            {
                if (!range.Contains(enemy.Id)) continue;
                var forecast = rules.Forecast(board.Areas[id], enemy, unit, enemy.Units[0]);
                best = Math.Max(best, forecast.Damage / Math.Max(1, enemy.Units[0].MaxHp) * enemy.Units[0].Value
                    + forecast.KillChance * 20 - forecast.Counter * .5);
            }
        }
        return rules.Exhausted ? 0 : Math.Min(90, best * .8);
    }

    internal double StrikeBonus(TacticalCard card, double damageValue)
    {
        if (!board.PostAttackPlanning || damageValue <= 0) return 0;
        shores ??= board.Areas.Where(a => a.Enabled && !a.Sea && a.Owner == board.Country
            && a.Neighbors.Any(n => board.Areas[n].Enabled && board.Areas[n].Sea))
            .SelectMany(a => Targets(a.Id)).Select(a => a.Id).ToHashSet();
        return shores.Contains(card.Area) ? Math.Min(60, damageValue * .2) : 0;
    }
}
