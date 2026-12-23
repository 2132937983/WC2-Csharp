namespace WC2.AI;

internal sealed partial class TacticalForceOrganization
{
    internal TacticalProposal Influence(TacticalProposal proposal)
    {
        var draft = TacticalCoverGuard.Commands(proposal).FirstOrDefault(c => c.Card?.Recruit != null);
        var group = draft != null ? ProductionOwner(draft.Source, draft.Card.Recruit, proposal) : Owner(proposal.UnitKey);
        if (group == null || group.Task.Length == 0 || !tasks.ContainsKey(group.Task)) return proposal;
        var duties = Duties(group).ToArray();
        int destination = proposal.Destination >= 0 ? proposal.Destination : proposal.Target;
        double progress = destination >= 0 && destination < board.Areas.Length
            ? duties.Max(task => (double)Math.Clamp(TaskDistance(task, proposal.Source) - TaskDistance(task, destination), -2, 2)) : 0;
        double strength = group.Units.Where(liveUnits.ContainsKey).Sum(id => TacticalUnitStrength.EvaluatePower(liveUnits[id]));
        double need = Required(group);
        double shortage = draft == null ? 0 : Math.Clamp((need - strength) / Math.Max(1, need), 0, 1);
        return proposal with { Score = proposal.Score * Math.Max(.05, 1 + progress * board.Policy.ForceProgressWeight
            + shortage * board.Policy.ForceRecruitDeficitWeight) };
    }

    internal (string Key, AiLongTermPlan Intent)? Funding(TacticalProposal proposal)
    {
        var command = TacticalCoverGuard.Commands(proposal).FirstOrDefault(c => c.Card?.Recruit != null && c.ClusterId > 0);
        if (command == null || !groups.TryGetValue(command.ClusterId, out var group)
            || !tasks.TryGetValue(group.Task, out var task)) return null;
        return (task.Key, task.Intent);
    }

    internal TacticalProposal Authorize(TacticalProposal proposal)
    {
        var commands = TacticalCoverGuard.Commands(proposal);
        var bound = new List<TacticalCommand>();
        var produced = new Dictionary<long, long>();
        foreach (var command in commands)
        {
            var group = command.UnitKey > 0 ? Owner(command.UnitKey) : null;
            if (command.UnitKey > 0 && group == null) return null;
            if (group != null && command.Action == AiAction.Move && command.Destination >= 0)
            {
                // Territorial occupancy is never exclusive to a cluster. Only
                // unrelated departures are refused; joint local combat remains legal.
                bool localBattle = commands.Any(c => c.Action == AiAction.Attack && c.Target >= 0
                    && (c.Target == command.Destination || board.Areas[c.Target].Neighbors.Contains(command.Destination)));
                bool encirclement = command.EncirclementTarget >= 0;
                bool recoveryRetreat = proposal.Reason?.StartsWith("wounded recovery retreat", StringComparison.Ordinal) == true;
                bool portUnblock = proposal.Reason?.StartsWith("unblock port", StringComparison.Ordinal) == true;
                // A rear/garrison cluster may be promoted into a landing
                // executor without its legacy role being rewritten first.
                // The embark command is the authoritative hand-off for this
                // turn, so the generic garrison sea-departure guard must not
                // cancel a verified landing mission.
                bool landingDeparture = command.Embarkation
                    && board.LandingRegion?.ClusterAt(command.Source) is not null
                    && (proposal.Destination >= 0 || command.LandingObjective >= 0);
                var actor = command.Source >= 0 && command.Source < board.Areas.Length
                    ? board.Areas[command.Source].Units.FirstOrDefault(u => u.Key == command.UnitKey)
                    : null;
                bool safeGarrisonDeparture = landingDeparture && actor is not null
                    && TacticalGarrison.SafeLandingDeparture(board, board.Areas[command.Source], actor,
                        garrisonArrivalTimes);
                if (!localBattle && !encirclement && group.Role == AiForceRole.Garrison
                    && !safeGarrisonDeparture && !board.Areas[command.Source].Sea
                    && board.Areas[command.Destination].Sea) return null;
                if (!localBattle && !encirclement && !recoveryRetreat && !portUnblock && group.Role is AiForceRole.Attack or AiForceRole.Defense && group.Task.Length > 0
                    && Duties(group).All(task => TaskDistance(task, command.Destination) > TaskDistance(task, command.Source)
                        + board.Policy.ForceManeuverSlack)) return null;
            }
            long id = group?.Id ?? produced.GetValueOrDefault(command.UnitKey);
            if (command.Card?.Recruit != null)
            {
                var recipient = ProductionOwner(command.Source, command.Card.Recruit, proposal);
                id = recipient?.Id ?? id;
                if (command.ProducesUnitKey < -1) produced[command.ProducesUnitKey] = id;
            }
            bound.Add(command with { ClusterId = id, ProducesUnitKey = command.Card?.Recruit != null
                && command.ProducesUnitKey == -1 ? -9000000000L - bound.Count : command.ProducesUnitKey });
        }
        return proposal with { Sequence = new(bound) };
    }

    private AiForceCluster ProductionOwner(int area, TacticalUnit recruit, TacticalProposal proposal)
        => groups.Values.Where(c => tasks.TryGetValue(c.Task, out var t) && Fits(t, new(area, [recruit])))
            .OrderByDescending(c => c.Task == proposal.BudgetOwner)
            .ThenBy(c => MemberDistance(c, area)).ThenBy(c => TaskDistance(tasks[c.Task], area)).ThenBy(c => c.Id).FirstOrDefault()
            ?? groups.Values.Where(c => c.Role == AiForceRole.Garrison && c.Task.Length == 0
                && c.GuardAnchor == guardRegions.At(area)).OrderBy(c => c.Id).FirstOrDefault();
}
