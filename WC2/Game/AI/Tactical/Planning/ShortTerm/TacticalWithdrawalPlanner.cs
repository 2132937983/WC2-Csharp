namespace WC2.AI;

internal sealed record TacticalWithdrawalPreview(TacticalSnapshot Board, double Concentration, int Hub, TacticalSequence Sequence);
/// <summary>Withdrawal is a legal concentration proposal, not a safety verdict.
/// The caller must evaluate the enemy's capture/build/recruit continuation on
/// this exact projected position before accepting it.</summary>
internal static class TacticalWithdrawalPlanner
{
    internal static TacticalWithdrawalPreview Preview(TacticalSnapshot board, TacticalStrategicOperation operation, CancellationToken token)
    {
        var rules = new TacticalRules(board, token, board.Policy.ResponsePlanningNodes);
        var candidates = operation.Members
            .Select(id => board.Areas[id])
            .Where(a => a.Enabled && !a.Sea && !a.Busy && a.Owner == board.Country)
            .OrderBy(a => a.Neighbors.Count(n => rules.Hostile(board.Areas[n]))).ThenByDescending(a => a.StrategicValue)
            .ThenBy(a => a.Id)
            .ToArray();
        TacticalWithdrawalPreview best = null;
        foreach (var hub in candidates.Take(board.Policy.ResponseCandidates))
        {
            var projected = board with
            {
                Areas = (TacticalArea[])board.Areas.Clone()
            };
            var commands = new List<TacticalCommand>();
            double concentration = 0;
            foreach (int id in operation.Members.Where(id => id != hub.Id))
            {
                var source = projected.Areas[id];
                // Keep a token guard. Never move an inactive unit, silently
                // grant AP, overfill a stack or cross a blocked route.
                var moving = source.Units.OrderByDescending(TacticalUnitStrength.EvaluatePower).Take(Math.Max(0, source.Units.Length - board.Policy.OperationalMinimumGuard))
                    .ToArray();
                foreach (var unit in moving.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()))
                {
                    var query = rules.Project(projected);
                    if (!query.Reachable(projected.Areas[id], unit).TryGetValue(hub.Id, out var route))
                        continue;
                    var current = projected.Areas[id];
                    projected.Areas[id] = current with
                    {
                        Units = TacticalBattleProjection.Slots(current.Units.Where(u => u.Key != unit.Key))
                    };
                    projected.Areas[hub.Id] = projected.Areas[hub.Id] with
                    {
                        Units = TacticalBattleProjection.Slots(projected.Areas[hub.Id].Units.Append(unit with { Movement = route.Remaining }))
                    };
                    commands.Add(new(AiAction.Move, id, hub.Id, unit.Key, hub.Id));
                    concentration += TacticalUnitStrength.EvaluatePower(unit);
                }
            }

            if (commands.Count > 0 && !rules.Exhausted && (best == null || concentration > best.Concentration))
                best = new(projected, concentration, hub.Id, new(commands));
            if (rules.Exhausted)
                break;
        }

        return best;
    }

    internal static IEnumerable<TacticalProposal> Plan(TacticalSnapshot board, CancellationToken token)
    {
        foreach (var operation in board.Operational?.Operations ?? [])
        {
            if (operation.Approach != StrategicApproach.Withdraw)
                continue;
            var preview = Preview(board, operation, token);
            if (preview == null || preview.Hub != operation.Target)
                continue;
            var first = preview.Sequence.Commands[0];
            yield return new(
                AiAction.Move,
                first.Source,
                first.Target,
                0,
                first.UnitKey,
                operation.Value,
                "planned withdrawal after enemy response evaluation",
                Destination: first.Destination,
                Sequence: preview.Sequence
            );
        }
    }
}
