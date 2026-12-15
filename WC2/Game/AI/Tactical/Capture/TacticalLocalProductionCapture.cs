namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Cheap necessary prefilter only. Actual threat/reach and complete
    /// purchase affordability are checked on the worker. Never preview every
    /// factory on the map just because one border stack is in trouble.</summary>
    private IEnumerable<int> LocalProductionCandidates(int owner)
    {
        if (country.money <= 0 && country.industry <= 0) yield break;
        var selected = new HashSet<int>();
        foreach (var source in areas.Where(a => a.Owner == owner && a.Enabled && !a.Sea && !a.Busy
            && a.Units.Any(u => u.Active && u.Movement > 0)))
        {
            var local = new HashSet<int> { source.Id };
            var frontier = new HashSet<int>(local);
            for (int ring = 0; ring < country.Ai.Policy.OccupationThreatRadius; ring++)
            {
                frontier = frontier.SelectMany(id => areas[id].Neighbors)
                    .Where(id => areas[id].Enabled && !areas[id].Spectator && !local.Contains(id)).ToHashSet();
                local.UnionWith(frontier);
                yield return -1;
            }
            double enemy = local.Select(id => areas[id]).Where(a => a.Owner >= 0 && a.Alliance != country.alliance)
                .Sum(a => a.Units.Sum(TacticalUnitStrength.EvaluatePower));
            if (enemy <= source.Units.Sum(TacticalUnitStrength.EvaluatePower) * country.Ai.Policy.BreakoutWeaknessRatio) continue;
            selected.UnionWith(local.Where(id => areas[id].Owner == owner && !areas[id].Sea));
        }
        foreach (var operation in country.AiCampaign.StrategicOperations.Where(o => o.NeedsSiegeReinforcement))
        {
            if (operation.Target < 0 || operation.Target >= areas.Length) continue;
            var local = new HashSet<int> { operation.Target };
            for (int ring = 0; ring < 2; ring++)
                local.UnionWith(local.SelectMany(id => areas[id].Neighbors).Where(id => areas[id].Enabled).ToArray());
            selected.UnionWith(local);
            yield return -1;
        }
        foreach (int id in selected.Where(id => id >= 0 && id < areas.Length && areas[id].Owner == owner
            && areas[id].Enabled && !areas[id].Sea && !areas[id].Busy
            && areas[id].Units.Length < AREA_RENDER_ARMY_LIMIT).Order())
            yield return id;
    }
}
