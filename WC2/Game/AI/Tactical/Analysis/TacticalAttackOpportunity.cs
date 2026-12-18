namespace WC2.AI;

internal readonly record struct TacticalAttackComparison(double Before, double After, bool Complete);

/// <summary>The opportunity cost of leaving this defender intact. Compare its
/// best legal next-turn shot against existing friendly stacks before/after the
/// proposed damage. This is local potential, not a prediction of enemy orders.
/// Independent bounded work never consumes the original combat search quota.</summary>
internal sealed class TacticalAttackOpportunity(TacticalRules owner)
{
    private readonly TacticalWorkBudget budget = new(owner.Snapshot.Policy.AttackOpportunityNodes);
    private readonly Dictionary<(int Target, int RemainingHp, bool Occupied), TacticalAttackComparison> cache = new();

    internal double Value(TacticalArea target, CombatForecast hit, bool occupied = false)
    {
        var comparison = Compare(target, hit, occupied);
        return comparison.Complete ? Math.Max(0, comparison.Before - comparison.After)
            * owner.Snapshot.Policy.AttackOpportunityWeight : 0;
    }

    internal TacticalAttackComparison Compare(TacticalArea target, CombatForecast hit, bool occupied = false)
    {
        var board = owner.Snapshot;
        if (!board.AdaptivePlanning || hit.Damage <= 0 || target.Units.Length == 0
            || board.Policy.AttackOpportunityWeight <= 0 || !owner.Hostile(target))
            return default;
        var defender = target.Units[0];
        int hp = hit.KillChance >= .8 ? 0 : Math.Max(1, defender.Hp - (int)Math.Floor(hit.Damage));
        if (hp == defender.Hp)
            return default;
        occupied &= hp == 0 && target.Units.Length == 1 && hit.DeathChance < .8;
        if (cache.TryGetValue((target.Id, hp, occupied), out var saved))
            return saved;
        if (budget.Exhausted)
            return default;
        var rules = new TacticalRules(board, owner.Cancellation, 512, reads: owner.Reads, parentWork: budget.Spend);
        int radius = board.Policy.OccupationThreatMode == 0 ? 2 : board.Policy.OccupationThreatRadius;
        var scope = rules.Distances(target.Id, radius).Select(p => p.Id).ToHashSet();
        var victims = scope.Where(id => rules.Friendly(rules.ReadArea(id))
            && rules.ReadArea(id).Units.Any(u => u.Hp > 0)).ToHashSet();
        double before = 0, after = 0;
        bool conquered = hp == 0 && target.Units.Length == 1
            && (occupied || target.Sea) && owner.WouldEliminate(target, occupied);
        foreach (int id in scope.Order())
        {
            var enemy = rules.ReadArea(id);
            if (!rules.Hostile(enemy))
                continue;
            foreach (var unit in enemy.Units.Where(u => u.Hp > 0))
            {
                var ready = unit with
                {
                    Active = true,
                    Movement = TacticalUnitStrength.MaximumMovement(unit)
                };
                bool affected = id == target.Id && unit.Key == defender.Key;
                double oldBest = 0, newBest = 0;
                foreach (var shot in TacticalEngagement.FiringOrigins(rules, enemy, ready, victims, nextTurn: true, within: scope))
                {
                    var victim = rules.ReadArea(shot.Target);
                    var front = victim.Units[0];
                    var origin = rules.ReadArea(shot.Origin);
                    var actor = ready with
                    {
                        Movement = shot.Remaining
                    };
                    double weight = front.Value / Math.Max(1, front.MaxHp)
                        * TacticalCoalition.Weight(board, victim, enemy.Owner);
                    double damage = Math.Min(front.Hp, rules.Forecast(origin, victim, actor, front).Damage) * weight;
                    oldBest = Math.Max(oldBest, damage);
                    if (conquered && enemy.Owner == target.Owner)
                        newBest = 0;
                    else if (!affected)
                        newBest = oldBest;
                    else if (hp > 0)
                        newBest = Math.Max(newBest, Math.Min(front.Hp,
                        rules.Forecast(origin, victim, actor with
                        {
                            Hp = hp
                        }, front).Damage) * weight);
                }
                before += oldBest;
                after += newBest;
            }
        }
        // Partial scans cannot establish a reliable before/after comparison.
        if (rules.Exhausted)
            return default;
        var result = new TacticalAttackComparison(before, after, true);
        cache[(target.Id, hp, occupied)] = result;
        return result;
    }
}
