namespace WC2.AI;

/// <summary>Scheduling sectors do not bound a joint land/naval engagement.
/// Find the sector's actual targets, then include own ready fire on those same
/// targets. Allies influence estimates but never become controllable shooters.</summary>
internal static class TacticalJointFireSupport
{
    internal static void Expand(TacticalSnapshot board, HashSet<int> local, int[] members,
        int workLimit, CancellationToken token, TacticalReadSet reads)
    {
        if (!board.PostAttackPlanning) return;
        var rules = new TacticalRules(board, token, Math.Max(128, workLimit / 4), reads: reads);
        var targets = local.Where(id => rules.Hostile(rules.ReadArea(id))
            && rules.ReadArea(id).Units.Length > 0).ToHashSet();
        reads?.JointTargets.UnionWith(targets);
        foreach (int id in members)
        foreach (var unit in rules.ReadArea(id).Units.Where(u => u.Active && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement)))
        {
            foreach (int target in rules.Targets(id, unit))
                if (rules.Hostile(rules.ReadArea(target)) && rules.ReadArea(target).Units.Length > 0)
                { targets.Add(target); reads?.JointTargets.Add(target); }
            if (rules.Exhausted) return;
        }
        if (targets.Count == 0) return;
        reads?.JointTargets.UnionWith(targets);
        foreach (var area in board.Areas.Where(a => a.Enabled && !a.Busy && a.Owner == board.Country && !local.Contains(a.Id)))
        {
            foreach (var unit in area.Units.Where(u => u.Active && ActionMovementRules.CanAttack(u.Definition.combat.attack, u.Movement)
                && (!TacticalTransportPlanner.PassengerAtSea(area, u)
                    || board.PersistentPlanning && TacticalTransportPlanner.CanFightLanding(rules, area, u))))
            {
                bool hits = rules.Targets(area.Id, unit).Any(targets.Contains);
                if (rules.Exhausted) return;
                if (!hits) continue;
                rules.ReadArea(area.Id);
                local.Add(area.Id);
                break;
            }
        }
    }
}
