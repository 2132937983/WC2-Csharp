namespace WC2.AI;

/// <summary>Detached conventional-strike outcome with the same integer damage
/// stages as strike valuation. Uncertain kills retain one HP, like normal fire.</summary>
internal static class TacticalStrikeProjection
{
    internal static TacticalArea Apply(TacticalArea target, TacticalCard card)
    {
        var profile = card.Strike;
        int affected = profile?.Payload == (int)COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE || profile == null
            ? Math.Min(1, target.Units.Length) : target.Units.Length;
        var survivors = new List<TacticalUnit>();
        for (int index = 0; index < target.Units.Length; index++)
        {
            var unit = target.Units[index];
            if (index >= affected)
            {
                survivors.Add(unit);
                continue;
            }
            if (profile?.Payload == (int)COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR)
                continue;
            double damage = 0;
            int kills = 0, samples = 0;
            if (profile == null)
            {
                damage = card.Power * (target.Installation == ANTIAIRCRAFT ? .3 : target.Installation == RADAR ? .5 : 1);
                kills = damage >= unit.Hp ? 1 : 0;
                samples = 1;
            }
            else
                foreach (long roll in TacticalStrikePlanner.Rolls(profile))
                {
                    double hit = TacticalStrikePlanner.Damage(target, roll, index);
                    damage += hit;
                    kills += hit >= unit.Hp ? 1 : 0;
                    samples++;
                }
            if (kills < samples * .8)
                survivors.Add(unit with
                {
                    Hp = Math.Max(1, unit.Hp - (int)Math.Floor(damage / samples))
                });
        }
        return target with
        {
            Units = TacticalBattleProjection.Slots(survivors)
        };
    }
}
