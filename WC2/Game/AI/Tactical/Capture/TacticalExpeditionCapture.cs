namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    private readonly Dictionary<(int Area, int Payload), TacticalRecruitmentOptions> landingRecruitmentPreviews = new();
    private readonly Dictionary<(int Area, int Payload), TacticalFootholdOptions> footholdPreviews = new();
    private string footholdCatalog;
    /// <summary>Prospective purchases use detached areas and the real card
    /// conditions. Foreign ports/airfields are not made owned in the live scene.</summary>
    private IEnumerable<int> CaptureExpeditions(CardDef[] available)
    {
        var ports = new Dictionary<int, TacticalRecruitmentOptions>();
        var airports = new List<TacticalAirportOption>();
        var ground = new Dictionary<int, TacticalFootholdOptions>();
        var passenger = scene.areaList.Where(a => a.country == country)
            .SelectMany(a => Enumerable.Range(0, a.armyCount).Select(a.GetArmy)).FirstOrDefault(u => !u.IsNavy());
        foreach (var port in areas.Where(a => a.Enabled && !a.Busy && a.Sea && a.Type == PORT && !a.Spectator
            && (a.Owner == manager.allCountry.IndexOf(country) || a.Units.Length == 0
                && (a.Owner < 0 || a.Alliance != country.alliance))))
        {
            yield return 0;
            var projected = Claim(scene.GetArea(port.Id), port.Owner == manager.allCountry.IndexOf(country) ? null : passenger);
            // A foreign port needs an actual prospective passenger, not an empty
            // dock that appears to leave an extra navy slot available.
            if (port.Owner != manager.allCountry.IndexOf(country) && passenger == null) continue;
            var choices = PreviewClaimedDrafts(projected, available, navy: true);
            if (choices != null) ports.Add(port.Id, choices);
        }
        var airCards = available.Where(c => c.effects.Count == 1 && country.CanBuyCard(c)
            && (c.effects[0] is AirborneDeployEffectDef or StrategicStrikeEffectDef)).OrderBy(c => (int)c.id).ToArray();
        foreach (var build in cards.Where(c => c.Category == AiSpend.Construction && c.Construction == AIRPORT))
        {
            yield return 0;
            var definition = CObjectDef.Instance().GetCardDef((CARD_ID)build.Id);
            if (definition.effects.Count != 1 || definition.effects[0] is not AreaStructureEffectDef structure) continue;
            var airport = Claim(scene.GetArea(build.Area));
            var effectContext = new CardEffectContext { sourceCountry = country, card = definition,
                targetArea = airport, targetAreaId = airport.id };
            if (!new AreaStructureEffectHandler().Apply(effectContext, structure).Success) continue;
            double airRangeSquared = Math.Pow(country.AirstrikeRadius(), 2);
            foreach (var target in areas.Where(a => a.Enabled && !a.Busy && !a.Spectator
                && a.Owner >= 0 && a.Alliance != country.alliance
                && Math.Pow(a.X - airport.info.constructionPos[0], 2)
                    + Math.Pow(a.Y - airport.info.constructionPos[1], 2) < airRangeSquared))
            foreach (var airCard in airCards)
            {
                if (airCard.effects[0] is AirborneDeployEffectDef && (target.Sea || target.Units.Length > 0)
                    || airCard.effects[0] is StrategicStrikeEffectDef && target.Units.Length == 0) continue;
                yield return 0;
                if (country.GetCardPrice(airCard) + build.Money > country.money
                    || country.GetCardIndustry(airCard) + build.Industry > country.industry) continue;
                // Already legal from a real airport: building another one buys
                // no access for this operation and must not earn an extra reward.
                if (country.CheckCardTargetArea(airCard, target.Id)) continue;
                effectContext.card = airCard;
                effectContext.targetArea = scene.GetArea(target.Id);
                effectContext.targetAreaId = target.Id;
                effectContext.projectedAirport = airport;
                if (!CardEffectExecutor.CanApply(effectContext, out _)) continue;
                var deploy = airCard.effects[0] as AirborneDeployEffectDef;
                var strike = airCard.effects[0] as StrategicStrikeEffectDef;
                var army = CObjectDef.Instance().GetArmyDef(deploy?.armyTypeId ?? strike.armyTypeId);
                int bonus = country.GetWarMedalLevel(AIR_FORCE_MEDAL) > 0 ? 1 : 0;
                var operation = new TacticalCard((int)airCard.id, target.Id, 0, -1,
                    deploy != null ? AiSpend.Reinforcement : AiSpend.Strike,
                    country.GetCardPrice(airCard), country.GetCardIndustry(airCard), army.id,
                    army.hp + army.maxAttack * 10d, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION,
                    Recruit: deploy == null ? null : PreviewDraft(airCard, army, scene.GetArea(target.Id), 0, applyBonuses: false),
                    Strike: strike == null ? null : new((int)strike.payload, army.minAttack + bonus, army.maxAttack + bonus),
                    Deployment: deploy == null ? null : new(deploy.capture),
                    LandingRecruitments: deploy == null ? null : PreviewLandingRecruitments(scene.GetArea(target.Id), army, available),
                    Footholds: deploy == null ? null : PreviewFootholds(scene.GetArea(target.Id), army, available),
                    Repeatable: RepeatableDraft(airCard) || RepeatableStrike(airCard));
                airports.Add(new(build, operation));
            }
        }
        foreach (var target in areas.Where(a => a.Enabled && !a.Busy && !a.Sea && !a.Spectator
            && (passenger != null && a.Units.Length == 0 && (a.Owner < 0 || a.Alliance != country.alliance)
                && a.Neighbors.Any(n => areas[n].Owner == manager.allCountry.IndexOf(country)
                && (country.Ai.PersistentPlanning || !areas[n].Sea)
                && areas[n].Units.Any(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()))
                || country.Ai.PersistentPlanning && a.Owner == manager.allCountry.IndexOf(country)
                    && country.AiCampaign.Operations.Any(o => o.Kind is AiOperationKind.Landing or AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion && o.Target == a.Id))))
        {
            yield return 0;
            var options = PreviewSite(target.Id, target.Id, Claim(scene.GetArea(target.Id),
                target.Owner == manager.allCountry.IndexOf(country) ? null : passenger), available).ToArray();
            if (options.Length > 0) ground.Add(target.Id, new(options));
        }
        expeditions = new(ports, airports.OrderBy(p => p.Build.Area).ThenBy(p => p.Build.Id)
            .ThenBy(p => p.Operation.Area).ThenBy(p => p.Operation.Id).ToArray(), ground);
    }

    private CArea Claim(CArea source, CArmy incoming = null, CCountry sourceCountry = null)
    {
        var country = sourceCountry ?? this.country;
        var projected = new CArea { id = source.id, country = country, info = source.info.Clone(),
            army = (CArmy[])source.army.Clone(), armyCount = source.armyCount, installationType = source.installationType };
        if (incoming != null && projected.armyCount < projected.army.Length)
            projected.army[projected.armyCount++] = incoming;
        return projected;
    }

    private TacticalRecruitmentOptions PreviewLandingRecruitments(CArea source, ArmyDef payload, CardDef[] available)
    {
        if (payload == null || source.info.sea || source.armyCount >= AREA_RENDER_ARMY_LIMIT) return null;
        if (landingRecruitmentPreviews.TryGetValue((source.id, payload.id), out var saved)) return saved;
        var incoming = new CArmy();
        incoming.Init(payload, country);
        var choices = PreviewClaimedDrafts(Claim(source, incoming), available, navy: false);
        landingRecruitmentPreviews.Add((source.id, payload.id), choices);
        return choices;
    }

    private TacticalRecruitmentOptions PreviewClaimedDrafts(CArea projected, CardDef[] available, bool navy,
        CCountry sourceCountry = null)
    {
        var choices = PreviewClaimedDraftChoices(projected, available, navy, sourceCountry).ToArray();
        return choices.Length == 0 ? null : new(choices.OrderBy(c => c.CardId));
    }

    private IEnumerable<TacticalRecruitCost> PreviewClaimedDraftChoices(CArea projected, CardDef[] available, bool navy,
        CCountry sourceCountry = null, bool sliced = false)
    {
        var country = sourceCountry ?? this.country;
        var effectContext = new CardEffectContext { sourceCountry = country,
            targetArea = projected, targetAreaId = projected.id, targetArmyIndex = -1 };
        foreach (var (card, army) in DraftCatalog(country, available))
        {
            if (sliced) yield return null;
            if (army.IsNavy() != navy) continue;
            effectContext.card = card;
            if (!CardEffectExecutor.CanApply(effectContext, out _)) continue;
            yield return new((int)card.id, army.id, country.GetCardPrice(card), country.GetCardIndustry(card),
                army.hp + army.maxAttack * 10d, PreviewDraft(card, army, projected, projected.armyCount, sourceCountry: country),
                RepeatableDraft(card));
        }
    }

    private TacticalFootholdOptions PreviewFootholds(CArea source, ArmyDef payload, CardDef[] available)
    {
        if (payload == null || source.info.sea) return null;
        if (footholdPreviews.TryGetValue((source.id, payload.id), out var cached)) return cached;
        footholdCatalog ??= country.GetCommanderLevel() + ":" + string.Join(";", available.Select(c =>
            $"{(int)c.id}:{country.GetCardPrice(c)}:{country.GetCardIndustry(c)}:{country.CanBuyCard(c)}:{CardConditionEvaluator.CanMeetSourceConditions(country, c)}"));
        if (context.FootholdPreviews.TryGetValue((source.id, payload.id), out var prior)
            && prior.Catalog == footholdCatalog && prior.Dependencies.All(p => ReferenceEquals(areas[p.Key], p.Value)))
        {
            footholdPreviews.Add((source.id, payload.id), prior.Options);
            return prior.Options;
        }
        var incoming = new CArmy(); incoming.Init(payload, country);
        int owner = manager.allCountry.IndexOf(country);
        var actor = new TacticalUnit(TacticalForwardBasePlanner.ActorKey, 0, Definition(payload), incoming.hp, incoming.maxHp,
            incoming.movement, true, incoming.cards, incoming.level, 0, 0, 0, 100, country.AirstrikeRadius(), 0);
        var projectedAreas = (TacticalArea[])areas.Clone();
        var origin = projectedAreas[source.id];
        projectedAreas[source.id] = origin with { Owner = owner, Alliance = country.alliance,
            Units = origin.Units.Append(actor).ToArray() };
        var snapshot = new TacticalSnapshot(owner, country.alliance, Turn, Revision, country.money, country.industry,
            country.Ai.Policy, projectedAreas, [], [], new());
        var reads = new TacticalReadSet();
        var routeRules = new TacticalRules(snapshot, CancellationToken.None, country.Ai.Policy.PlanningNodes / 4, reads: reads);
        var routes = routeRules.Reachable(projectedAreas[source.id], actor);
        var options = new List<TacticalFootholdOption>();
        foreach (int destination in routes.Keys.Order())
        {
            var area = areas[destination];
            if (area.Sea || area.Spectator) continue;
            foreach (int site in new[] { destination, source.id }.Distinct())
                options.AddRange(PreviewSite(destination, site,
                    Claim(scene.GetArea(site), site == destination ? incoming : null), available, allowAir: false));
        }
        var result = options.Count == 0 ? null : new TacticalFootholdOptions(options);
        footholdPreviews.Add((source.id, payload.id), result);
        if (!routeRules.Exhausted)
            context.FootholdPreviews[(source.id, payload.id)] = (result, footholdCatalog,
                reads.Areas.Concat(reads.Topology).Append(source.id).Distinct().ToDictionary(id => id, id => areas[id]));
        return result;
    }

    private IEnumerable<TacticalFootholdOption> PreviewSite(int moveDestination, int site, CArea projected, CardDef[] available,
        bool allowAir = true)
    {
        if (country.Ai.PersistentPlanning)
        {
            foreach (var option in PreviewSiteCapability(moveDestination, site, projected, available, allowAir)) yield return option;
            yield break;
        }
        var direct = PreviewClaimedDrafts(projected, available, navy: false);
        if (direct != null) yield return new(moveDestination, site, null, direct);
        foreach (var card in available.Where(c => country.CanBuyCard(c) && c.effects.Count == 1
            && c.effects[0] is AreaStructureEffectDef { slot: AreaStructureSlot.CONSTRUCTION }))
        {
            var effect = (AreaStructureEffectDef)card.effects[0];
            var context = new CardEffectContext { sourceCountry = country, card = card,
                targetArea = projected, targetAreaId = site, targetArmyIndex = -1 };
            if (!CardEffectExecutor.CanApply(context, out _)) continue;
            var recruits = PreviewRecruitments(card, effect, projected, available);
            if (recruits == null) continue;
            var build = new TacticalCard((int)card.id, site, 0, -1, AiSpend.Construction,
                country.GetCardPrice(card), country.GetCardIndustry(card), -1, 0, -1, 0, effect.structure, NO_INSTALLATION);
            yield return new(moveDestination, site, build, recruits);
        }
    }
}
