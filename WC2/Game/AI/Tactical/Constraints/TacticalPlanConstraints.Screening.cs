namespace WC2.AI;

internal static partial class TacticalPlanConstraints
{
    internal static IEnumerable<TacticalProposal> KeepScreenGroups(IEnumerable<TacticalProposal> proposals,
        TacticalSnapshot board, TacticalFireSupportPlanner support, double[] pressure)
    {
        foreach (var proposal in proposals)
        {
            if (!board.PostAttackPlanning) { yield return proposal; continue; }
            var commands = proposal.Sequence?.Commands
                ?? [new TacticalCommand(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination)];
            bool split = false;
            foreach (var move in commands.Where(c => c.Action == AiAction.Move && c.Destination >= 0))
            {
                var source = board.Areas[move.Source];
                if (!source.Sea || source.Owner != board.Country || source.Units.Length < 2) continue;
                if (support?.IsSupport(move.UnitKey) == true && !proposal.CoordinatedConvoy
                    && support.Allows(proposal)) continue;
                var screen = source.Units.OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).First();
                if (support?.IsSupport(screen.Key) == true && TacticalAmphibiousRoles.PreferStandoff(screen)) continue;
                var passengers = source.Units.Where(u => !u.Definition.IsNavy() && u.Key != screen.Key
                    && support?.MayStay(u.Key, source.Id) != true
                    && !(board.PersistentPlanning && pressure != null
                        && TacticalEscortPriority.CanOperateUnescorted(u, screen, pressure[source.Id]))).ToArray();
                if (passengers.Length == 0 || TacticalUnitStrength.Evaluate(screen).Durability
                    < passengers.Max(u => TacticalUnitStrength.Evaluate(u).Durability) * 1.25) continue;
                bool needsGroup = move.UnitKey == screen.Key || board.Areas[move.Destination].Sea
                    && passengers.Any(u => u.Key == move.UnitKey);
                if (!needsGroup) continue;
                if (passengers.Append(screen).Any(u => !u.Active || u.Movement <= 0 || !commands.Any(c =>
                    c.Action == AiAction.Move && c.UnitKey == u.Key && c.Destination == move.Destination)))
                { split = true; break; }
            }
            if (!split) yield return proposal;
        }
    }
}
