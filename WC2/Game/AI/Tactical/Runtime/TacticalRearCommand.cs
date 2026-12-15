namespace WC2.AI;

/// <summary>Main-thread bridge to the unchanged legacy movement evaluator.
/// Cached by action revision, never serialized as a stale unit assignment.</summary>
internal sealed class TacticalRearCommand
{
    private long revision = -1;
    private int turn = -1;
    private CCountry owner;
    private AiPolicy policy;
    private HashSet<int> areas = [];

    internal ActionNode Select(CGameManager manager, CScene scene, CCountry country)
    {
        if (!country.Ai.AdaptivePlanning || country.Ai.Policy.RearCommandMode == 0) return null;
        if (owner != country || revision != manager.ActionRevision || turn != manager.currentTurnNumMinusOne || policy != country.Ai.Policy)
        {
            owner = country; revision = manager.ActionRevision; turn = manager.currentTurnNumMinusOne; policy = country.Ai.Policy;
            var ids = manager.allCountry.Select((c, id) => (c, id)).ToDictionary(p => p.c, p => p.id);
            var counts = new int[manager.allCountry.Count];
            var map = new RearArea[scene.areaCount];
            foreach (var area in scene.areaList)
            {
                int id = area.country == null ? -1 : ids[area.country];
                if (id >= 0 && area.info.enable)
                    counts[id] += Enumerable.Range(0, area.armyCount).Count(slot => area.GetArmy(slot).hp > 0);
                map[area.id] = new(area.id, id, area.country?.alliance ?? -1, area.info.enable,
                    area.country?.IsSpectator == true, Enumerable.Range(0, scene.GetNumAdjacentAreas(area.id))
                        .Select(n => scene.GetAdjacentAreaID(area.id, n)).ToArray());
            }
            var finances = manager.allCountry.Select((c, id) => new RearCountry(id, c.alliance,
                Math.Max(0d, c.money) + Math.Max(0d, c.industry) * policy.RearIndustryWeight
                    + Math.Max(0d, c.GetTaxes()) + Math.Max(0d, c.GetIndustrys()) * policy.RearIndustryWeight,
                counts[id], c.IsSpectator || c.defeated)).ToArray();
            areas = TacticalRearDelegation.Assess(ids[country], country.alliance, policy, finances, map);
        }
        var ready = areas.Where(id => !UnitMovementRange.IsBusy(scene.GetArea(id)) && scene.GetArea(id).IsActive()
            && scene.GetArea(id).armyCount > 0).ToHashSet();
        if (ready.Count == 0) return null;
        if (policy.RearCommandMode == 1) return CActionAI.Instance().SelectRearUnitAction(country, ready);
        foreach (int id in ready.Order())
        {
            var area = scene.GetArea(id);
            for (int slot = 0; slot < area.armyCount; slot++)
                if (area.GetArmy(slot).active)
                    return new() { actionType = ActionNode.MOVE_NODE, startAreaId = id, targetAreaId = id, armyIndex = slot };
        }
        return null;
    }

    internal void Reset() { revision = -1; owner = null; areas = []; }
}
