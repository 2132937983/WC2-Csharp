namespace WC2.AI;

internal static class TacticalForceCooperation
{
    internal static AiForceCooperationRequest Propose(TacticalSnapshot board, AiForceCluster source,
        int ally, int target, string purpose, double offered, double required)
    {
        if (source == null || source.Id <= 0 || ally < 0 || target < 0 || target >= board.Areas.Length
            || string.IsNullOrWhiteSpace(purpose) || offered < 0 || required < 0) return null;
        string key = $"{board.Country}/{source.Id}/{ally}/{target}/{purpose}";
        return new(key, board.Country, source.Id, ally, target, purpose, offered, required,
            board.Turn, board.Turn + Math.Max(1, board.Policy.ForceCommitmentTurns + 1));
    }

    internal static AiForceCooperationStatus Evaluate(TacticalSnapshot board,
        AiForceCooperationRequest request, AiForceCluster[] ownClusters)
    {
        if (request == null || request.ToCountry != board.Country || request.ExpiresTurn < board.Turn)
            return AiForceCooperationStatus.Expired;
        var nearby = ownClusters.Where(c => c.Units.Length > 0 && c.Role != AiForceRole.Garrison
            && (c.Target == request.Target || c.Anchor == request.Target)).ToArray();
        if (nearby.Length == 0) return AiForceCooperationStatus.Deferred;
        // Force state stores membership, while power is recomputed by the
        // receiving country's live snapshot. Presence is therefore only the
        // first gate; budget and combat planners make the final strength test.
        return nearby.SelectMany(c => c.Units).Distinct().Any()
            ? AiForceCooperationStatus.Accepted : AiForceCooperationStatus.Declined;
    }
}
