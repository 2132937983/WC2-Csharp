using System.Globalization;

namespace WC2.AI;

/// <summary>Intent and resource demand over geographic fronts. All assessments
/// finish before worker publication. Every change records its reason; no live
/// moves or purchases are submitted by a long-term plan.</summary>
internal sealed class TacticalOperationalPlan
{
    private readonly TacticalSnapshot board;
    private readonly Dictionary<int, TacticalStrategicOperation> assignments = new();
    private readonly Dictionary<int, HashSet<int>> influenceAreas = new();
    internal TacticalOperationalMap Geography { get; }
    internal TacticalStrategicOperation[] Operations { get; }
    internal AiCampaignState State { get; }
    internal string Signature { get; }
    internal double[] Demand { get; }
    internal int[] LandingTargets { get; }
    internal TacticalAdvantageExpansion Expansion { get; }

    internal TacticalOperationalPlan(TacticalSnapshot board, double[] pressure, CancellationToken token)
    {
        this.board = board;
        Geography = new(board, pressure, token);
        Expansion = new(board, token);
        Demand = new double[board.Areas.Length];
        var lifecycleState = AiLongTermLifecycle.ReviewOwnership(board.Campaign?.State ?? board.CampaignState ?? new(),
            new TacticalPlanWorld(board)).State;
        var previous = lifecycleState.StrategicOperations;
        var result = new List<TacticalStrategicOperation>();
        var allowance = new TacticalWorkBudget(board.Policy.OperationalPlanningNodes);
        foreach (var region in Geography.Regions.OrderByDescending(r => r.Members.Max(id => board.Areas[id].StrategicValue)).ThenBy(r => r.Id))
        {
            if (result.Count >= board.Policy.MaxOperations || allowance.Exhausted)
                break;
            token.ThrowIfCancellationRequested();
            var members = region.Members.Select(id => board.Areas[id]).ToArray();
            var protectedAreas = members.Where(a => a.StrategicValue >= board.Policy.GarrisonValueThreshold).Select(a => a.Id).ToArray();
            var anchor = members.OrderByDescending(a => TacticalPreferences.ProtectedAreaValue(a, board.Policy)).ThenBy(a => a.Id).First();
            if (protectedAreas.Length == 0)
                protectedAreas = [anchor.Id];
            var old = previous
                .Where(p => !p.Maritime && p.IslandIds.Contains(region.Island) && members.Any(a => a.Id == p.Anchor)).OrderByDescending(p => p.Region == region.Id)
                .ThenBy(p => p.Region).FirstOrDefault();
            var scope = region.Neighborhood.Concat(region.Members).ToHashSet();
            var response = TacticalEnemyResponse.Evaluate(board, scope, Math.Max(128, board.Policy.OperationalPlanningNodes / Math.Max(1, Geography.Regions.Length)), token);
            double protectedValue = protectedAreas.Sum(id => TacticalPreferences.ProtectedAreaValue(board.Areas[id], board.Policy));
            double risk = response.Loss / Math.Max(1, protectedValue);
            bool defending = risk >= (old?.Goal == StrategicGoal.Protect ? board.Policy.DefenceExitRisk : board.Policy.DefenceEnterRisk)
                || old?.Goal == StrategicGoal.Protect && !response.Complete;
            var rules = new TacticalRules(board, token, sharedBudget: allowance);
            var targetCandidates = scope
                .Select(id => board.Areas[id])
                .Where(a => !a.Sea && Geography.Islands[a.Id] == region.Island && rules.Hostile(a)).OrderByDescending(a => a.StrategicValue >= board.Policy.GarrisonValueThreshold).ThenByDescending(TacticalPreferences.LandObjectiveValue)
                .ThenBy(a => a.Id).Take(board.Policy.ResponseCandidates)
                .ToArray();
            double assignedPower = members.SelectMany(a => a.Units).Where(u => u.Hp > 0).Sum(TacticalUnitStrength.EvaluatePower);
            var alternatives = new List<(int Target, StrategicApproach Approach, double Own, double Enemy, double Value)>();
            alternatives.Add((anchor.Id, StrategicApproach.Hold, assignedPower, 0, defending ? TacticalPreferences.HoldOperationValue(protectedValue, response.Loss, board.Policy) : 0));
            foreach (var target in targetCandidates)
            {
                if (!rules.TryWork())
                    break;
                var forces = TacticalAdvanceForces.Assess(rules, [target.Id], region.Border,
                    new HashSet<int>(), region.Members.ToHashSet());
                if (!forces.Complete)
                    continue;
                // Assess excludes own reserves assigned to another front, while
                // retaining weighted allied fire that can reach this battle.
                double own = forces.FriendlyPower;
                double enemy = Math.Max(forces.EnemyPower, target.Units.Sum(TacticalUnitStrength.EvaluatePower));
                bool reinforce = enemy <= Math.Max(1, own) * board.Policy.ReinforceResistanceRatio;
                // Excess resistance is an opportunity to hold or redirect,
                // not an automatic instruction to assault the same objective.
                if (!reinforce && own > 0)
                    continue;
                double value = TacticalPreferences.CaptureOperationValue(
                    TacticalPreferences.ProtectedAreaValue(target, board.Policy),
                    own,
                    enemy,
                    forces.Incoming,
                    defending ? response.Loss : 0,
                    board.Policy
                );
                alternatives.Add((target.Id, defending ? StrategicApproach.Concentrate : reinforce && enemy > own ? StrategicApproach.Reinforce : StrategicApproach.Advance, own, enemy, value));
            }

            if (!defending)
                foreach (var candidate in Expansion.Candidates(region.Border.Append(anchor.Id)))
                {
                    var target = board.Areas[candidate.Target];
                    double value = (TacticalPreferences.CaptureOperationValue(TacticalPreferences.ProtectedAreaValue(target, board.Policy),
                        assignedPower, candidate.Density.EnemyPower, 0, 0, board.Policy)
                        - candidate.Distance * board.Policy.AdvantageTravelCost) * board.Policy.AdvantageExpansionPreference;
                    alternatives.Add((target.Id, StrategicApproach.Advance, assignedPower, candidate.Density.EnemyPower, value));
                }
            if (alternatives.Count == 0)
                continue;
            var best = alternatives.OrderByDescending(a => a.Value).ThenBy(a => a.Target).First();
            var retained = alternatives.Where(a => a.Target == old?.Target).OrderByDescending(a => a.Value).FirstOrDefault();
            bool viable = old != null && retained.Target == old.Target && alternatives.Any(a => a.Target == old.Target)
                && retained.Enemy <= Math.Max(1, retained.Own) * board.Policy.ReinforceResistanceRatio;
            if (viable && best.Value - retained.Value <= Math.Max(1, Math.Abs(retained.Value)) * board.Policy.PlanSwitchMargin)
                best = retained;
            var approach = best.Approach;
            var goal = defending ? StrategicGoal.Protect : Expansion.IsObjective(best.Target)
                ? StrategicGoal.ExpandAdvantage : StrategicGoal.Capture;
            if (old != null && best.Target != old.Target && !defending && best.Approach != StrategicApproach.Hold)
                approach = StrategicApproach.Redirect;
            var operation = new TacticalStrategicOperation(
                region.Id,
                anchor.Id,
                best.Target,
                goal,
                approach,
                old?.Target == best.Target && old.Goal == goal ? old.StartedTurn : board.Turn,
                board.Turn,
                best.Own,
                best.Enemy,
                response.Loss,
                best.Value,
                region.Members,
                protectedAreas,
                [region.Island],
                string.Create(CultureInfo.InvariantCulture, $"{approach}; risk={risk:0.00}; resistance={best.Enemy:0.0}/{best.Own:0.0}; {(old == null ? "new intent" : best.Target != old.Target ? "alternative exceeds commitment margin" : "objective remains competitive")}")
            );
            double EnemyValue(int id) => rules.Hostile(board.Areas[id])
                ? board.Areas[id].Units.Sum(u => Math.Max(0, u.Hp)) + Math.Max(0, board.Areas[id].StrategicValue) : 0;
            double targetProgress = EnemyValue(best.Target);
            double regionalProgress = scope.Sum(EnemyValue);
            bool sameIntent = old != null && old.Target == best.Target && old.Goal == goal;
            int lastProgress = sameIntent ? old.LastProgressTurn >= 0 ? old.LastProgressTurn : old.StartedTurn : board.Turn;
            bool Reduced(double before, double after) => before >= 0
                && before - after >= Math.Max(1, before * board.Policy.SiegeProgressFraction);
            // Compare the previous footprint, so expanding a region does not
            // hide real flank losses behind newly observed enemy reinforcements.
            double comparable = (old?.ProgressAreas ?? scope.ToArray()).Sum(EnemyValue);
            if (sameIntent && (Reduced(old.TargetProgressValue, targetProgress) || Reduced(old.RegionalProgressValue, comparable)))
                lastProgress = board.Turn;
            operation = operation with { LastProgressTurn = lastProgress, TargetProgressValue = targetProgress,
                RegionalProgressValue = regionalProgress, ProgressAreas = scope.Order().ToArray(),
                NeedsSiegeReinforcement = goal == StrategicGoal.Capture && approach != StrategicApproach.Hold
                    && board.Areas[best.Target].Units.Length > 0 && board.Turn - lastProgress >= board.Policy.SiegeReinforceStallTurns };
            // Withdrawal is a separate alternative evaluated on the actual
            // post-withdrawal position, including enemy production opportunities.
            if (defending && board.Policy.RetreatPreference > 0 && TacticalWithdrawalPlanner.Preview(board, operation, token) is { } withdrawal)
            {
                var after = TacticalEnemyResponse.Evaluate(withdrawal.Board, scope, Math.Max(128, board.Policy.ResponsePlanningNodes), token);
                double value = TacticalPreferences.WithdrawalOperationValue(withdrawal.Concentration, response.Loss, after.Loss, after.ProductionSpent, board.Policy);
                if (response.Complete && after.Complete
                    && value - best.Value > Math.Max(1, Math.Abs(best.Value)) * board.Policy.PlanSwitchMargin)
                    operation = operation with
                    {
                        Approach = StrategicApproach.Withdraw,
                        Target = withdrawal.Hub,
                        Value = value,
                        Reason = "withdrawal beats holding after enemy capture/build/recruit response"
                    };
            }

            result.Add(operation);
            influenceAreas[operation.Region] = scope;
            foreach (int id in region.Members)
                assignments[id] = operation;
            int demandTarget = operation.Approach == StrategicApproach.Withdraw
                ? operation.Target
                : operation.Goal == StrategicGoal.Protect && operation.Approach == StrategicApproach.Hold
                ? operation.Anchor
                : region.Border
                .OrderBy(id => DistanceTo(id, operation.Target))
                .ThenBy(id => id).First();
            Demand[demandTarget] = Math.Max(
                Demand[demandTarget],
                board.Policy.OperationalDemandBase + Math.Min(board.Policy.OperationalDemandCap, operation.Threat)
                + operation.EnemyPower * board.Policy.PlanReinforcementShare
            );
        }

        LandingTargets = board.AdaptivePlanning ? (board.LandingRegion?.Clusters ?? [])
            .SelectMany(c => c.Faces).Distinct().Order().ToArray() : [];
        if (board.Campaign?.Landing is { } landing)
        {
            var islands = Geography.LandingIslands(board, landing.Target, token);
            var islandSet = islands.ToHashSet();
            LandingTargets = board.Areas
                .Where(a => a.Enabled && !a.Spectator && !a.Sea && islandSet.Contains(Geography.Islands[a.Id]) && a.Owner >= 0 && a.Alliance != board.Alliance
                && a.Neighbors.Any(id => board.Areas[id].Enabled && board.Areas[id].Sea))
                .Select(a => a.Id).Order()
                .ToArray();
            var coasts = board.Campaign.AssemblyCoasts()?.Keys.Order().ToArray() ?? [];
            if (result.Count < board.Policy.MaxOperations && coasts.Length > 0)
                result.Add(new(
                    landing.Origin,
                    landing.Origin,
                    landing.Target,
                    StrategicGoal.Capture,
                    StrategicApproach.Advance,
                    landing.StartedTurn,
                    board.Turn,
                    0,
                    0,
                    0,
                    TacticalPreferences.ProtectedAreaValue(board.Areas[landing.Target], board.Policy),
                    coasts,
                    [],
                    islands,
                    "maritime objective group; keep primary route and consider nearby island shores",
                    Maritime: true
                ));
        }

        Operations = result.ToArray();
        State = AiLongTermLifecycle.Publish(lifecycleState, Operations, regional: true, board.Turn);
        Signature = string.Join(
            ";",
            Operations
            .Select(o => string.Create(CultureInfo.InvariantCulture, $"{o.Region}/{o.Anchor}/{o.Target}/{o.Goal}/{o.Approach}/{o.OwnPower:R}/{o.EnemyPower:R}/{o.Threat:R}/{o.Value:R}/{o.LastProgressTurn}/{o.NeedsSiegeReinforcement}"))
        )
            + ":"
            + string.Join(",", LandingTargets);
    }

