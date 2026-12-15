namespace WC2.AI;

/// <summary>Main-thread, monotonic progress through a country's action points.
/// Replanning and drafting cannot move the bar backwards. This is turn progress,
/// not an invented percentage for an asynchronous calculation.</summary>
internal sealed class TacticalTurnProgress
{
    private CCountry country;
    private int turn = -1;
    private readonly Dictionary<CArmy, int> units = new();
    private int blocks;

    internal void Begin(CCountry actor, int currentTurn)
    {
        if (country == actor && turn == currentTurn) return;
        country = actor;
        turn = currentTurn;
        units.Clear();
        blocks = 0;
    }

    internal void Observe(IEnumerable<CArmy> current)
    {
        foreach (var unit in current)
            if (unit.country == country && !units.ContainsKey(unit))
                units.Add(unit, Math.Max(1, unit.basicAbilities.movement));
    }

    internal int Read()
    {
        int total = 0, remaining = 0;
        foreach (var (unit, opening) in units)
        {
            total += opening;
            if (unit.hp > 0 && unit.active) remaining += Math.Min(opening, Math.Max(0, unit.movement));
        }
        if (total > 0) blocks = Math.Max(blocks, Math.Min(9, (total - remaining) * 9 / total));
        return blocks;
    }

    internal void Complete() => blocks = 10;
}
