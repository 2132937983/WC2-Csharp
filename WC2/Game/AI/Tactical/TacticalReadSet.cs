namespace WC2.AI;

/// <summary>Worker-local dependency recording. A range scan reads topology, not
/// every army on the map; actual targets and movement checks read full area state.</summary>
internal sealed class TacticalReadSet
{
    internal readonly HashSet<int> Areas = new();
    internal readonly HashSet<int> Topology = new();
    internal readonly HashSet<int> JointTargets = new();
    internal void Area(int id) => Areas.Add(id);
    internal void Map(int id) => Topology.Add(id);

    internal void Ring(TacticalSnapshot board, params int[] changed)
    {
        foreach (int id in changed.SelectMany(n => board.Areas[n].Neighbors.Prepend(n)).Distinct())
        {
            Areas.Add(id);
            foreach (int neighbor in board.Areas[id].Neighbors) Areas.Add(neighbor);
        }
    }
}
