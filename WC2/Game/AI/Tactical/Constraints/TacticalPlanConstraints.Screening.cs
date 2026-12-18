namespace WC2.AI;

internal static partial class TacticalPlanConstraints
{
    internal static IEnumerable<TacticalProposal> KeepScreenGroups(IEnumerable<TacticalProposal> proposals,
        TacticalSnapshot board, TacticalFireSupportPlanner support, double[] pressure)
    {
        var voyage = board.AdaptivePlanning ? new TacticalVoyagePreferences(board, CancellationToken.None) : null;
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
                if (board.AdaptivePlanning && !board.Areas[move.Destination].Sea)
                {
                    var landed = commands.Where(c => c.Action == AiAction.Move && c.Source == source.Id
                        && c.Destination >= 0 && !board.Areas[c.Destination].Sea).Select(c => c.UnitKey).ToHashSet();
                    var left = source.Units.Where(u => !landed.Contains(u.Key) && u.Hp > 0).ToArray();
                    if (left.Any(u => TacticalCoverGuard.NeedsScreen(u, board.Policy))
                        && !left.Any(u => !TacticalCoverGuard.NeedsScreen(u, board.Policy))
                        && source.Units.Any(u => landed.Contains(u.Key) && !TacticalCoverGuard.NeedsScreen(u, board.Policy)))
                    { split = true; break; }
                    continue;
                }
                if (support?.IsSupport(move.UnitKey) == true && !proposal.CoordinatedConvoy
                    && support.Allows(proposal)) continue;
                if (board.AdaptivePlanning)
                {
                    if (source.Units.FirstOrDefault(u => u.Key == move.UnitKey) is { } mover
                        && (!mover.Active || mover.Movement <= 0))
                    { split = true; break; }
                    // Capacity-limited waves are legal. Only protect passengers
                    // actually left behind; never demand the whole stack move.
                    var departures = commands.Where(c => c.Action == AiAction.Move && c.Source == source.Id)
                        .Select(c => c.UnitKey).ToHashSet();
                    var remaining = source.Units.Where(u => u.Hp > 0 && !departures.Contains(u.Key)).ToArray();
                    if (remaining.Any(u => u.Definition.IsNavy() && !TacticalAmphibiousRoles.PreferStandoff(u))) continue;
                    if (source.Units.Any(u => departures.Contains(u.Key) && u.Definition.IsNavy())
                        && remaining.Any(u => !u.Definition.IsNavy()
                            && voyage?.CanMove(u, source.Id, source.Id, escorted: false) == false))
                    { split = true; break; }
                    continue;
                }
                var screen = source.Units.Where(u => u.Definition.IsNavy() && !TacticalAmphibiousRoles.PreferStandoff(u))
                    .OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).FirstOrDefault()
                    ?? source.Units.OrderByDescending(u => TacticalUnitStrength.Evaluate(u).Durability).First();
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
                // A passenger can use a safe corridor while its existing screen
                // stays with the rest. The screen itself is never released here.
                if (move.UnitKey != screen.Key && board.Areas[move.Destination].Sea)
                {
                    var mover = passengers.FirstOrDefault(u => u.Key == move.UnitKey);
                    if (mover != null && voyage?.CanMove(mover, source.Id, move.Destination, escorted: false) == true) continue;
                }
                if (passengers.Append(screen).Any(u => !u.Active || u.Movement <= 0 || !commands.Any(c =>
                    c.Action == AiAction.Move && c.UnitKey == u.Key && c.Destination == move.Destination)))
                { split = true; break; }
            }
            if (!split) yield return proposal;
        }
    }
}
