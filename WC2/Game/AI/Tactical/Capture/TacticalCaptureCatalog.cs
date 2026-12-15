namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    // These caches belong to one revision-bound capture, never to a turn or a
    // live purchase batch. Projected buildings change targets, not the country's
    // treasury, unlocks, cooldowns or draft bonuses. Target rules still run for
    // every projected state, including conditions we do not understand.
    private readonly Dictionary<(CCountry Country, CardDef Card), bool> buyable = new();
    private readonly Dictionary<(CCountry Country, CardDef[] Cards), (CardDef Card, ArmyDef Army)[]> draftCatalogs = new();
    private readonly Dictionary<(CCountry Country, CardDef[] Cards), CardDef[]> buildCatalogs = new();
    private readonly Dictionary<(CCountry Country, CardDef Card, ArmyDef Army, bool Bonuses,
        CCountry AreaCountry, AREA_TYPE Type, INSTALLATION_TYPE Installation), TacticalUnit> draftTemplates = new();
    private readonly CFight previewCalculator = new();
    internal int DraftTemplateBuilds { get; private set; }
    internal int DraftTemplateHits { get; private set; }

    private bool CanPreviewBuy(CCountry source, CardDef card)
    {
        var key = (source, card);
        if (!buyable.TryGetValue(key, out bool result)) buyable.Add(key, result = source.CanBuyCard(card));
        return result;
    }

    private (CardDef Card, ArmyDef Army)[] DraftCatalog(CCountry source, CardDef[] available)
    {
        var key = (source, available);
        if (!draftCatalogs.TryGetValue(key, out var result))
        {
            result = available.Where(c => c.effects.Count == 1 && c.effects[0] is DraftArmyEffectDef && CanPreviewBuy(source, c))
                .Select(c => (Card: c, Army: CObjectDef.Instance().GetArmyDef(((DraftArmyEffectDef)c.effects[0]).armyTypeId)))
                .Where(p => p.Army != null).ToArray();
            draftCatalogs.Add(key, result);
        }
        return result;
    }

    private CardDef[] BuildCatalog(CCountry source, CardDef[] available)
    {
        var key = (source, available);
        if (!buildCatalogs.TryGetValue(key, out var result))
        {
            result = available.Where(c => CanPreviewBuy(source, c) && c.effects.Count == 1
                && c.effects[0] is AreaStructureEffectDef { slot: AreaStructureSlot.CONSTRUCTION,
                    operation: not CardEffectOperation.CLEAR }).OrderBy(c => (int)c.id).ToArray();
            buildCatalogs.Add(key, result);
        }
        return result;
    }
}
