namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Real draft/upgrade conditions on private copies, including the
    /// exact unit that would vacate a full factory. No live units are removed.</summary>
    private IEnumerable<TacticalHarvestPreparation> CaptureHarvestPreparations(CardDef[] available)
    {
        bool Harvester(CardDef c) => c.effects.Count == 1 && c.effects[0] is DraftArmyEffectDef draft
            && CObjectDef.Instance().GetArmyDef(draft.armyTypeId)?.combat.movementRestoreAfterKill > 0;
        if (!available.Any(c => country.CanBuyCard(c) && Harvester(c))) yield break;
        string catalog = country.money + ":" + country.industry + ":" + country.GetCommanderLevel() + ":"
            + string.Join(";", available.Select(c => $"{(int)c.id}:{country.GetCardPrice(c)}:{country.GetCardIndustry(c)}"
                + $":{country.CanBuyCard(c)}:{CardConditionEvaluator.CanMeetSourceConditions(country, c)}"));
        int owner = manager.allCountry.IndexOf(country);
        var distance = Enumerable.Repeat(int.MaxValue, areas.Length).ToArray();
        var incoming = areas.Select(_ => new List<int>()).ToArray();
        foreach (var area in areas)
            foreach (int next in area.Neighbors) incoming[next].Add(area.Id);
        var queue = new Queue<int>();
        foreach (var enemy in areas.Where(a => a.Enabled && !a.Spectator && a.Owner >= 0
            && a.Alliance != country.alliance && a.Units.Length > 0))
        { distance[enemy.Id] = 0; queue.Enqueue(enemy.Id); }
        while (queue.TryDequeue(out int id))
        {
            if (distance[id] >= country.Ai.Policy.RecruitHarvestRadius) continue;
            foreach (int next in incoming[id])
                if (areas[next].Enabled && !areas[next].Spectator && distance[next] > distance[id] + 1)
                { distance[next] = distance[id] + 1; queue.Enqueue(next); }
            yield return null;
        }
        foreach (var site in areas.Where(a => a.Enabled && !a.Busy && !a.Sea && !a.Spectator && a.Owner == owner
            && distance[a.Id] <= country.Ai.Policy.RecruitHarvestRadius)
            .OrderBy(a => distance[a.Id]).ThenByDescending(a => Math.Max(a.City, a.Industry))
            .ThenBy(a => a.Id).Take(country.Ai.Policy.CardTargetsPerCategory))
        {
            var movers = site.Units.Length >= AREA_TROOP_LIMIT
                ? site.Units.Where(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()).Select(u => u.Key).ToArray() : [-1];
            foreach (long mover in movers)
            {
                if (context.HarvestPreparationPreviews.TryGetValue((site.Id, mover), out var cached)
                    && ReferenceEquals(cached.Source, site) && cached.Catalog == catalog)
                {
                    yield return cached.Preparation;
                    continue;
                }
                var projected = Claim(scene.GetArea(site.Id));
                if (mover >= 0)
                {
                    var remaining = site.Units.Where(u => u.Key != mover).Select(u => Bindings[u.Key]).ToArray();
                    projected.army = new CArmy[projected.army.Length];
                    Array.Copy(remaining, projected.army, remaining.Length);
                    projected.armyCount = remaining.Length;
                }
                var options = new List<TacticalFootholdOption>();
                foreach (var option in PreviewSiteCapability(site.Id, site.Id, projected, available,
                    allowAir: false, sliced: country.Ai.AdaptivePlanning))
                {
                    if (option == null) { yield return null; continue; }
                    var harvesters = option.Recruits.Choices.Where(c => c.Recruit != null
                        && c.Recruit.Definition.combat.movementRestoreAfterKill > 0).ToArray();
                    if (harvesters.Length > 0) options.Add(option with { Recruits = new(harvesters) });
                    yield return null;
                }
                var result = options.Count > 0 ? new TacticalHarvestPreparation(site.Id, mover, new(options)) : null;
                context.HarvestPreparationPreviews[(site.Id, mover)] = (site, catalog, result);
                yield return result;
            }
        }
    }
}
