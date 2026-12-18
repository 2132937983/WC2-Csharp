namespace WC2.AI;

/// <summary>The rule adapter for critical objectives and conquest side effects.
/// No preference, geographic cutoff or scoring bonus belongs here.</summary>
internal static class TacticalDefeatRules
{
    internal static bool HasDirectLandBorder(TacticalSnapshot board, int country) => board.Areas.Any(a => a.Enabled && !a.Sea
        && !a.Spectator && a.Owner == board.Country && a.Neighbors.Any(id => board.Areas[id].Enabled && !board.Areas[id].Sea
            && !board.Areas[id].Spectator && board.Areas[id].Owner == country));
    internal static int[] Requirements(TacticalSnapshot board, int country) => board.Areas
        .Where(a => a.Owner == country && CountryDefeatRules.IsCritical(board.Countries[country].Defeat,
            a.Sea, a.Type, a.Units.Any(u => u.Hp > 0))).Select(a => a.Id).ToArray();

    internal static bool Conquered(TacticalSnapshot board, IEnumerable<TacticalArea> areas, int country)
    {
        if (country < 0 || country >= board.Countries.Length)
            return false;
        bool land = false, core = false, army = false;
        var mode = board.Countries[country].Defeat;
        foreach (var area in areas)
            if (area.Owner == country)
            {
                land |= !area.Sea;
                core |= !area.Sea && area.Type != NORMAL;
                army |= area.Units.Any(u => u.Hp > 0);
                if (!CountryDefeatRules.IsConquered(mode, land, core, army)) return false;
            }
        return CountryDefeatRules.IsConquered(board.Countries[country].Defeat, land, core, army);
    }

    internal static bool AfterClear(TacticalSnapshot board, TacticalArea target, bool occupied) =>
        Conquered(board, board.Areas.Select(a => a.Id == target.Id
            ? a with
            {
                Owner = occupied ? board.Country : a.Owner,
                Units = []
            } : a), target.Owner);

    /// <summary>Mutates only an exclusively owned hypothetical area array.
    /// Mirrors BeConquestedBy: all losing armies disappear, land transfers to
    /// the conqueror and sea becomes unowned. The captured stack is unaffected.</summary>
    internal static void Settle(TacticalSnapshot board, TacticalArea[] areas, int loser, int conqueror)
    {
        if (!Conquered(board, areas, loser))
            return;
        foreach (var area in areas)
            if (area.Owner == loser)
            {
                int owner = area.Sea ? -1 : conqueror;
                areas[area.Id] = area with
                {
                    Owner = owner,
                    Alliance = owner >= 0 ? board.Countries[owner].Alliance : -1,
                    Units = []
                };
            }
    }
}
