namespace WC2.AI;

internal readonly record struct TacticalProjectedHit(TacticalSnapshot Board, TacticalUnit Actor, bool Killed, bool Died, bool Occupied);
/// <summary>One shared expected-state transition for friendly battle search and
/// enemy-response analysis. Uses the real AP settlement; no live state or RNG.</summary>
internal static class TacticalBattleProjection
{
    internal static TacticalProjectedHit Hit(
        TacticalSnapshot board,
        int sourceId,
        int originId,
        int targetId,
        TacticalUnit actor,
        CombatForecast forecast,
        int remaining,
        bool copyAreas = true
    )
    {
        // Only a simulation that exclusively owns this array may opt out of
        // copying. Combat beam branches retain the default copy-on-write path.
        var areas = copyAreas ? (TacticalArea[])board.Areas.Clone() : board.Areas;
        var source = areas[sourceId];
        var origin = areas[originId];
        var target = areas[targetId];
        if (board.AdaptivePlanning && originId != sourceId && origin.Owner != board.Country)
        {
            areas[originId] = origin with { Owner = board.Country, Alliance = board.Alliance };
            TacticalDefeatRules.Settle(board, areas, origin.Owner, board.Country);
            target = areas[targetId];
            if (target.Owner == board.Country || target.Units.Length == 0)
            {
                var arrived = actor with { Movement = remaining };
                areas[sourceId] = areas[sourceId] with { Units = Slots(areas[sourceId].Units.Where(u => u.Key != actor.Key)) };
                areas[originId] = areas[originId] with { Units = Slots(areas[originId].Units.Where(u => u.Key != actor.Key).Prepend(arrived)) };
                return new(board with { Areas = areas }, arrived, false, false, false);
            }
        }
        var defender = target.Units[0];
        bool killed = forecast.KillChance >= .8;
        bool died = forecast.DeathChance >= .8;
        int hp = died ? 0 : Math.Max(1, actor.Hp - (int)Math.Round(forecast.Counter));
        int targetHp = killed ? 0 : Math.Max(1, defender.Hp - (int)Math.Round(forecast.Damage));
        bool occupy = killed && !died && target.Units.Length == 1 && actor.Definition.combat.attack.mode != COMBAT_ATTACK_AIRSTRIKE
            && (actor.Definition.combat.traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) == 0
            && origin.Sea == target.Sea;
        var combat = actor.Definition.combat;
        int movement = combat.attack.mode == COMBAT_ATTACK_AIRSTRIKE
            ? combat.attack.attackCost <= 0 ? 0 : Math.Max(0, remaining - combat.attack.attackCost)
            : ActionMovementRules.SettleNormalBattle(
                remaining,
                ActionMovementRules.ExhaustsNormalAttack(target.Installation, combat.traits),
                actor.Definition.movement,
                hp > 0 ? combat.movementRestoreAfterKill : 0,
                killed,
                0,
                occupy && combat.movementRestoreAfterKill > 0 ? 1 : 0
            ).Remaining;
        var survivor = actor with
        {
            Hp = hp,
            Movement = movement
        };
        areas[sourceId] = source with
        {
            Units = Slots(source.Units.Where(u => u.Key != actor.Key))
        };
        // v5 can combine capturing a vacant firing position and attacking from
        // it. The intermediate capture remains even if the attacker then dies
        // or advances again. Preserve v4's previous projection for comparison.
        if (board.AdaptivePlanning && originId != sourceId)
            areas[originId] = areas[originId] with { Owner = board.Country, Alliance = board.Alliance };
        if (hp > 0 && !occupy)
            areas[originId] = areas[originId] with
            {
                Units = Slots(areas[originId].Units.Prepend(survivor))
            };
        areas[targetId] = target with
        {
            Units = Slots(killed ? target.Units.Skip(1) : target.Units.Select((u, slot) => slot == 0 ? u with { Hp = targetHp } : u))
        };
        if (occupy)
            areas[targetId] = areas[targetId] with
            {
                Owner = board.Country,
                Alliance = board.Alliance,
                Units = Slots([survivor])
            };
        if (board.AdaptivePlanning)
        {
            if (originId != sourceId && origin.Owner != board.Country)
                TacticalDefeatRules.Settle(board, areas, origin.Owner, board.Country);
            if (occupy || target.Sea && killed && areas[targetId].Units.Length == 0)
                TacticalDefeatRules.Settle(board, areas, target.Owner, occupy ? board.Country : -1);
            if (died && source.Sea && areas[sourceId].Units.Length == 0)
                TacticalDefeatRules.Settle(board, areas, source.Owner, -1);
        }
        return new(board with { Areas = areas }, survivor, killed, died, occupy);
    }

    internal static TacticalUnit[] Slots(IEnumerable<TacticalUnit> units) => units.Select((u, slot) => u with { Slot = slot }).ToArray();
}
