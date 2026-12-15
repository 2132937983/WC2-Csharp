namespace WC2.AI;

/// <summary>Land connectivity and the cheapest hostile-HP land corridor are
/// strategic facts. Allied land is never transit. One multi-source Dijkstra
/// serves every landing candidate; no per-unit or per-target path search.</summary>
internal sealed class TacticalLandingAccess
{
    private readonly TacticalSnapshot board;
    private readonly double[] resistance;
    internal string Signature { get; }
    internal double Threshold => board.LandingArmorReferenceHp * board.Policy.LandingLandBarrierHpMultiplier
        + board.Policy.LandingLandBarrierExtraHp;

    internal TacticalLandingAccess(TacticalSnapshot board, CancellationToken token = default)
    {
        this.board = board;
        resistance = Enumerable.Repeat(double.PositiveInfinity, board.Areas.Length).ToArray();
        var queue = new PriorityQueue<int, double>();
        bool Land(TacticalArea a) => a.Enabled && !a.Sea && !a.Spectator;
        foreach (var own in board.Areas.Where(a => Land(a) && a.Owner == board.Country))
        {
            token.ThrowIfCancellationRequested();
            resistance[own.Id] = 0;
            queue.Enqueue(own.Id, 0);
        }
        while (queue.TryDequeue(out int id, out double cost))
        {
            token.ThrowIfCancellationRequested();
            if (cost > resistance[id]) continue;
            foreach (int next in board.Areas[id].Neighbors)
            {
                var area = board.Areas[next];
                if (!Land(area) || area.Owner != board.Country && area.Owner >= 0 && area.Alliance == board.Alliance) continue;
                double candidate = cost + (area.Owner >= 0 && area.Alliance != board.Alliance ? GarrisonHp(area) : 0);
                if (candidate >= resistance[next]) continue;
                resistance[next] = candidate;
                queue.Enqueue(next, candidate);
            }
        }
        Signature = string.Join(',', board.Areas.Where(a => Allows(a.Id)).Select(a => a.Id));
    }

    private static double GarrisonHp(TacticalArea area) => area.Units.Sum(u => (double)Math.Max(0, u.Hp));
    internal double BarrierHp(int target) => Math.Max(0, resistance[target] - GarrisonHp(board.Areas[target]));
    internal bool Allows(int target)
    {
        if (target < 0 || target >= board.Areas.Length) return false;
        var area = board.Areas[target];
        return area.Enabled && !area.Sea && !area.Spectator && area.Owner >= 0 && area.Alliance != board.Alliance
            && BarrierHp(target) > Threshold;
    }

    internal static int BypassTarget(TacticalSnapshot board, int target)
    {
        if (target < 0 || target >= board.Areas.Length) return -1;
        var access = Resolve(board);
        return access.Allows(target)
            && double.IsFinite(access.BarrierHp(target)) && access.BarrierHp(target) > access.Threshold ? target : -1;
    }

    private bool Matches(TacticalSnapshot current)
    {
        if (board.Country != current.Country || board.Alliance != current.Alliance || board.Policy != current.Policy
            || board.LandingArmorReferenceHp != current.LandingArmorReferenceHp || board.Areas.Length != current.Areas.Length) return false;
        if (ReferenceEquals(board.Areas, current.Areas)) return true;
        for (int id = 0; id < board.Areas.Length; id++)
        {
            var before = board.Areas[id];
            var after = current.Areas[id];
            if (ReferenceEquals(before, after)) continue;
            // Sea ownership/HP and our own stack movement cannot change a land
            // corridor. Reuse it while projecting escorts and embarkation slots.
            if (before.Enabled != after.Enabled || before.Sea != after.Sea || before.Spectator != after.Spectator
                || !before.Neighbors.SequenceEqual(after.Neighbors)) return false;
            if (!after.Sea && (before.Owner != after.Owner || before.Alliance != after.Alliance
                || after.Owner >= 0 && after.Alliance != current.Alliance && GarrisonHp(before) != GarrisonHp(after))) return false;
        }
        return true;
    }

    internal static TacticalLandingAccess Resolve(TacticalSnapshot board, CancellationToken token = default) =>
        board.LandingAccess is { } saved && saved.Matches(board) ? saved : new(board, token);

    internal static int ArmorReference(IEnumerable<ArmyDef> definitions)
    {
        var references = definitions.Where(d => !d.IsNavy() && d.hp > 0 && d.armyType is "tank" or "heavytank")
            .GroupBy(d => d.armyType).Select(g => g.Select(d => d.hp).Order().ToArray())
            .Select(values => values[values.Length / 2]).ToArray();
        return references.Length == 0 ? 130 : references.Max();
    }
}
