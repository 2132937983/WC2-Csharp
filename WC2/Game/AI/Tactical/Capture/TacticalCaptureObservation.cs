namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Read every live field, but allocate an immutable unit record only
    /// when something changed. No CArmy reference reaches the worker snapshot.</summary>
    private TacticalUnit ObserveUnit(CArea area, CArmy unit, int slot, TacticalUnit previous,
        Dictionary<int, double> prices, CFight calculator)
    {
        var (attack, defence) = calculator.GetArmyExtraAttackDefence(area, unit);
        defence -= area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL ? 1 : 0;
        double value = prices.GetValueOrDefault(unit.basicAbilities.id,
            unit.basicAbilities.hp + 10d * unit.basicAbilities.maxAttack);
        value = Math.Max(10, value * (1 + unit.level * .2 + (unit.HasCard(COMMANDER) ? .8 : 0)));
        long key = context.Key(unit);
        var definition = Definition(unit.basicAbilities);
        var payload = Definition(CObjectDef.Instance().GetArmyDef(unit.basicAbilities.combat.attack.payloadArmyId));
        int recovery = IntrinsicRecovery(unit);
        float radius = area.country?.AirstrikeRadius() ?? 0;
        int airBonus = (area.country?.GetWarMedalLevel(AIR_FORCE_MEDAL) ?? 0) > 0 ? 1 : 0;
        if (previous != null && previous.Key == key && previous.Slot == slot
            && ReferenceEquals(previous.Definition, definition) && ReferenceEquals(previous.Payload, payload)
            && previous.Hp == unit.hp && previous.MaxHp == unit.maxHp && previous.Movement == unit.movement
            && previous.Active == unit.active && previous.Cards == unit.cards && previous.Level == unit.level
            && previous.AttackBonus == attack && previous.Defence == defence && previous.Recovery == recovery
            && previous.Value == value && previous.AirRadius == radius && previous.AirBonus == airBonus
            && previous.Morale == unit.morale && previous.MoraleTurns == unit.moraleUpTurn) return previous;
        return new(key, slot, definition, unit.hp, unit.maxHp, unit.movement, unit.active,
            unit.cards, unit.level, attack, defence, recovery, value, radius, airBonus,
            payload, unit.morale, unit.moraleUpTurn);
    }

    /// <summary>Unchanged areas reuse both their record and unit array; a changed
    /// stack still retains the immutable records for its unaffected units.</summary>
    private static TacticalArea ObserveArea(CArea area, int owner, TacticalUnit[] units, int[] neighbors,
        TacticalArea previous)
    {
        int city = area.GetCityLevel(), industry = area.GetIndustryLevel();
        int recovery = (area.info.areaType switch
        {
            CAPITAL => 9, LARGE_CITY => 7, NORMAL_CITY => 5, PORT => 6, _ => 3
        }) + 3 * Math.Max(Math.Max(city, industry), area.info.constructionType == AIRPORT ? 1 : 0);
        int alliance = area.country?.alliance ?? -1;
        bool spectator = area.country?.IsSpectator == true;
        bool busy = UnitMovementRange.IsBusy(area);
        int value = CActionAssist.Instance().calcAreaValue(area);
        if (previous != null && ReferenceEquals(previous.Units, units) && ReferenceEquals(previous.Neighbors, neighbors)
            && previous.Id == area.id && previous.Owner == owner && previous.Alliance == alliance
            && previous.Enabled == area.info.enable && previous.Sea == area.info.sea && previous.Busy == busy
            && previous.X == area.info.armyPos[0] && previous.Y == area.info.armyPos[1]
            && previous.Type == area.info.areaType && previous.Installation == area.installationType
            && previous.Recovery == recovery && previous.City == city && previous.Industry == industry
            && previous.Spectator == spectator && previous.StrategicValue == value) return previous;
        return new(area.id, owner, alliance, area.info.enable, area.info.sea, busy,
            area.info.armyPos[0], area.info.armyPos[1], area.info.areaType, area.installationType,
            recovery, city, industry, neighbors, units, spectator, value);
    }
}
