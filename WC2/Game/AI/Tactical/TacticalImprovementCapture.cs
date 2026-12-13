namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Resolve supported beneficial unit effects on private unit copies.
    /// Never run country bookkeeping, sound, dialogue or combat random calls.</summary>
    internal TacticalImprovement PreviewImprovement(CardDef card, CArea source, TacticalArea before, int selected)
    {
        var cacheKey = (card, source.id, selected, country.GetCommanderLevel());
        if (context.ImprovementPreviews.TryGetValue(cacheKey, out var saved)
            && ReferenceEquals(saved.Source, before)) return saved.Result;
        if (card.effects.Count == 0 || card.effects.Any(e => e is not UnitBuffEffectDef
            && e is not ArmyLevelEffectDef && e is not ArmyHealthEffectDef { Amount: > 0 })) return null;
        var area = new CArea { id = source.id, country = country, info = source.info.Clone(),
            installationType = source.installationType, armyCount = source.armyCount,
            army = new CArmy[source.army.Length] };
        for (int i = 0; i < source.armyCount; i++)
        {
            var u = source.GetArmy(i);
            area.army[i] = new CArmy { basicAbilities = u.basicAbilities, country = u.country,
                hp = u.hp, maxHp = u.maxHp, movement = u.movement, cards = u.cards, level = u.level,
                exp = u.exp, morale = u.morale, moraleUpTurn = u.moraleUpTurn, active = u.active,
                direction = u.direction };
        }
        var effectContext = new CardEffectContext { sourceCountry = country, targetArea = area,
            targetAreaId = area.id, targetArmyIndex = selected, card = card };
        foreach (var effect in card.effects)
        {
            switch (effect)
            {
                case UnitBuffEffectDef buff:
                    foreach (int i in BuffArmyTargetResolver.GetArmyIndices(area, selected, buff.target))
                        UnitBuffEffectHandler.ApplyToArmy(area.GetArmy(i), buff, country);
                    break;
                case ArmyLevelEffectDef level:
                    if (!new ArmyLevelEffectHandler().Apply(effectContext, level).Success) return null;
                    break;
                case ArmyHealthEffectDef health:
                    if (!new ArmyHealthEffectHandler().Apply(effectContext, health).Success) return null;
                    break;
            }
        }
        var calculator = new CFight();
        var changes = new List<TacticalUnit>();
        for (int i = 0; i < area.armyCount; i++)
        {
            var u = area.GetArmy(i);
            var old = before.Units[i];
            var (attack, defence) = calculator.GetArmyExtraAttackDefence(area, u);
            defence -= area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL ? 1 : 0;
            double Weight(int level, int cards) => 1 + level * .2 + ((cards & (1 << (int)COMMANDER)) != 0 ? .8 : 0);
            var after = old with { Hp = u.hp, MaxHp = u.maxHp, Level = u.level, Cards = u.cards,
                AttackBonus = attack, Defence = defence, Recovery = IntrinsicRecovery(u),
                Value = old.Value / Weight(old.Level, old.Cards) * Weight(u.level, u.cards) };
            if (after != old) changes.Add(after);
        }
        TacticalImprovement result = changes.Count == 0 ? null : new(changes);
        context.ImprovementPreviews[cacheKey] = (before, result);
        return result;
    }

    private static int IntrinsicRecovery(CArmy unit) => Math.Max(GetArmyAbility(unit.level).turnRecovery,
        unit.HasCard(COMMANDER) ? GetCommanderAbility(unit.country.GetCommanderLevel()).armyAbility.turnRecovery : 0);
}
