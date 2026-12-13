namespace WC2.AI;

/// <summary>Global land-front objectives, shared by sector workers. Empty hostile
/// land is also an alternative, so a fortress does not get sole-target priority
/// while another land route can still be opened.</summary>
internal sealed class TacticalObjectives
{
    private readonly TacticalArea[] observed;
    internal string Signature { get; }
    internal int SoleLandTarget { get; }

    internal TacticalObjectives(TacticalSnapshot board)
    {
        observed = board.Areas;
        var targets = board.Areas.Where(a => a.Owner == board.Country && a.Enabled && !a.Sea && !a.Spectator)
            .SelectMany(a => a.Neighbors).Distinct().Select(id => board.Areas[id])
            .Where(a => a.Enabled && !a.Sea && !a.Spectator && a.Owner >= 0
                && a.Alliance != board.Alliance && a.Alliance != (int)NEUTRAL)
            .Select(a => a.Id).Order().ToArray();
        Signature = string.Join(",", targets);
        SoleLandTarget = targets.Length == 1 ? targets[0] : -1;
    }

    internal bool Matches(TacticalSnapshot board) => ReferenceEquals(observed, board.Areas);
}
