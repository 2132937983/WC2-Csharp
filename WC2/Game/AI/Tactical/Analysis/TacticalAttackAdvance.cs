namespace WC2.AI;

/// <summary>V3 evaluates the landing after its planned first shot. Suppression
/// reduces future threat but never cancels the already forecast counter packet.
/// Uses private immutable states; actual execution revalidates both commands.</summary>
internal static class TacticalAttackAdvance
{
    internal static OccupationRisk AfterShot(TacticalRules rules, TacticalArea source, TacticalArea origin,
        TacticalArea target, TacticalUnit actor, CombatForecast forecast)
    {
        var board = rules.Snapshot;
        if (board.AdaptivePlanning)
        {
            var hit = TacticalBattleProjection.Hit(board, source.Id, origin.Id, target.Id, actor, forecast, actor.Movement);
            var position = hit.Board.Areas.FirstOrDefault(a => a.Units.Any(u => u.Key == actor.Key));
            if (position == null) return new(0, 0, actor.Hp, false);
            return TacticalOccupation.Assess(rules.Project(hit.Board), position, position, hit.Actor);
        }
        if (forecast.Damage <= 0 || forecast.DeathChance >= .8) return new(0, 0, actor.Hp, false);
        var areas = (TacticalArea[])board.Areas.Clone();
        var survivor = actor with { Hp = Math.Max(1, actor.Hp - (int)Math.Ceiling(forecast.Counter)) };
        areas[source.Id] = source with { Units = source.Units.Where(u => u.Key != actor.Key).ToArray() };
        var destination = areas[origin.Id];
        areas[origin.Id] = destination with { Owner = board.Country, Alliance = board.Alliance,
            Units = destination.Units.Where(u => u.Key != actor.Key).Prepend(survivor).ToArray() };
        var defender = target.Units[0];
        var defenders = forecast.KillChance >= .8 ? target.Units.Skip(1).ToArray()
            : target.Units.Select((u, i) => i == 0
                ? u with { Hp = Math.Max(1, u.Hp - (int)Math.Floor(forecast.Damage)) } : u).ToArray();
        areas[target.Id] = target with { Units = defenders };
        // If the last defender falls, the normal rules may occupy the target.
        bool occupy = defenders.Length == 0 && forecast.KillChance >= .8
            && actor.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
            && (actor.Definition.combat.traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) == 0 && origin.Sea == target.Sea;
        int landing = origin.Id;
        if (occupy)
        {
            areas[origin.Id] = areas[origin.Id] with { Units = areas[origin.Id].Units.Where(u => u.Key != actor.Key).ToArray() };
            areas[target.Id] = areas[target.Id] with { Owner = board.Country, Alliance = board.Alliance, Units = [survivor] };
            landing = target.Id;
        }
        if (board.AdaptivePlanning && (occupy || target.Sea && defenders.Length == 0))
            TacticalDefeatRules.Settle(board, areas, target.Owner, occupy ? board.Country : -1);
        var projected = rules.Project(board with { Areas = areas });
        return TacticalOccupation.Assess(projected, areas[landing], areas[landing], survivor);
    }

    internal static double RiskCost(TacticalSnapshot board, TacticalUnit actor, CombatForecast forecast, OccupationRisk risk) =>
        TacticalPreferences.PostAttackRiskCost(board.Policy, actor, forecast, risk)
            + (board.AdaptivePlanning && risk.Complete && risk.Damage >= Math.Max(1,actor.Hp - forecast.Counter)
                ? (board.RecoveryReserve?.AtRiskValue(actor) ?? 0) * board.Policy.RecoveryPreservationWeight * .4 : 0);
}
