namespace WC2.AI;

internal static class TacticalPositioning
{
    /// <summary>Only units unable to hit the actual adjacent enemy pay this
    /// exposure cost. A legal retreat-and-fire competes against firing behind it.</summary>
    internal static double ContactRisk(TacticalRules rules, TacticalArea position, TacticalUnit unit)
    {
        double threat = 0;
        var range = unit.Definition.combat.attack.range;
        foreach (int id in position.Neighbors)
        {
            var enemy = rules.ReadArea(id);
            if (!rules.Hostile(enemy) || enemy.Units.Length == 0) continue;
            double distance = range.shape == COMBAT_RANGE_CIRCLE
                ? Math.Sqrt(Math.Pow(position.X - enemy.X, 2) + Math.Pow(position.Y - enemy.Y, 2)) : 1000;
            double min = range.shape == COMBAT_RANGE_CIRCLE ? range.minRange / 10d : range.minRange;
            // This incentive exists only for a minimum-range blind spot, not for
            // every reason a unit might be unable to attack an adjacent enemy.
            if (distance < min) threat += enemy.Units.Sum(TacticalCombatPlanner.Strength);
        }
        return TacticalPreferences.ContactExposureCost(threat, unit);
    }

    internal static TacticalArea[] ContactEnemies(TacticalRules rules, TacticalArea area) =>
        area.Neighbors.Select(rules.ReadArea)
            .Where(a => a.Enabled && rules.Hostile(a) && a.Units.Length > 0).ToArray();

    /// <summary>A unit already in contact does not abandon its local engagement
    /// to fire at an unrelated cheap target. Blind-spot units may retreat and fire.</summary>
    internal static bool LocalAttack(TacticalArea[] enemies, int target) =>
        enemies.Length == 0 || enemies.Any(a => a.Id == target);

    /// <summary>Defensive front selection is separate from choosing an attacker.
    /// It is considered after this area's useful offensive/movement options run out.</summary>
    internal static TacticalProposal Guard(TacticalRules rules, TacticalArea area,
        IReadOnlyList<TacticalProposal> actions)
    {
        double rest = actions.Where(p => p.Source == area.Id && p.Action == AiAction.Hold)
            .Select(p => p.Score).DefaultIfEmpty(0).Max();
        if (area.Busy || area.Units.Length < 2 || actions.Any(p => p.Source == area.Id
            && p.Action is AiAction.Move or AiAction.Attack && p.Score > rest)) return null;
        // The front slot is a shield. Remaining HP still matters, but fragile
        // high-value units belong behind it: score durability/self-countering
        // positively and irreplaceable output, harvesting and range negatively.
        // A projected next-turn hit that leaves a unit below ten percent is a
        // strong rear-placement signal; an actually ready recovery quote softens
        // that signal without making a wounded unit safe by assumption.
        bool hasProtected = area.Units.Any(u => TacticalCoverGuard.NeedsScreen(u, rules.Snapshot.Policy));
        var ranked = area.Units.Select(u => (Unit: u, Score: FrontRank(rules, area, u)))
            .OrderBy(p => hasProtected && TacticalCoverGuard.NeedsScreen(p.Unit, rules.Snapshot.Policy) ? 1 : 0)
            .ThenByDescending(p => p.Score).ThenByDescending(p => p.Unit.Hp)
            .ThenByDescending(p => p.Unit.Defence).ThenBy(p => p.Unit.Slot).ToArray();
        var sorted = ranked.Select(p => p.Unit).ToArray();
        if (area.Units.SequenceEqual(sorted)) return null;
        // Threat and recovery facts can move by a small amount after every
        // action. Require a meaningful advantage before replacing the current
        // front unit; otherwise two close scores can swap forever across
        // consecutive snapshots.
        var current = ranked.First(p => p.Unit.Key == area.Units[0].Key);
        bool replacesFragile = TacticalCoverGuard.NeedsScreen(current.Unit, rules.Snapshot.Policy)
            && !TacticalCoverGuard.NeedsScreen(ranked[0].Unit, rules.Snapshot.Policy);
        if (!replacesFragile && ranked[0].Unit.Key != current.Unit.Key && ranked[0].Score - current.Score < 12)
            return null;
        // Move-to-front in reverse order yields the complete desired stack,
        // including a misplaced second/third unit when the first is already right.
        var orders = sorted.Reverse().Select(u => new TacticalCommand(AiAction.Front,
            area.Id, area.Id, u.Key));
        return new(AiAction.Front, area.Id, area.Id, sorted[0].Slot, sorted[0].Key,
            10, "restore defensive stack order", Sequence: new(orders));
    }

    private static double FrontRank(TacticalRules rules, TacticalArea area, TacticalUnit unit)
    {
        var strength = TacticalUnitStrength.Evaluate(unit);
        double harvestThreat = TacticalHarvestThreat.For(rules, area);
        double rank = unit.Hp * 4 + strength.Durability * .15 + Math.Clamp(unit.Defence, 0, 4) * 25;
        if (TacticalEscortPriority.HasCloseCounter(unit)) rank += 90;
        else rank -= 100;
        // A large enemy harvest budget makes a weak front unit especially
        // dangerous: it can be killed and immediately reused against the next
        // stack member. Counter-capable durable units absorb that threat.
        double harvestRatio = Math.Clamp(harvestThreat / 500d, 0, 8);
        // Enemy harvesters increase the importance of absolute HP and
        // durability only. Close-counter ability is scored independently;
        // harvest pressure must not turn it into a second hidden preference.
        rank += harvestRatio * (unit.Hp * .9 + strength.Durability * .08);
        // Harvesters, high-value and ranged units retain more future choices.
        if (unit.Definition.combat.movementRestoreAfterKill > 0) rank -= 120;
        rank -= unit.Value * .35;
        var attack = unit.Definition.combat.attack;
        double range = attack.range.shape == COMBAT_RANGE_CIRCLE
            ? attack.range.maxRange / 1000d : Math.Ceiling(attack.range.maxRange / 1000d);
        rank -= Math.Clamp(range, 0, 8) * 18;
        if (area.Units.Length > 1)
        {
            var risk = TacticalOccupation.Assess(rules, area, area, unit);
            if (risk.Complete && risk.Damage > 0)
            {
                double remaining = unit.Hp - risk.Damage;
                bool lethalTier = remaining <= unit.MaxHp * .1;
                bool recoverySoon = rules.Snapshot.RecoveryReserve?.Option != null
                    && rules.Snapshot.RecoveryReserve.Horizon <= 1
                    && rules.Snapshot.RecoveryReserve.AtRiskValue(unit) > 0;
                rank -= Math.Min(unit.Value, risk.Damage * .5);
                if (lethalTier) rank -= recoverySoon ? 80 : 240;
            }
        }
        return rank;
    }
}
