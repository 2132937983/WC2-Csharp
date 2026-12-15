using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalTopologySelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Topology index: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        var board = template with { Country = 0, Alliance = 1, Areas = Enumerable.Range(0, 3).Select(id =>
            new TacticalArea(id, id == 0 ? 0 : 1, id == 0 ? 1 : 2, true, id == 2, false, id * 100, 0,
                NORMAL, NO_INSTALLATION, 0, 0, 0, id == 1 ? [] : [1], [])).ToArray() };
        var index = TacticalTopologyIndex.Resolve(board);
        Check(index.Incoming[1].SequenceEqual([0, 2]) && index.Islands.SequenceEqual([0, 0, -1]),
            "reverse links retain directed edge order and geographic islands retain the original land connectivity");
        var owned = board with { Topology = index, Money = board.Money + 100, Areas = board.Areas.Select(a => a with { Owner = 0, Alliance = 1 }).ToArray() };
        Check(ReferenceEquals(TacticalTopologyIndex.Resolve(owned), index),
            "ownership and treasury changes reuse immutable geography while leaving tactical reassessment to its planners");
        var changed = owned.Areas.ToArray(); changed[1] = changed[1] with { Enabled = false };
        Check(!index.Matches(owned with { Areas = changed }) && !ReferenceEquals(TacticalTopologyIndex.Resolve(owned with { Areas = changed }), index),
            "changing area enable state invalidates the geographic cache");
        changed = owned.Areas.ToArray(); changed[0] = changed[0] with { Neighbors = [] };
        Check(!index.Matches(owned with { Areas = changed }) && TacticalTopologyIndex.Resolve(owned with { Areas = changed }).Islands.SequenceEqual([0, 1, -1]),
            "same-size changed links rebuild reverse topology and islands rather than reusing stale connectivity");
        var copied = owned with { Areas = owned.Areas.Select(a => a with { Neighbors = a.Neighbors.ToArray() }).ToArray() };
        Check(ReferenceEquals(TacticalTopologyIndex.Resolve(copied), index), "equivalent copied topology can reuse the immutable index");
        var cold = new TacticalOperationalMap(owned with { Topology = null }, [0, 10, 0], CancellationToken.None);
        var warm = new TacticalOperationalMap(owned, [0, 10, 0], CancellationToken.None);
        Check(cold.Islands.SequenceEqual(warm.Islands) && JsonSerializer.Serialize(cold.Regions) == JsonSerializer.Serialize(warm.Regions),
            "warm topology preserves exact region assignments while front ownership and pressure are freshly evaluated");
        return checks;
    }
}
