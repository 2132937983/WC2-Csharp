namespace WC2.AI;

internal static class TacticalLandingOrder
{
    // Reorder only the movement slots belonging to the same cluster. Combat,
    // economics and other clusters retain their relative scheduling priority.
    internal static TacticalProposal[] Rank(TacticalSnapshot board, TacticalProposal[] proposals)
    {
        if (board.LandingRegion?.Clusters == null) return proposals;
        var result = proposals.ToArray();
        foreach (var cluster in board.LandingRegion.Clusters.Where(c => c.Faces.Length > 0))
        {
            var slots = Enumerable.Range(0, result.Length).Where(i =>
                result[i].Action == AiAction.Move && cluster.Sea.Contains(result[i].Source)
                && cluster.FaceDepth[result[i].Source] < TacticalLandingClusters.Far).ToArray();
            var moves = slots.Select(i => result[i]).OrderBy(p => cluster.FaceDepth[p.Source]).ToArray();
            for (int i = 0; i < slots.Length; i++) result[slots[i]] = moves[i];
        }
        return result;
    }
}
