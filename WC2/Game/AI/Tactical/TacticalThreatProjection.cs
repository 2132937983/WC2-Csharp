namespace WC2.AI;

/// <summary>Immutable enemy contribution plus all movement/range dependencies.
/// A friendly move invalidates routes whose occupancy changed, not unrelated
/// enemy projections. Incomplete searches are never stored.</summary>
internal sealed class TacticalThreatProjection
{
    private readonly int country, alliance, turn, areaCount;
    private readonly AiPolicy policy;
    private readonly bool postAttackPlanning;
    private readonly TacticalArea[] areas;
    private readonly TacticalArea[] topology;
    internal int Work { get; }
    internal int[] Targets { get; }
    internal double Power { get; }

    internal TacticalThreatProjection(TacticalSnapshot board, TacticalReadSet reads, int work,
        int[] targets, double power)
    {
        country = board.Country; alliance = board.Alliance; turn = board.Turn;
        areaCount = board.Areas.Length; policy = board.Policy;
        postAttackPlanning = board.PostAttackPlanning;
        // Keep only dependencies, not every old full-map snapshot from this turn.
        areas = reads.Areas.Select(id => board.Areas[id]).ToArray();
        topology = reads.Topology.Except(reads.Areas).Select(id => board.Areas[id]).ToArray();
        Work = work;
        Targets = targets;
        Power = power;
    }

    internal bool Matches(TacticalSnapshot current)
    {
        if (current.Country != country || current.Alliance != alliance || current.Turn != turn
            || current.Policy != policy || current.Areas.Length != areaCount
            || current.PostAttackPlanning != postAttackPlanning) return false;
        foreach (var old in areas)
            if (!ReferenceEquals(current.Areas[old.Id], old)) return false;
        foreach (var old in topology)
        {
            var now = current.Areas[old.Id];
            if (now.Enabled != old.Enabled || now.Sea != old.Sea || now.X != old.X || now.Y != old.Y
                || !now.Neighbors.SequenceEqual(old.Neighbors)) return false;
        }
        return true;
    }
}
