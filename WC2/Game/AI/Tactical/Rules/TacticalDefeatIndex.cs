namespace WC2.AI;

/// <summary>Exact country facts for one immutable rules view. A battle branch
/// gets its own index; no array-reference cache is shared with mutable responses.</summary>
internal sealed class TacticalDefeatIndex
{
    private readonly TacticalSnapshot board;
    private readonly (int Land, int Core, int Units)[] facts;

    internal TacticalDefeatIndex(TacticalSnapshot board)
    {
        this.board = board;
        facts = new (int, int, int)[board.Countries.Length];
        foreach (var area in board.Areas)
            if (area.Owner >= 0 && area.Owner < facts.Length)
            {
                ref var count = ref facts[area.Owner];
                if (!area.Sea) count.Land++;
                if (!area.Sea && area.Type != NORMAL) count.Core++;
                count.Units += area.Units.Count(u => u.Hp > 0);
            }
    }

    internal bool AfterClear(TacticalArea target, bool occupied)
    {
        if (target.Owner < 0 || target.Owner >= facts.Length) return false;
        var remaining = facts[target.Owner];
        var actual = board.Areas[target.Id];
        if (actual.Owner == target.Owner)
        {
            if (occupied && board.Country != target.Owner)
            {
                if (!actual.Sea) remaining.Land--;
                if (!actual.Sea && actual.Type != NORMAL) remaining.Core--;
            }
            remaining.Units -= actual.Units.Count(u => u.Hp > 0);
        }
        return CountryDefeatRules.IsConquered(board.Countries[target.Owner].Defeat,
            remaining.Land > 0, remaining.Core > 0, remaining.Units > 0);
    }
}
