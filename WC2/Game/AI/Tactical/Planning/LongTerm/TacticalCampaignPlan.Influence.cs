namespace WC2.AI;

internal sealed partial class TacticalCampaignPlan
{
    internal int LandingGoal => Landing?.Target ?? -1;
    internal int FireSupportTarget => Landing?.RequiresBreakthrough == true ? Landing.RouteBlocker : LandingGoal;
    internal bool IsSeedPurchase(TacticalCard card) => Seed is { } seed && card.Area == seed.Area
        && (card.Id == seed.BuildCard || card.Id == seed.DraftCard);

    /// <summary>Cover near the beachhead cannot be recalled to meet passengers
    /// behind it. Equal-distance firing positions and real landing moves remain
    /// legal. A min-range retreat that actually fires on the objective is allowed.</summary>
    internal bool Allows(TacticalProposal proposal) =>
        SeaControl?.Allows(proposal) != false
        && (Landing?.SecondFront != true || Commands(proposal).All(c => !c.Embarkation
            || TacticalLandingAccess.Resolve(board).SecondFront?.Opens(Landing.Target, c.Source) == true))
        && TacticalLandingBatches.Allows(board, Commands(proposal))
        && TacticalPlanConstraints.AllowsCampaign(board, Footholds, Landing, hasCoveringPassengers, LandingDistance, proposal)
        && TacticalPlanConstraints.AllowsBridgeheadHold(board, Bridgeheads, proposal);

    internal TacticalProposal Score(TacticalProposal proposal)
    {
        double bonus = 0;
        int priority = proposal.OperationPriority;
        foreach (var command in Commands(proposal))
        {
            foreach (var bridgehead in Bridgeheads.Where(o => o.RingSecuredTurn < 0))
                if ((bridgehead.ExpansionRing ?? []).Contains(command.Action == AiAction.Move ? command.Destination : command.Target)
                    && command.Action is AiAction.Move or AiAction.Attack)
                    priority = Math.Max(priority, 2);
            if (Landing != null)
            {
                if (command.Action == AiAction.Move && command.Destination == Landing.Target) priority = Math.Max(priority, 3);
                if (command.Action == AiAction.Attack && command.Target == Landing.Target) priority = Math.Max(priority, 2);
                if (command.Action == AiAction.Attack && Landing.RequiresBreakthrough && command.Target == Landing.RouteBlocker)
                    priority = Math.Max(priority, 3);
                if (command.Card?.Area == Landing.Target && command.Card.Category == AiSpend.Strike) priority = Math.Max(priority, 2);
            }
            // Development funding belongs to an independent owned foothold,
            // including when there is no active sea voyage at all.
            if (command.Card != null && IsSeedPurchase(command.Card)) priority = Math.Max(priority, 3);
            if (!landAssignments.TryGetValue(command.Source, out var operation)) continue;
            if (command.Action == AiAction.Attack && command.Target == operation.Target) bonus = Math.Max(bonus, 60);
            if (command.Action == AiAction.Move && command.Destination >= 0)
            {
                var field = Field(operation.Target, false);
                if (field[command.Destination] < field[command.Source]) bonus = Math.Max(bonus, 25);
            }
        }
        return TacticalEliminationPlan.Influence(board, State.Operations.Where(o => o.Kind == AiOperationKind.Elimination),
            proposal with { Score = proposal.Score + bonus, OperationPriority = priority });
    }

    private static IReadOnlyList<TacticalCommand> Commands(TacticalProposal proposal) => proposal.Sequence?.Commands
        ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey,
            proposal.Destination, Card: proposal.Card)];

    internal Dictionary<int, int> AssemblyCoasts() => board.AdaptivePlanning
        ? (board.LandingRegion?.Clusters ?? []).Where(c => c.Faces.Length > 0).SelectMany(c => c.DepartureLand.Concat(c.LaunchLand))
            .Distinct().Where(id => board.Areas[id].Neighbors.Any(n => board.Areas[n].Sea))
            .ToDictionary(id => id, id => board.Areas[id].Neighbors.Where(n => board.Areas[n].Sea)
                .Select(n => LandingDistance(n)).DefaultIfEmpty(Unreachable).Min())
        : Landing == null ? null
        : board.Areas.Where(a => OwnLand(a) && a.Neighbors.Any(n => board.Areas[n].Sea && Passable(board.Areas[n]))
            && LandingDistance(a.Id) < Unreachable).ToDictionary(a => a.Id, a => LandingDistance(a.Id));
}
