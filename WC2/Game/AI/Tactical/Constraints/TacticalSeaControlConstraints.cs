namespace WC2.AI;

internal sealed partial class TacticalSeaControlPlan
{
    private bool ClearedRegionalPort(Mission mission, int destination)
    {
        var area = board.Areas[destination];
        return area.Enabled && !area.Busy && !area.Spectator && area.Type == PORT && area.Units.Length == 0
            && area.Owner != board.Country && (area.Owner < 0 || area.Alliance != board.Alliance)
            && mission.Sea.Contains(destination);
    }

    internal TacticalProposal Protect(TacticalProposal proposal)
    {
        if (proposal?.Sequence?.Commands.Any(c => c.Embarkation) != true)
            return proposal;
        return proposal with
        {
            Sequence = new(ProtectEmbarkation(proposal.Sequence.Commands))
        };
    }

    /// <summary>Preserve a promised coast-side escort through actual execution.
    /// A ship can arrive earlier in the same accepted sequence; it must really
    /// be there before the passenger enters, rather than merely being assigned.</summary>
    internal TacticalCommand[] ProtectEmbarkation(IEnumerable<TacticalCommand> commands)
    {
        var positions = board.Areas.Where(a => a.Owner == board.Country && a.Sea)
            .SelectMany(a => a.Units.Where(Navy).Select(u => (u.Key, Area: a.Id)))
            .ToDictionary(p => p.Key, p => p.Area);
        var result = new List<TacticalCommand>();
        long synthetic = int.MinValue;
        foreach (var command in commands)
        {
            if (command.Card?.Recruit is { } recruit && Navy(recruit))
                positions[command.ProducesUnitKey < -1 ? command.ProducesUnitKey : synthetic++] = command.Target;
            if (command.Action == AiAction.Move && positions.ContainsKey(command.UnitKey))
                positions[command.UnitKey] = command.Destination;
            result.Add(command.Embarkation && command.Destination >= 0 && (positions.Values.Contains(command.Destination)
                || board.Areas[command.Destination].Neighbors.Any(id => positions.Values.Contains(id)))
                ? command with
                {
                    RequiresEmbarkEscort = true
                } : command);
        }
        return result.ToArray();
    }