    private double DistanceTo(int from, int to) => Math.Pow(board.Areas[from].X - board.Areas[to].X, 2) + Math.Pow(board.Areas[from].Y - board.Areas[to].Y, 2);
    internal TacticalStrategicOperation ForArea(int area) => assignments.GetValueOrDefault(area);
    internal double RecruitBonus(int area, TacticalUnit unit)
    {
        var operation = ForArea(area);
        if (operation == null || unit == null)
            return 0;
        double value = TacticalUnitStrength.EvaluatePower(unit);
        if (operation.Goal == StrategicGoal.ExpandAdvantage)
            value = TacticalUnitStrength.MaximumMovement(unit) * 6 + Math.Min(30, value * .2);
        if (operation.Goal == StrategicGoal.Protect)
            value += TacticalUnitStrength.Evaluate(unit).Durability * board.Policy.OperationalDurabilityWeight;
        if (operation.Approach == StrategicApproach.Concentrate && unit.Definition.combat.movementRestoreAfterKill > 0)
            value *= board.Policy.OperationalHarvestMultiplier;
        return Math.Min(board.Policy.OperationalRecruitCap, value) * (operation.Goal == StrategicGoal.Protect ? board.Policy.DefensivePreference : board.Policy.OffensivePreference);
    }

    internal TacticalProposal Influence(TacticalProposal proposal)
    {
        var operation = ForArea(proposal.Source);
        // v4 maritime priorities/constraints remain in force. v5 replaces only
        // the old single land objective scoring with adaptive regional intent.
        if ((board.Campaign?.Landing != null || board.LandingRegion?.Clusters?.Any(c => c.Faces.Length > 0) == true)
            && (board.Areas[proposal.Source].Sea || proposal.Sequence?.Commands.Any(c => c.Embarkation) == true || proposal.Card?.Deployment != null))
            proposal = board.Campaign.Score(proposal);
        if (operation == null)
        {
            if (proposal.Action == AiAction.Attack && LandingTargets.Contains(proposal.Target))
                return proposal with
                {
                    Score = proposal.Score + TacticalPreferences.OperationalActionBonus(proposal.Score,
                        board.Policy.OperationalAttackBonus * board.Policy.OffensivePreference, board.Policy)
                };
            return proposal;
        }

        double bonus = 0;
        foreach (var command in proposal.Sequence?.Commands ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination, Card: proposal.Card)])
        {
            // Clearing a flank of this front serves the same long-term intent as
            // firing at the final objective. Keep the tactical exchange ranking
            // dominant; persistence names a destination, not today's victim.
            if (command.Action == AiAction.Attack
                && (command.Target == operation.Target
                    || influenceAreas[operation.Region].Contains(command.Target)))
                bonus = Math.Max(
                    bonus,
                    board.Policy.OperationalAttackBonus * (operation.Goal == StrategicGoal.Protect ? board.Policy.DefensivePreference : board.Policy.OffensivePreference)
                );
            if (command.Action == AiAction.Move && command.Destination >= 0 && operation.Approach != StrategicApproach.Withdraw
                && (board.Areas[command.Destination].Neighbors.Contains(operation.Target)
                    || operation.Goal == StrategicGoal.ExpandAdvantage && command.Destination == operation.Target))
                bonus = Math.Max(bonus, board.Policy.OperationalApproachBonus);
        }

        return proposal with
        {
            Score = proposal.Score + TacticalPreferences.OperationalActionBonus(proposal.Score, bonus, board.Policy)
        };
    }
}
