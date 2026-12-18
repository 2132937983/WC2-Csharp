namespace WC2.AI;

/// <summary>Single orchestration entry for persistent intent. Maritime geography
/// is prepared before tactical pressure collection; regional choices use that
/// pressure afterwards. Both phases publish into the same campaign registry.</summary>
internal static class TacticalLongTermPlanning
{
    internal static TacticalSnapshot Prepare(TacticalSnapshot board, CancellationToken token, TacticalTopologyIndex topology = null)
    {
        if (board.AdaptivePlanning) board = board with { RecoveryReserve = TacticalRecoveryReserve.Resolve(board,token) };
        if (board.PostAttackPlanning)
            board = board with
            {
                LandingAccess = TacticalLandingAccess.Resolve(board, token)
            };
        // Maritime state is an input to landing-region resolution.  Resolve it
        // first so the first planning pass can publish candidates as well;
        // previously LandingRegion was evaluated against the previous turn's
        // Maritime value and was commonly null on initial activation.
        if (board.PersistentPlanning)
            board = board with
            {
                Maritime = TacticalMaritimeCampaign.Assess(board, token)
            };
        if (board.AdaptivePlanning)
            board = board with
            {
                LandingRegion = TacticalLandingRegionResolver.Resolve(board,
                    TacticalLandingAccess.Resolve(board, token), token)
            };
        if (board.PersistentPlanning)
            board = board with
            {
                Topology = TacticalTopologyIndex.Resolve(board, token, topology)
            };
        if (!board.PersistentPlanning)
            return board;
        board = board with { MaritimeFunding = TacticalMaritimeFunding.Assess(board, token) };
        var campaign = new TacticalCampaignPlan(board, token);
        return board with
        {
            Campaign = campaign,
            CampaignState = campaign.State
        };
    }

    internal static TacticalSnapshot AssessRegions(TacticalSnapshot board, double[] pressure, CancellationToken token)
    {
        if (!board.AdaptivePlanning)
            return board;
        var regions = new TacticalOperationalPlan(board, pressure, token);
        board.Campaign?.AttachRegistry(regions.State);
        return board with
        {
            Operational = regions,
            CampaignState = regions.State
        };
    }
}