    /// <summary>Hold the selected regional navy to its own task. This constrains
    /// planning, not game legality. Existing sea passengers may land or escape;
    /// new departures wait for naval control, not for an offshore rendezvous.</summary>
    internal bool Allows(TacticalProposal proposal)
    {
        var commands = TacticalCoverGuard.Commands(proposal);
        var moved = new Dictionary<long, int>();
        var newShips = new Dictionary<long, int>();
        foreach (var command in commands)
        {
            if (command.Card?.Recruit is { } recruit && Navy(recruit))
                newShips[command.ProducesUnitKey] = command.Target;
            if (command.Action != AiAction.Move || command.Destination < 0)
                continue;
            var actor = board.Areas[command.Source].Units.FirstOrDefault(u => u.Key == command.UnitKey);
            if (actor == null)
                continue;
            int source = moved.GetValueOrDefault(actor.Key, command.Source);
            int destination = command.Destination;
            if (actor.Definition.IsNavy())
            {
                if (board.AdaptivePlanning && !proposal.Reason.Contains("clear", StringComparison.OrdinalIgnoreCase)
                    && board.LandingRegion?.ClusterAt(source) is { } cluster
                    && cluster.FaceDepth[source] < TacticalLandingClusters.Far
                    && cluster.FaceDepth[destination] < TacticalLandingClusters.Far
                    && cluster.FaceDepth[destination] >= cluster.FaceDepth[source])
                {
                    var riskRules = new TacticalRules(board with
                    {
                        Policy = board.Policy with { OccupationThreatMode = 1 }
                    }, CancellationToken.None, board.Policy.ProtectionPlanningNodes);
                    var before = TacticalOccupation.Assess(riskRules, board.Areas[source], board.Areas[source], actor);
                    var after = TacticalOccupation.Assess(riskRules, board.Areas[source], board.Areas[destination], actor);
                    if (before.Complete && after.Complete
                        && after.Damage > before.Damage + Math.Max(10, actor.Hp * .25))
                        return false;
                }
                bool emergencyEscort = proposal.CoordinatedConvoy && UrgentEscortAvailable(actor.Key)
                    && (board.Areas[destination].Units.Any(u => TacticalCoverGuard.NeedsScreen(u, board.Policy))
                        || commands.Any(c => c.Action == AiAction.Move && c.Destination == destination
                            && board.Areas[c.Source].Units.Any(u => u.Key == c.UnitKey && TacticalCoverGuard.NeedsScreen(u, board.Policy))));
                bool landingTransfer = proposal.CoordinatedConvoy && HasVoyage
                    && landing?.Activity != AiPlanActivity.Suspended
                    && IsLandingSea(destination);
                if (assignments.TryGetValue(actor.Key, out var mission)
                    && !emergencyEscort && !landingTransfer
                    && (proposal.NavalRegion != mission.Operation.SeaControl.Region
                        || MissionDistance(mission, destination) > MissionDistance(mission, source)
                            && !ClearedRegionalPort(mission, destination)))
                    return false;
                if (assembly.TryGetValue(actor.Key, out int meeting)
                    && !emergencyEscort
                    && (proposal.NavalRegion != meeting
                        || destination != meeting && SeaDistance([meeting], destination) >= SeaDistance([meeting], source)))
                    return false;
            }
            else if (command.Embarkation && !board.Areas[source].Sea && board.Areas[destination].Sea
                && command.EncirclementTarget < 0)
            {
                bool clusterDeparture = board.LandingRegion?.ClusterAt(source) is { Faces.Length: > 0 } cluster
                    && cluster.DepartureLand.Contains(source)
                    && TacticalLandingAccess.Resolve(board).Departure?.Normal(source, TacticalUnitStrength.MaximumMovement(actor)) == true
                    && (command.LandingObjective < 0 || TacticalLandingAccess.Resolve(board).Departure.NormalTarget(source, command.LandingObjective));
                bool portWork = board.Areas[destination].Type == PORT && board.Areas[destination].Owner != board.Country && IsQuietLand(source)
                    && all.Any(m => m.Sea.Contains(destination))
                    && (!board.AdaptivePlanning || TacticalLandingAccess.Resolve(board).Departure?.Normal(source,
                        TacticalUnitStrength.MaximumMovement(actor)) == true);
                if (board.AdaptivePlanning && !clusterDeparture && !portWork
                    && (command.LandingBypassTarget < 0 || TacticalLandingAccess.BypassTarget(board, command.LandingBypassTarget, source) < 0))
                    return false;
                if (!portWork && !clusterDeparture && landing?.Activity == AiPlanActivity.Suspended) return false;
                bool lowLossEntry = ClusterEntryRiskAcceptable(actor, source, destination);
                if (!portWork && HasVoyage && !LandingReady && !CanStage(actor, source, destination)
                    && !lowLossEntry)
                    return false;
                if (!portWork && HasVoyage)
                {
                    // This assembly check is deliberately own-side only.  An
                    // enemy ship never counts as an escort; it is accounted
                    // for separately by ClusterEntryRiskAcceptable.
                    bool HasFriendlyEscort(int id) => newShips.Values.Contains(id)
                        || navalPositions.Any(p => moved.GetValueOrDefault(p.Key, p.Value) == id);
                    var neighboring = board.Areas[source].Neighbors.Where(Sea).ToArray();
                    // Friendly escort is a preference.  If it is absent,
                    // permit the departure whenever the actual next-turn
                    // threat remains within the voyage loss tolerance.  The
                    // enemy's presence is therefore handled by damage/risk,
                    // rather than by a blanket escort requirement.
                    bool safeEntry = HasFriendlyEscort(destination) || lowLossEntry;
                    if (neighboring.Any(HasFriendlyEscort) && !HasFriendlyEscort(destination) && !safeEntry)
                        return false;
                    if (!HasFriendlyEscort(destination) && assembly.Any(p => neighboring.Contains(p.Value)) && !safeEntry)
                        return false;
                }
            }
            moved[actor.Key] = destination;
        }
        return true;
    }

    private bool ClusterEntryRiskAcceptable(TacticalUnit unit, int source, int destination)
    {
        var query = new TacticalRules(board with
        {
            Policy = board.Policy with { OccupationThreatMode = 1 }
        }, CancellationToken.None, board.Policy.ProtectionPlanningNodes);
        var arriving = unit with { Cards = unit.Cards | (1 << (int)CARRIER) };
        var risk = TacticalOccupation.Assess(query, board.Areas[source], board.Areas[destination], arriving);
        var field = TacticalThreatField.ForUnit(query, destination, arriving);
        double damage = Math.Max(risk.Damage, field.Damage);
        return risk.Complete && damage <= unit.Hp * Math.Max(
            board.Policy.UnsupportedVoyageLossTolerance,
            board.Policy.SeaControlArrivalLossTolerance);
    }

    private bool IsLandingSea(int area)
    {
        if (area < 0 || area >= board.Areas.Length || !board.Areas[area].Sea)
            return false;
        if (landing?.Target >= 0 && board.Areas[landing.Target].Neighbors.Contains(area))
            return true;
        return board.AdaptivePlanning
            ? board.LandingRegion?.Clusters?.Any(c => c.FaceDepth[area] < TacticalLandingClusters.Far) == true
            : board.LandingRegion?.Candidates.Any(c => board.Areas[c.Target].Neighbors.Contains(area)) == true;
    }

    internal TacticalProposal Influence(TacticalProposal proposal)
    {
        bool navyBattle = TacticalCoverGuard.Commands(proposal).Any(c => c.Action == AiAction.Attack
            && board.Areas[c.Source].Units.Any(u => u.Key == c.UnitKey && Navy(u))
            && all.Any(m => m.Enemies.Any(a => a.Id == c.Target)));
        if (!navyBattle)
            return proposal;
        return proposal with
        {
            Score = proposal.Score + 100,
            OperationPriority = Math.Max(2, proposal.OperationPriority)
        };
    }
}
