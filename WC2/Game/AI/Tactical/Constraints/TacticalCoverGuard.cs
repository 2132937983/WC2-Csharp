namespace WC2.AI;

/// <summary>Keep one existing effective screen beside a unit lacking
/// close counters. Check only the next action against the current board; later
/// departures are checked again after earlier actions settle.</summary>
internal static class TacticalCoverGuard
{
    internal static bool NeedsScreen(TacticalUnit u, AiPolicy policy) => u.Hp > 0
        && !TacticalEscortPriority.HasCloseCounter(u) && u.Hp < policy.ProtectionAbsoluteCoverHp;

    internal static bool Screen(TacticalUnit u, TacticalUnit fragile, AiPolicy policy = null) => u.Key != fragile.Key && u.Hp > 0
        && (TacticalEscortPriority.HasCloseCounter(u) || u.Hp >= (policy?.ProtectionAbsoluteCoverHp ?? 120));

    internal static bool Allows(TacticalSnapshot board, IReadOnlyList<TacticalCommand> commands, CancellationToken token)
    {
        if (!board.AdaptivePlanning || board.Policy.ProtectionValueWeight <= 0) return true;
        if (commands.Count == 0 || commands[0].Action is not (AiAction.Move or AiAction.Attack)) return true;
        var command = commands[0];
        var source = board.Areas[command.Source];
        if (source.Sea || source.Owner != board.Country || source.Units.Length < 2) return true;
        var actor = source.Units.FirstOrDefault(u => u.Key == command.UnitKey);
        if (actor == null) return true; // A future producer is validated when it actually exists.
        // The command must remove a real screen, and every surviving unit left
        // behind must need protection. This classification is stack-size agnostic.
        if (NeedsScreen(actor, board.Policy) || source.Units.Any(u => u.Key != actor.Key && u.Hp > 0
            && !NeedsScreen(u, board.Policy))) return true;
        int destination = command.Destination >= 0 ? command.Destination : command.Target;
        if (command.Action == AiAction.Move && destination == source.Id) return true;
        var rules = new TacticalRules(board, token, board.Policy.ProtectionPlanningNodes);
        foreach (var fragile in source.Units.Where(u => NeedsScreen(u, board.Policy)))
        {
            if (fragile.Key == actor.Key) continue;
            if (!Screen(actor, fragile, board.Policy)) continue;
            // Inspect this departure only. Other screens that leave later are
            // still physically here and must not be subtracted in advance.
            if (source.Units.Any(u => u.Key != actor.Key && Screen(u, fragile, board.Policy))) continue;
            bool attackDeparture = command.Action == AiAction.Attack;
            if (attackDeparture)
            {
                var target = board.Areas[command.Target];
                if (target.Sea || target.Units.Length != 1
                    || actor.Definition.combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE
                    || (actor.Definition.combat.traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) != 0
                    || rules.Forecast(source, target, actor, target.Units[0]).KillChance <= 0) continue;
            }
            // Preserve the existing paired screen/passenger movement. A promised
            // purchase or incoming replacement never counts before it arrives.
            if (!attackDeparture && commands.Skip(1).TakeWhile(c => c.Action is AiAction.Move or AiAction.Front)
                .Any(c => c.Action == AiAction.Move && c.UnitKey == fragile.Key && c.Source == source.Id
                    && (c.Destination >= 0 ? c.Destination : c.Target) == destination)) continue;
            var scope = rules.Distances(source.Id, 2).Select(p => p.Id).ToHashSet();
            foreach (int id in scope)
            {
                var enemy = board.Areas[id];
                if (!rules.Hostile(enemy) || enemy.Units.Length == 0
                    || attackDeparture && id == command.Target) continue;
                foreach (var attacker in enemy.Units)
                {
                    var ready = attacker with { Movement = TacticalUnitStrength.MaximumMovement(attacker), Active = true };
                    foreach (var (origin, route) in rules.Reachable(enemy, ready, within: scope))
                        if (ActionMovementRules.CanAttack(ready.Definition.combat.attack, route.Remaining)
                            && rules.CanTarget(origin, ready, source.Id)
                            && rules.Forecast(board.Areas[origin], source, ready, fragile).Damage > 0)
                            return false;
                }
            }
            if (rules.Exhausted) return false;
        }
        return true;
    }

    internal static IReadOnlyList<TacticalCommand> Commands(TacticalProposal proposal) => proposal.Sequence?.Commands
        ?? [new(proposal.Action, proposal.Source, proposal.Target, proposal.UnitKey, proposal.Destination, Card: proposal.Card)];
}
