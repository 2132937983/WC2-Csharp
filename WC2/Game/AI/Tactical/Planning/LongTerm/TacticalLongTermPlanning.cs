namespace WC2.AI;

/// <summary>Single orchestration entry for persistent intent. Maritime geography
/// is prepared before tactical pressure collection; regional choices use that
/// pressure afterwards. Both phases publish into the same campaign registry.</summary>
internal static class TacticalLongTermPlanning
{
    internal static TacticalSnapshot Prepare(TacticalSnapshot board, CancellationToken token, TacticalTopologyIndex topology = null)
    {
        // Persistent planning is intentionally staged. The first activation
        // forms local armies and standing clusters before any plan exists.
        // Later passes review the world and publish the complete plan set,
        // while force organization performs split/reform and old-executor
        // migration before assigning new plans.
        if (board.OrganizedPlanning)
        {
            var foundation = TacticalForceArmies.Form(board, token);
            if (foundation.Clusters.Length == 0)
            {
                // On first activation, local commands exist before either
                // maritime or land intent is selected. No candidate mission
                // is allowed to define the initial national manpower pool.
                var seedBoard = board with { CampaignState = (board.CampaignState ?? new()) with
                    { Plans = [], Forces = foundation }, ForceFoundation = foundation,
                    Campaign = null, Operational = null, LandingRegion = null, Organization = null };
                foundation = new TacticalForceOrganization(seedBoard, token).State;
            }
            board = board with { ForceFoundation = foundation,
                CampaignState = (board.CampaignState ?? new()) with { Forces = foundation } };
        }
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

    internal static TacticalSnapshot AssessRegions(TacticalSnapshot board, double[] pressure, CancellationToken token,
        TacticalForceOrganization previousOrganization = null)
    {
        if (!board.AdaptivePlanning)
            return board;
        var regions = new TacticalOperationalPlan(board, pressure, token);
        board.Campaign?.AttachRegistry(regions.State);
        board = board with
        {
            Operational = regions,
            CampaignState = regions.State
        };
        if (board.OrganizedPlanning)
        {
            var organization = previousOrganization?.Matches(board) == true
                ? previousOrganization : new TacticalForceOrganization(board, token);
            board = board with { Organization = organization, CampaignState = board.CampaignState with { Forces = organization.State } };
            board.Campaign?.AttachRegistry(board.CampaignState);
        }
        return board;
    }
}
