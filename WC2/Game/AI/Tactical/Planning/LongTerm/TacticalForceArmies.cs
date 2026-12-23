namespace WC2.AI;

/// <summary>Pure formation phase: no plan, target, budget, or RNG is consulted.</summary>
internal static class TacticalForceArmies
{
    internal static AiForceState Form(TacticalSnapshot board, CancellationToken token)
    {
        var previous = board.CampaignState?.Forces ?? new();
        var locations = board.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner == board.Country)
            .SelectMany(a => a.Units.Where(u => u.Key > 0 && u.Hp > 0).Select(u => (u.Key, Area: a.Id)))
            .ToDictionary(p => p.Key, p => p.Area);
        var result = new List<AiForceArmy>();
        var assigned = new HashSet<long>();
        long next = previous.NextArmyId;
        AiForceArmy Create(int area, long[] units)
        {
            if (next == long.MaxValue) throw new InvalidOperationException("Local army identity space exhausted");
            return new(next++, area, board.Turn, units);
        }
        foreach (var army in previous.Armies.OrderBy(a => a.Id))
        {
            token.ThrowIfCancellationRequested();
            var sections = army.Units.Where(locations.ContainsKey).Where(assigned.Add)
                .GroupBy(id => locations[id]).OrderByDescending(g => g.Count())
                .ThenByDescending(g => g.Key == army.Anchor).ThenBy(g => g.Key).ToArray();
            for (int i = 0; i < sections.Length; i++)
            {
                var section = sections[i];
                long[] units = section.Order().ToArray();
                result.Add(i == 0 ? army with { Anchor = section.Key, Units = units } : Create(section.Key, units));
            }
        }
        foreach (var stack in locations.Where(p => !assigned.Contains(p.Key)).GroupBy(p => p.Value).OrderBy(g => g.Key))
        {
            token.ThrowIfCancellationRequested();
            result.Add(Create(stack.Key, stack.Select(p => p.Key).Order().ToArray()));
        }
        return previous with { NextArmyId = next, Armies = result.OrderBy(a => a.Id).ToArray() };
    }
}
