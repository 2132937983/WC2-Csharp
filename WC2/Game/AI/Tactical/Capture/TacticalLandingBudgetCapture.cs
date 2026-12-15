namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Price the cheapest legal foothold building + land recruit on a
    /// detached captured area. Unlocked cards may be unaffordable today: this
    /// estimate tells the operation how much real money it still needs to save.</summary>
    private TacticalLandingCost PreviewLandingCost(CArea original, CardDef[] available)
    {
        var unlocked = available.Where(country.IsCardUnlock).ToArray();
        var builds = unlocked.Where(c => c.effects.Count == 1 && c.effects[0] is AreaStructureEffectDef
            { slot: AreaStructureSlot.CONSTRUCTION }).Prepend(null);
        TacticalLandingCost best = null;
        foreach (var build in builds)
        {
            var area = new CArea { id = original.id, country = country, info = original.info.Clone(),
                installationType = original.installationType, army = new CArmy[original.army.Length], armyCount = 0 };
            var context = new CardEffectContext { sourceCountry = country, targetArea = area, targetAreaId = area.id,
                targetArmyIndex = -1, card = build };
            if (build != null && (!CardEffectExecutor.CanApply(context, out _)
                || !new AreaStructureEffectHandler().Apply(context, build.effects[0]).Success)) continue;
            foreach (var draft in unlocked.Where(c => c.effects.Count == 1 && c.effects[0] is DraftArmyEffectDef))
            {
                var effect = (DraftArmyEffectDef)draft.effects[0];
                var definition = CObjectDef.Instance().GetArmyDef(effect.armyTypeId);
                if (definition == null || definition.IsNavy()) continue;
                context.card = draft;
                if (!CardEffectExecutor.CanApply(context, out _)) continue;
                int money = country.GetCardPrice(draft) + (build == null ? 0 : country.GetCardPrice(build));
                int industry = country.GetCardIndustry(draft) + (build == null ? 0 : country.GetCardIndustry(build));
                if (best == null || money + industry * 2d < best.Money + best.Industry * 2d)
                    best = new(area.id, build == null ? -1 : (int)build.id, (int)draft.id, money, industry);
            }
        }
        return best;
    }
}
