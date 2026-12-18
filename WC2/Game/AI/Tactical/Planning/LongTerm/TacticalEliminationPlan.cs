namespace WC2.AI;

/// <summary>Country-level intent rebuilt from defeat rules each assessment.
/// Tactical methods decide how to clear its garrisons, not this objective.</summary>
internal sealed class TacticalEliminationPlan
{
    internal AiOperation[] Operations
    {
        get;
    }
    internal AiCampaignState State
    {
        get;
    }

    internal TacticalEliminationPlan(TacticalSnapshot board, CancellationToken token)
    {
        var state = board.CampaignState ?? new();
        var old = state.Operations.Where(o => o.Kind == AiOperationKind.Elimination).ToArray();
        var rules = new TacticalRules(board, token, board.Policy.EliminationPlanningNodes);
        var distance = Enumerable.Repeat(int.MaxValue, board.Areas.Length).ToArray();
        var queue = new Queue<int>();
        foreach (var area in board.Areas.Where(a => a.Enabled && !a.Spectator && a.Owner == board.Country))
        {
            distance[area.Id] = 0;
            queue.Enqueue(area.Id);
        }
        while (queue.TryDequeue(out int id))
        {
            if (!rules.TryWork())
                break;
            if (distance[id] >= board.Policy.EliminationRadius)
                continue;
            foreach (int next in board.Areas[id].Neighbors)
                if (board.Areas[next].Enabled && !board.Areas[next].Spectator && distance[next] > distance[id] + 1)
                {
                    distance[next] = distance[id] + 1;
                    queue.Enqueue(next);
                }
        }
        var candidates = new List<AiOperation>();
        foreach (var country in board.Countries.Where(c => c.Id != board.Country && c.Alliance != board.Alliance))
        {
            token.ThrowIfCancellationRequested();
            var prior = old.FirstOrDefault(o => o.Elimination.Country == country.Name);
            if (prior != null && board.Turn - prior.LastProgressTurn >= board.Policy.EliminationStallTurns)
            {
                state = AiLongTermLifecycle.Record(state, prior, AiPlanOutcome.Failed, board.Turn, "country elimination made no progress within the retention window");
                continue;
            }
            string key = new AiEliminationObjective(country.Name, country.Defeat, []).Key;
            if (state.Transitions.Any(t => t.Kind == AiLongTermKind.Elimination && t.PlanKey == key
                && t.Outcome == AiPlanOutcome.Failed && t.Turn == board.Turn))
                continue;
            int[] required = TacticalDefeatRules.Requirements(board, country.Id);
            if (required.Length == 0)
            {
                if (prior != null)
                    state = AiLongTermLifecycle.Record(state, prior, AiPlanOutcome.Completed, board.Turn, "country defeat requirements fulfilled");
                continue;
            }
            if (!TacticalDefeatRules.HasDirectLandBorder(board, country.Id)
                || !required.All(id => board.Areas[id].Enabled && !board.Areas[id].Spectator && distance[id] <= board.Policy.EliminationRadius))
            {
                if (prior != null && !rules.Exhausted)
                    state = AiLongTermLifecycle.Record(state, prior, AiPlanOutcome.Failed, board.Turn,
                    "direct land border or close critical-objective requirements no longer hold");
                continue;
            }
            int target = required.OrderBy(id => distance[id]).ThenBy(id => board.Areas[id].Units.Sum(u => u.Hp)).ThenBy(id => id).First();
            int origin = board.Areas.Where(a => a.Owner == board.Country && a.Enabled && !a.Spectator)
                .OrderBy(a => a.Id == prior?.Origin ? 0 : 1).ThenBy(a => a.Id).First().Id;
            int hp = (int)Math.Min(int.MaxValue, required.Sum(id => board.Areas[id].Units.Sum(u => (long)u.Hp)));
            bool progress = prior != null && (hp < prior.TargetHp || required.Length < prior.Elimination.CriticalAreas.Length);
            candidates.Add(new(AiOperationKind.Elimination, origin, target, prior?.StartedTurn ?? board.Turn,
                progress ? board.Turn : prior?.LastProgressTurn ?? board.Turn, required.Max(id => distance[id]), hp,
                Elimination: new(country.Name, country.Defeat, required.Order().ToArray())));
        }
        Operations = rules.Exhausted ? old : candidates.OrderBy(o => distance[o.Target]).ThenBy(o => o.BestDistance)
            .ThenBy(o => o.TargetHp).ThenBy(o => o.Elimination.Country, StringComparer.Ordinal)
            .Take(board.Policy.EliminationMaxPlans).ToArray();
        State = state;
    }

    internal static TacticalProposal Influence(TacticalSnapshot board, IEnumerable<AiOperation> plans, TacticalProposal proposal)
    {
        if (proposal.Score <= 0)
            return proposal;
        int rank = 0;
        double bonus = 0;
        foreach (var plan in plans)
        {
            bool useful = TacticalCoverGuard.Commands(proposal).Any(c =>
                (c.Action == AiAction.Attack || c.Card?.Strike != null || c.Action == AiAction.Move)
                && plan.Elimination.CriticalAreas.Contains(c.Action == AiAction.Move ? c.Destination : c.Target));
            if (useful)
                bonus = Math.Max(bonus, board.Policy.EliminationPreference / (1 + rank * .5));
            rank++;
        }
        return proposal with
        {
            Score = proposal.Score + bonus
        };
    }
}
