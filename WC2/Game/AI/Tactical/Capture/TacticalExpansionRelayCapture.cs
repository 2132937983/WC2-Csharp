namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    private readonly Dictionary<int, TacticalFootholdOptions> expansionSites = new();

    /// <summary>Only the land corridor to vacant valuable enemy sites is priced.
    /// Native local building/draft conditions run on detached one-invader sites.
    /// Nonlocal/unknown and cooldown-limited cards are left to ordinary planning.</summary>
    private IEnumerable<int> CaptureExpansionSites(CardDef[] available)
    {
        if (!country.Ai.AdaptivePlanning || country.Ai.Policy.ExpansionRelayDepth == 0) yield break;
        int owner = manager.allCountry.IndexOf(country);
        bool Open(TacticalArea a) => a.Enabled && !a.Busy && !a.Sea && !a.Spectator
            && (a.Owner == owner || a.Units.Length == 0 && (a.Owner < 0
                || a.Alliance != country.alliance));
        bool Enemy(TacticalArea a) => a.Owner >= 0 && a.Alliance != country.alliance;
        var goals = areas.Where(a => Open(a) && Enemy(a) && a.StrategicValue >= country.Ai.Policy.GarrisonValueThreshold).ToArray();
        if (goals.Length == 0) yield break;
        bool Local(CardConditionDef condition) => condition is TargetAreaLevelConditionDef
            || condition is CardConditionGroupDef group && group.children.All(Local);
        var local = available.Where(c => c.round <= 0 && !c.commanderCooldown && c.id != COMMANDER_CARD
            && c.effects.Count == 1 && c.effects[0] is DraftArmyEffectDef or AreaStructureEffectDef
            && c.effects[0].conditions.All(Local)).ToArray();
        if (!local.Any(c => c.effects[0] is DraftArmyEffectDef && CanPreviewBuy(country, c))) yield break;
        var distance = Enumerable.Repeat(int.MaxValue, areas.Length).ToArray();
        var queue = new Queue<int>();
        foreach (var area in areas.Where(a => Open(a) && a.Owner == owner
            && a.Units.Any(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy())))
        { distance[area.Id] = 0; queue.Enqueue(area.Id); }
        while (queue.TryDequeue(out int id))
        {
            yield return 0;
            if (distance[id] >= country.Ai.Policy.ExpansionRelayRadius) continue;
            foreach (int next in areas[id].Neighbors)
                if (Open(areas[next]) && distance[next] > distance[id] + 1)
                { distance[next] = distance[id] + 1; queue.Enqueue(next); }
        }
        if (!goals.Any(a => distance[a.Id] <= country.Ai.Policy.ExpansionRelayRadius)) yield break;
        var shapes = new Dictionary<(AREA_TYPE, CONSTRUCTION_TYPE, int, INSTALLATION_TYPE), TacticalFootholdOptions>();
        var passenger = scene.areaList.Where(a => a.country == country)
            .SelectMany(a => Enumerable.Range(0, a.armyCount).Select(a.GetArmy)).FirstOrDefault(u => !u.IsNavy());
        if (passenger == null) yield break;
        foreach (var area in areas.Where(a => Open(a) && a.Owner != owner && distance[a.Id] <= country.Ai.Policy.ExpansionRelayRadius)
            .OrderBy(a => distance[a.Id]).ThenByDescending(a => a.StrategicValue).ThenBy(a => a.Id)
            .Take(country.Ai.Policy.CardTargetsPerCategory))
        {
            var original = scene.GetArea(area.Id);
            var shape = (original.info.areaType, original.info.constructionType, original.info.constructionLevel, original.installationType);
            if (!shapes.TryGetValue(shape, out var options))
            {
                var claimed = Claim(original);
                claimed.army = new CArmy[original.army.Length]; claimed.army[0] = passenger; claimed.armyCount = 1;
                var list = new List<TacticalFootholdOption>();
                foreach (var option in PreviewSiteCapability(area.Id, area.Id, claimed, local, allowAir: false, sliced: true))
                {
                    if (option != null) list.Add(option with { EconomicGain = 0 });
                    yield return 0;
                }
                shapes.Add(shape, options = new(list));
            }
            TacticalCard At(TacticalCard c) => c == null ? null : c with { Area = area.Id };
            expansionSites[area.Id] = new(options.Options.Select(o => o with { Site = area.Id, MoveDestination = area.Id,
                Build = At(o.Build), BuildChain = o.BuildChain?.Select(At).ToArray() }));
            yield return 0;
        }
    }
}
