namespace WC2.AI;

/// <summary>RNG-free strike value over the original stack, before any deaths
/// compact it. Payload semantics follow CFight.AirStrikesAttack/ApplyResult.</summary>
internal static class TacticalStrikePlanner
{
    internal static double Score(TacticalCard card, TacticalArea target, TacticalRules rules)
    {
        if (target.Units.Length == 0) return 0;
        bool elimination = rules.WouldEliminate(target, false);
        var strike = card.Strike;
        if (strike == null)
        {
            // Older detached fixtures carry only mean single-target power.
            double damage = card.Power * (target.Installation == ANTIAIRCRAFT ? .3
                : target.Installation == RADAR ? .5 : 1);
            return Value(target, (int)COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE, _ => damage, elimination);
        }
        if (strike.Payload == (int)COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR)
        {
            double nuclearValue = rules.Snapshot.PostAttackPlanning
                ? NuclearTargetValue(target) + (elimination ? 500 : 0)
                : Value(target, strike.Payload, i => target.Units[i].Hp, elimination);
            return rules.Snapshot.Operational?.Operations.Any(o => TacticalSiegeAssaultPlanner.InFront(rules.Snapshot, o, target.Id)) == true
                ? nuclearValue * rules.Snapshot.Policy.SiegeNuclearPriority : nuclearValue;
        }

        // Exact for ordinary small dice ranges; bounded stratified samples for
        // large modded ranges. Every stack layer shares the same damage roll.
        long outcomes = Math.Max(1, (long)strike.MaxAttack - strike.MinAttack + 1);
        int samples = (int)Math.Min(16, outcomes);
        double value = 0;
        for (int sample = 0; sample < samples; sample++)
        {
            long roll = strike.MinAttack + (2L * sample + 1) * outcomes / (2 * samples);
            long damage = target.Installation == ANTIAIRCRAFT ? 3 * roll / 2
                : target.Installation == RADAR ? 5 * roll / 2 : 5 * roll;
            value += Value(target, strike.Payload,
                i => Math.Max(0, damage + i * damage / -5), elimination);
        }
        return value / samples;
    }

    /// <summary>Nuclear removal bypasses armour and HP, so value the force it
    /// actually removes, not its purchase price or a flat bonus per cheap kill.
    /// Current HP, attack bonuses and protection use the shared strength model.</summary>
    internal static double NuclearTargetValue(TacticalArea target) => TacticalPreferences.NuclearTargetValue(target);

    /// <summary>Filter this payload's legal targets before the existing cap.
    /// A low-value frontline city must not hide an in-range elite rear stack.</summary>
    internal static IEnumerable<TacticalArea> NuclearSites(TacticalArea[] areas, int alliance,
        int limit, Func<int, bool> legal, Func<TacticalArea, double> priority = null) => areas.Where(a => a.Enabled && !a.Busy && !a.Spectator
            && a.Owner >= 0 && a.Alliance != alliance
            && a.Units.Length > 0 && legal(a.Id))
        .OrderByDescending(priority ?? NuclearTargetValue).ThenBy(a => a.Id).Take(limit);

    private static double Value(TacticalArea target, int payload, Func<int, double> damageAt, bool elimination)
    {
        int count = payload == (int)COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE ? 1 : target.Units.Length;
        bool cleared = count == target.Units.Length;
        double value = 0;
        for (int i = 0; i < count; i++)
        {
            var unit = target.Units[i];
            double damage = damageAt(i);
            bool killed = damage >= unit.Hp;
            cleared &= killed;
            value += TacticalPreferences.StrikeLayerValue(unit, damage, killed);
        }
        // Killing the first defender is not clearing the whole stack. Award
        // national elimination once, only for outcomes that remove every unit.
        return value + (cleared && elimination ? 500 : 0);
    }
}
