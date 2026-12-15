namespace WC2.AI;

internal static class TacticalBridgeheadLifecycle
{
    internal static AiOperation FromLanding(AiOperation operation, TacticalSnapshot board) => operation with
    {
        Kind = board.AdaptivePlanning ? AiOperationKind.BridgeheadExpansion : AiOperationKind.Foothold,
        Origin = operation.Target, LastProgressTurn = board.Turn, BestDistance = 0,
        ExpansionRing = board.AdaptivePlanning ? board.Areas[operation.Target].Neighbors.Where(id => Eligible(board.Areas[id]))
            .Distinct().Order().ToArray() : null, RingSecuredTurn = -1
    };
    private static bool Eligible(TacticalArea a) => a.Enabled && !a.Sea && !a.Spectator;

    internal static AiOperation Review(AiOperation operation, TacticalSnapshot board)
    {
        if (operation.Target < 0 || operation.Target >= board.Areas.Length || board.Areas[operation.Target].Owner != board.Country
            || !Eligible(board.Areas[operation.Target])) return null;
        var ring = operation.ExpansionRing ?? board.Areas[operation.Target].Neighbors.Where(id => Eligible(board.Areas[id])).Distinct().Order().ToArray();
        // A friendly faction securing part of the ring also fulfills that part;
        // the plan never tries to annex allied or neutral territory.
        bool secured = ring.All(id => !Eligible(board.Areas[id]) || board.Areas[id].Owner >= 0 && board.Areas[id].Alliance == board.Alliance);
        int since = secured ? operation.RingSecuredTurn >= 0 ? operation.RingSecuredTurn : board.Turn : -1;
        if (secured && board.Turn - since >= board.Policy.BridgeheadHoldTurns) return null;
        return operation with { ExpansionRing = ring, RingSecuredTurn = since };
    }
}
