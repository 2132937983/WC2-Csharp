namespace WC2.AI;

internal sealed partial class TacticalCapture
{
    /// <summary>Enumerate real construction states after acquiring a site.
    /// Direct recruiting and each legal upgrade chain compete on the same
    /// budget. States are expanded in price order, without mutating the map.</summary>
    private IEnumerable<TacticalFootholdOption> PreviewSiteCapability(int destination, int site, CArea claimed,
        CardDef[] available, bool allowAir, CCountry sourceCountry = null, bool sliced = false)
    {
        var country = sourceCountry ?? this.country;
        var builds = BuildCatalog(country, available);
        var queue = new PriorityQueue<(CArea Area, TacticalCard[] Steps, int Money, int Industry), double>();
        queue.Enqueue((claimed, [], 0, 0), 0);
        var seen = new HashSet<(CONSTRUCTION_TYPE Type, int Level)>();
        TacticalCard[] air = null;
        while (queue.TryDequeue(out var state, out _))
        {
            if (!seen.Add((state.Area.info.constructionType, state.Area.info.constructionLevel))) continue;
            TacticalRecruitmentOptions recruits;
            if (sliced)
            {
                var choices = new List<TacticalRecruitCost>();
                foreach (var choice in PreviewClaimedDraftChoices(state.Area, available, navy: false,
                    sourceCountry: country, sliced: true))
                {
                    if (choice != null) choices.Add(choice);
                    yield return null;
                }
                recruits = choices.Count == 0 ? null : new(choices.OrderBy(c => c.CardId));
            }
            else recruits = PreviewClaimedDrafts(state.Area, available, navy: false, sourceCountry: country);
            TacticalCard[] operations = [];
            if (allowAir && state.Area.GetAirportLevel() > 0)
                operations = air ??= PreviewClaimedAirOperations(state.Area, available);
            if (recruits != null || operations.Length > 0 || state.Steps.Length == 0)
                yield return new(destination, site, state.Steps.FirstOrDefault(), recruits ?? new([]), state.Steps,
                    operations, state.Area.GetCityLevel(), state.Area.GetIndustryLevel(),
                    Math.Max(0, state.Area.GetRealTax() - claimed.GetRealTax())
                        + 2 * Math.Max(0, state.Area.GetIndustry() - claimed.GetIndustry()));
            foreach (var card in builds)
            {
                if (sliced) yield return null;
                if (card.round > 0 && state.Steps.Any(step => step.Id == (int)card.id)) continue;
                int money = country.GetCardPrice(card), industry = country.GetCardIndustry(card);
                if (state.Money + money > country.money || state.Industry + industry > country.industry) continue;
                var next = Claim(state.Area, sourceCountry: country);
                var context = new CardEffectContext { sourceCountry = country, targetArea = next,
                    targetAreaId = site, targetArmyIndex = -1, card = card };
                if (!CardEffectExecutor.CanApply(context, out _)
                    || !new AreaStructureEffectHandler().Apply(context, card.effects[0]).Success
                    || seen.Contains((next.info.constructionType, next.info.constructionLevel))) continue;
                var effect = (AreaStructureEffectDef)card.effects[0];
                var purchase = new TacticalCard((int)card.id, site, 0, -1, AiSpend.Construction, money, industry,
                    -1, 0, -1, 0, effect.structure, NO_INSTALLATION);
                var steps = state.Steps.Append(purchase).ToArray();
                queue.Enqueue((next, steps, state.Money + money, state.Industry + industry),
                    state.Money + money + (state.Industry + industry) * 2d);
            }
        }
    }

    /// <summary>Run the normal air-card conditions, including source cooldowns,
    /// with the newly captured airport supplied as a detached projection. The
    /// following drop may use the same foothold capability once, without an
    /// unbounded recursive airport/drop preview.</summary>
    private TacticalCard[] PreviewClaimedAirOperations(CArea airport, CardDef[] available)
    {
        var result = new List<TacticalCard>();
        foreach (var card in available.Where(c => country.CanBuyCard(c) && c.effects.Count == 1
            && c.effects[0] is AirborneDeployEffectDef))
        {
            var deploy = (AirborneDeployEffectDef)card.effects[0];
            var definition = CObjectDef.Instance().GetArmyDef(deploy.armyTypeId);
            if (definition == null || definition.IsNavy()) continue;
            foreach (var target in areas.Where(a => a.Enabled && !a.Busy && !a.Sea && !a.Spectator
                && a.Id != airport.id && a.Units.Length == 0
                && (a.Owner < 0 || a.Alliance != country.alliance)))
            {
                var context = new CardEffectContext { sourceCountry = country, targetArea = scene.GetArea(target.Id),
                    targetAreaId = target.Id, targetArmyIndex = -1, card = card, projectedAirport = airport };
                if (!CardEffectExecutor.CanApply(context, out _)) continue;
                result.Add(new((int)card.id, target.Id, 0, -1, AiSpend.Reinforcement,
                    country.GetCardPrice(card), country.GetCardIndustry(card), definition.id,
                    definition.hp + definition.maxAttack * 10d, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION,
                    Recruit: PreviewDraft(card, definition, scene.GetArea(target.Id), 0, applyBonuses: false),
                    Deployment: new(deploy.capture), LandingRecruitments: PreviewLandingRecruitments(scene.GetArea(target.Id), definition, available),
                    Footholds: PreviewFootholds(scene.GetArea(target.Id), definition, available)));
            }
        }
        return result.OrderBy(c => c.Area).ThenBy(c => c.Id).ToArray();
    }
}
