using System.Diagnostics;

namespace WC2.AI;

/// <summary>Main-thread iterator. Each MoveNext copies one area or checks one card
/// target. Workers receive only the finished detached snapshot, never live bindings.</summary>
internal sealed partial class TacticalCapture : IDisposable
{
    private readonly CGameManager manager;
    private readonly CScene scene;
    private readonly CCountry country;
    private readonly IEnumerator<int> work;
    private readonly TacticalCaptureContext context;
    private readonly List<TacticalCard> cards = new();
    private readonly List<TacticalCard> transports = new();
    private TacticalExpeditionOptions expeditions;
    internal readonly Dictionary<int, CArmy> Bindings = new();
    private readonly TacticalArea[] areas;
    internal long Revision { get; }
    internal int Turn { get; }
    internal TacticalSnapshot Snapshot { get; private set; }

    internal TacticalCapture(CGameManager manager, CScene scene, CCountry country, TacticalCaptureContext context = null)
    {
        this.manager = manager; this.scene = scene; this.country = country;
        this.context = context ?? new();
        Revision = manager.ActionRevision; Turn = manager.currentTurnNumMinusOne;
        areas = new TacticalArea[scene.areaList.Count];
        work = Capture().GetEnumerator();
    }

    internal bool Step()
    {
        var clock = Stopwatch.StartNew();
        var policy = country.Ai.Policy;
        for (int i = 0; i < policy.CaptureItemsPerFrame; i++)
        {
            if (!work.MoveNext()) return true;
            if (clock.Elapsed.TotalMilliseconds >= policy.CaptureMilliseconds) return false;
        }
        return false;
    }

    private ArmyDef Definition(ArmyDef source)
    {
        if (source == null) return null;
        if (!context.Definitions.TryGetValue(source, out var copy))
            context.Definitions.Add(source, copy = TacticalDefinitions.Copy(source));
        return copy;
    }

    private int[] Neighbors(int id)
    {
        int count = scene.GetNumAdjacentAreas(id);
        var previous = context.Previous;
        if (previous != null && id < previous.Areas.Length && previous.Areas[id].Neighbors.Length == count)
        {
            var saved = previous.Areas[id].Neighbors;
            int index = 0;
            while (index < count && saved[index] == scene.GetAdjacentAreaID(id, index)) index++;
            if (index == count) return saved;
        }
        return Enumerable.Range(0, count).Select(i => scene.GetAdjacentAreaID(id, i)).ToArray();
    }

    private IEnumerable<int> Capture()
    {
        var ownCards = CObjectDef.Instance().GetCardDefs(country).ToArray();
        var resourceDemand = TacticalEconomy.Demand(ownCards.Where(c => country.IsCardUnlock(c)
            && c.effects.OfType<DraftArmyEffectDef>().Any())
            .Select(c => ((double)country.GetCardPrice(c), (double)country.GetCardIndustry(c))));
        int moneyIncome = country.GetTaxes();
        int industryIncome = country.GetIndustrys();
        int airMedalBonus = country.GetWarMedalLevel(AIR_FORCE_MEDAL) > 0 ? 1 : 0;
        var scarcity = TacticalEconomy.Scarcity(moneyIncome, industryIncome, resourceDemand);
        var prices = ownCards.Select(c => (c, army: c.effects.OfType<DraftArmyEffectDef>().FirstOrDefault()?.armyTypeId ?? -1))
            .Where(p => p.army >= 0).GroupBy(p => p.army).ToDictionary(g => g.Key,
                g => g.Min(p => country.GetCardPrice(p.c) + 2d * country.GetCardIndustry(p.c)));
        var calculator = new CFight();
        var owners = manager.allCountry.Select((owner, index) => (owner, index))
            .ToDictionary(p => p.owner, p => p.index);
        for (int id = 0; id < areas.Length; id++)
        {
            var a = scene.GetArea(id);
            var previous = context.Previous is { } old && id < old.Areas.Length ? old.Areas[id] : null;
            List<TacticalUnit> changed = previous?.Units.Length == a.armyCount ? null : new(a.armyCount);
            for (int slot = 0; slot < a.armyCount; slot++)
            {
                var u = a.GetArmy(slot);
                if (u?.basicAbilities == null)
                {
                    changed ??= new(previous.Units.Take(slot));
                    continue;
                }
                var priorUnit = previous?.Units.ElementAtOrDefault(slot);
                var unit = ObserveUnit(a, u, slot, priorUnit, prices, calculator);
                Bindings.Add(unit.Key, u);
                if (changed == null && !ReferenceEquals(unit, priorUnit)) changed = new(previous.Units.Take(slot));
                changed?.Add(unit);
            }
            var units = changed?.ToArray() ?? previous?.Units ?? [];
            int areaOwner = a.country != null ? owners.GetValueOrDefault(a.country, -1) : -1;
            areas[id] = ObserveArea(a, areaOwner, units, Neighbors(id), previous);
            yield return 0;
        }

        // All executable opportunities are checked against the existing card rules
        // on the main thread. Retain a bounded selection across the whole map.
        var retained = Enum.GetValues<AiSpend>().ToDictionary(k => k,
            _ => new Dictionary<int, PriorityQueue<TacticalCard, double>>());
        var rearBuilds = new Dictionary<int, PriorityQueue<TacticalCard, double>>();
        var sites = Enum.GetValues<AiSpend>().ToDictionary(k => k, _ => new PriorityQueue<TacticalArea, double>());
        int ownerId = manager.allCountry.IndexOf(country);
        var guardThreat = areas.Where(a => a.Owner == ownerId && a.Enabled
                && a.StrategicValue >= country.Ai.Policy.GarrisonValueThreshold)
            .ToDictionary(a => a.Id, a => TacticalGarrison.NearbyThreat(areas, country.alliance, a,
                country.Ai.Policy.GarrisonValueThreshold));
        foreach (var a in areas)
        {
            if (a.Enabled && !a.Busy)
            {
                int front = a.Neighbors.Count(n => areas[n].Owner >= 0
                    && areas[n].Alliance != country.alliance && areas[n].Alliance != (int)NEUTRAL);
                foreach (var category in Enum.GetValues<AiSpend>())
                {
                    if (category == AiSpend.Strike
                        ? a.Owner < 0 || a.Alliance == country.alliance || a.Alliance == (int)NEUTRAL || a.Units.Length == 0
                        : a.Owner != ownerId || (category == AiSpend.Enhancement && a.Units.Length == 0)) continue;
                    double priority = front * 100 + Math.Max(a.City, a.Industry) * 30
                        + (category == AiSpend.Reinforcement && guardThreat.GetValueOrDefault(a.Id) > 0 ? 500 : 0)
                        + (category == AiSpend.Reinforcement && a.Units.Length == 0
                            && a.StrategicValue >= country.Ai.Policy.GarrisonValueThreshold ? 200 : 0)
                        + (a.Type == CAPITAL ? 50 : 0) + a.Units.Sum(u => u.Value) * .02;
                    sites[category].Enqueue(a, priority);
                    if (sites[category].Count > country.Ai.Policy.CardTargetsPerCategory) sites[category].Dequeue();
                }
            }
            if ((a.Id & 15) == 0) yield return 0;
        }
        foreach (var card in ownCards)
        {
            if (!country.CanBuyCard(card)) continue;
            var draft = card.effects.OfType<DraftArmyEffectDef>().FirstOrDefault();
            var airborne = card.effects.OfType<AirborneDeployEffectDef>().FirstOrDefault();
            var structure = card.effects.OfType<AreaStructureEffectDef>().FirstOrDefault();
            var buff = card.effects.OfType<BuffArmyEffectDef>().FirstOrDefault();
            var strike = card.effects.OfType<StrategicStrikeEffectDef>().FirstOrDefault();
            if (draft == null && airborne == null && structure == null && buff == null && strike == null) continue;
            var category = draft != null || airborne != null ? AiSpend.Reinforcement : strike != null ? AiSpend.Strike
                : buff != null ? AiSpend.Enhancement
                : structure.slot == AreaStructureSlot.INSTALLATION ? AiSpend.Fortification : AiSpend.Construction;
            bool carrier = buff is UnitBuffEffectDef carrierEffect && carrierEffect.buff == UnitBuffKind.CARRIER;
            bool strengthNuclear = country.Ai.Engine == "tactical-v3"
                && strike?.payload == COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR;
            var cardSites = airborne != null ? areas.Where(a => a.Enabled && !a.Sea && !a.Spectator
                    && (a.Owner == ownerId || a.Units.Length == 0 && (a.Owner < 0
                        || a.Alliance != country.alliance && a.Alliance != (int)NEUTRAL)))
                : strengthNuclear ? TacticalStrikePlanner.NuclearSites(areas, country.alliance,
                    country.Ai.Policy.CardTargetsPerCategory, id => country.CheckCardTargetArea(card, id))
                : carrier ? CarrierSites(areas, ownerId, int.MaxValue)
                : category == AiSpend.Construction ? ConstructionSites(areas, ownerId, country.alliance,
                    country.Ai.Policy.CardTargetsPerCategory, sites[category].UnorderedItems.Select(p => p.Element),
                    a => country.CheckCardTargetArea(card, a.Id))
                : sites[category].UnorderedItems.Select(p => p.Element).OrderBy(a => a.Id);
            foreach (var a in cardSites)
            {
                yield return 0;
                if (!a.Enabled || a.Busy || (strike == null && airborne == null && a.Owner != ownerId)
                    || (strike != null && (a.Owner < 0 || a.Alliance == country.alliance || a.Alliance == (int)NEUTRAL)))
                    continue;
                int slots = buff == null || buff.target != BuffArmyTarget.SELECTED ? Math.Min(1, a.Units.Length) : a.Units.Length;
                if (buff == null) slots = 1;
                for (int slot = 0; slot < slots; slot++)
                {
                    bool valid = buff != null ? country.CheckCardTargetArmy(card, a.Id, slot)
                        : country.CheckCardTargetArea(card, a.Id);
                    if (valid)
                    {
                        var gains = category == AiSpend.Construction
                            ? EconomicGains(card, structure, scene.GetArea(a.Id)) : (Tax: 0d, Industry: 0d);
                        var recruitments = category == AiSpend.Construction
                            ? PreviewRecruitments(card, structure, scene.GetArea(a.Id), ownCards) : null;
                        var def = CObjectDef.Instance().GetArmyDef(draft?.armyTypeId ?? airborne?.armyTypeId ?? strike?.armyTypeId ?? -1);
                        double power = def == null ? 0 : def.hp + 10d * def.maxAttack;
                        var strikeProfile = strike == null ? null : new TacticalStrikeProfile((int)strike.payload,
                            (def?.minAttack ?? 0) + airMedalBonus, (def?.maxAttack ?? 0) + airMedalBonus);
                        if (strikeProfile != null) power = (strikeProfile.MinAttack + strikeProfile.MaxAttack) * 2.5;
                        int healing = buff is ArmyHealthEffectDef hp
                            ? hp.IsPercent ? a.Units[slot].MaxHp * hp.Amount / 100 : hp.Amount : 0;
                        var opportunity = new TacticalCard((int)card.id, a.Id, slot,
                            buff == null ? -1 : a.Units[slot].Key, category,
                            country.GetCardPrice(card), country.GetCardIndustry(card), def?.id ?? -1,
                            power, buff is UnitBuffEffectDef mark ? (int)CardConditionEvaluator.ToArmyCard(mark.buff) : -1, healing,
                            structure?.structure ?? NO_CONSTRUCTION, structure?.installation ?? NO_INSTALLATION,
                            (draft != null || airborne != null) && def != null && card.effects.Count == 1
                                ? PreviewDraft(card, def, scene.GetArea(a.Id), a.Units.Length, applyBonuses: airborne == null)
                                : null,
                            recruitments?.Choices.FirstOrDefault(),
                            gains.Tax + 2 * gains.Industry, gains.Tax, gains.Industry, strikeProfile,
                            buff != null && !carrier ? PreviewImprovement(card, scene.GetArea(a.Id), a, slot) : null,
                            airborne == null ? null : new(airborne.capture), recruitments,
                            airborne != null && country.Ai.Engine == "tactical-v3"
                                ? PreviewLandingRecruitments(scene.GetArea(a.Id), def, ownCards) : null,
                            airborne != null && country.Ai.Engine == "tactical-v3"
                                ? PreviewFootholds(scene.GetArea(a.Id), def, ownCards) : null);
                        int hostileNeighbors = a.Neighbors.Count(n => areas[n].Owner >= 0
                            && areas[n].Alliance != country.alliance && areas[n].Alliance != (int)NEUTRAL);
                        double priority = hostileNeighbors * 100 + (a.Units.Length > 0 ? 20 : 0)
                            + (category == AiSpend.Reinforcement && guardThreat.GetValueOrDefault(a.Id) > 0 ? 500 : 0)
                            + (category == AiSpend.Reinforcement && a.Units.Length == 0
                                && a.StrategicValue >= country.Ai.Policy.GarrisonValueThreshold ? 200 : 0)
                            + (a.Type == CAPITAL ? 50 : 0) + Math.Max(a.City, a.Industry) - opportunity.Money * .001;
                        if (strengthNuclear) priority = TacticalStrikePlanner.NuclearTargetValue(a);
                        if (airborne != null && opportunity.Recruit is { } payload)
                        {
                            // A generic frontline-site ranking would retain only
                            // dangerous local drops and discard overseas openings
                            // before the worker could evaluate them.
                            double incoming = a.Neighbors.Select(n => areas[n])
                                .Where(n => n.Owner >= 0 && n.Alliance != country.alliance && n.Alliance != (int)NEUTRAL)
                                .Sum(n => n.Units.Sum(u => TacticalUnitStrength.Evaluate(u).Output));
                            bool landContact = a.Neighbors.Any(n => !areas[n].Sea && areas[n].Owner == ownerId);
                            bool coast = a.Neighbors.Any(n => areas[n].Sea && areas[n].Enabled);
                            priority = Math.Min(100, a.StrategicValue * .4)
                                + (a.Owner != ownerId && !landContact ? 120 : 0) + (coast && !landContact ? 100 : 0)
                                - incoming / Math.Max(1, payload.Hp) * 100
                                - (incoming >= payload.Hp * country.Ai.Policy.AirborneLossTolerance ? 10000 : 0);
                        }
                        if (category == AiSpend.Construction && gains.Tax + gains.Industry > 0
                            && !a.Neighbors.Any(n => areas[n].Owner >= 0 && areas[n].Alliance != country.alliance
                                && areas[n].Alliance != (int)NEUTRAL && areas[n].Units.Length > 0))
                        {
                            double economicPriority = scarcity switch
                            {
                                ScarceResource.Money => gains.Tax,
                                ScarceResource.Industry => gains.Industry * 2,
                                _ => gains.Tax + gains.Industry * 2
                            };
                            if (!rearBuilds.TryGetValue(opportunity.Id, out var rearQueue))
                                rearBuilds[opportunity.Id] = rearQueue = new();
                            rearQueue.Enqueue(opportunity, economicPriority - opportunity.Money * .001);
                            if (rearQueue.Count > 2) rearQueue.Dequeue();
                        }
                        var byCard = retained[category];
                        if (carrier)
                        {
                            // Transport is one operation attached to each eligible
                            // coastal unit, not a globally top-N enhancement site.
                            transports.Add(opportunity);
                            continue;
                        }
                        if (!byCard.TryGetValue(opportunity.Id, out var queue))
                            byCard.Add(opportunity.Id, queue = new());
                        queue.Enqueue(opportunity, priority);
                        // Keep several sites for each card, so cheap infantry at
                        // many sites cannot crowd every gun/harvester out of capture.
                        if (queue.Count > 4) queue.Dequeue();
                    }
                    yield return 0;
                }
            }
        }
        foreach (var category in retained.OrderBy(p => p.Key))
        {
            int limit = country.Ai.Policy.MaxCardCandidates / 5;
            var ordered = category.Value.Values.SelectMany(q => q.UnorderedItems
                    .OrderByDescending(p => p.Priority).ThenBy(p => p.Element.Area)
                    .Select((p, rank) => (p.Element, p.Priority, Rank: rank)))
                .OrderBy(p => p.Rank).ThenByDescending(p => p.Priority)
                .ThenBy(p => p.Element.Id).ThenBy(p => p.Element.Area).Select(p => p.Element).ToArray();
            // Rear productive builds get a small share of this existing cap so
            // frontline construction does not erase all economic alternatives.
            var rear = category.Key == AiSpend.Construction ? rearBuilds.Values.SelectMany(q => q.UnorderedItems)
                .OrderByDescending(p => p.Priority).ThenBy(p => p.Element.Id).ThenBy(p => p.Element.Area)
                .Select(p => p.Element).Take(Math.Max(1, limit / 3)).ToArray() : [];
            cards.AddRange(rear.Concat(ordered).Distinct().Take(limit));
        }
        if (country.Ai.Engine == "tactical-v3")
            foreach (int step in CaptureExpeditions(ownCards)) yield return step;
        var countries = new List<TacticalCountry>();
        for (int id = 0; id < manager.allCountry.Count; id++)
        {
            var observed = manager.allCountry[id];
            bool income = country.Ai.Engine == "tactical-v3";
            countries.Add(new(id, observed.id, observed.alliance, observed.defeatType,
                income ? observed == country ? moneyIncome : observed.GetTaxes() : 0,
                income ? observed == country ? industryIncome : observed.GetIndustrys() : 0));
            yield return 0;
        }
        Snapshot = new(manager.allCountry.IndexOf(country), country.alliance, Turn, Revision,
            country.money, country.industry, country.Ai.Policy, areas,
            countries.ToArray(),
            cards.ToArray(), new(CObjectDef.Instance().weaponArmorDamageRates), context.SupportMoved.Order().ToArray(),
            transports.ToArray(), ResourceDemand: resourceDemand, MoneyIncome: moneyIncome, IndustryIncome: industryIncome,
            PostAttackPlanning: country.Ai.Engine == "tactical-v3", Expeditions: expeditions);
        context.Previous = Snapshot;
    }

    public void Dispose() => work.Dispose();

    private static IEnumerable<TacticalArea> ConstructionSites(TacticalArea[] board, int owner, int alliance,
        int limit, IEnumerable<TacticalArea> regular, Func<TacticalArea, bool> legal)
    {
        // Filter for this particular building before applying the site cap.
        // Full-level cities or incompatible buildings must not hide an upgrade
        // elsewhere merely by occupying the generic high-value candidate slots.
        var front = regular.Where(legal).OrderByDescending(a => a.Neighbors.Count(n => board[n].Owner >= 0
                && board[n].Alliance != alliance && board[n].Alliance != (int)NEUTRAL))
            .ThenByDescending(a => Math.Max(a.City, a.Industry)).ThenBy(a => a.Id).ToArray();
        var rear = board.Where(a => a.Enabled && !a.Busy && !a.Sea && a.Owner == owner && !a.Neighbors.Any(n =>
                board[n].Owner >= 0 && board[n].Alliance != alliance && board[n].Alliance != (int)NEUTRAL
                && board[n].Units.Length > 0)).Where(legal)
            .OrderBy(a => a.City + a.Industry).ThenBy(a => a.Id)
            .Take(limit > 1 ? Math.Max(1, limit / 3) : front.Length == 0 ? 1 : 0).ToArray();
        return front.Take(limit - rear.Length).Concat(rear).Concat(front).DistinctBy(a => a.Id).Take(limit);
    }

    internal static IEnumerable<TacticalArea> CarrierSites(TacticalArea[] board, int owner, int limit) =>
        board.Where(a => a.Enabled && !a.Busy && !a.Sea && a.Owner == owner
            && a.Units.Any(u => u.Active && u.Movement > 0 && !u.Definition.IsNavy()
                && (u.Cards & (1 << (int)CARRIER)) == 0)
            && a.Neighbors.Any(n => board[n].Enabled && board[n].Sea && !board[n].Spectator))
        .OrderByDescending(a => a.Units.Count(u => u.Active && u.Movement > 0))
        .ThenBy(a => a.Id).Take(limit);

    private (double Tax, double Industry) EconomicGains(CardDef card, AreaStructureEffectDef effect, CArea source)
    {
        if (effect == null || card.effects.Count != 1) return (0, 0);
        var projected = new CArea { id = source.id, country = country, info = source.info.Clone(),
            army = (CArmy[])source.army.Clone(), armyCount = source.armyCount, installationType = source.installationType };
        var context = new CardEffectContext { sourceCountry = country, targetArea = projected,
            targetAreaId = source.id, targetArmyIndex = -1, card = card };
        if (!new AreaStructureEffectHandler().Apply(context, effect).Success) return (0, 0);
        return (Math.Max(0, projected.GetRealTax() - source.GetRealTax()),
            Math.Max(0, projected.GetIndustry() - source.GetIndustry()));
    }

    /// <summary>Build a detached new unit using the actual draft bonus rules:
    /// medal levels, tactics and HP upgrades must match the unit we will buy.</summary>
    internal TacticalUnit PreviewDraft(CardDef card, ArmyDef definition, CArea area, int slot, bool applyBonuses = true)
    {
        var unit = new CArmy();
        unit.Init(definition, country);
        if (applyBonuses) country.ApplyDraftBonuses(unit, card);
        var (attack, defence) = new CFight().GetArmyExtraAttackDefence(area, unit);
        defence -= area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL ? 1 : 0;
        return new(-1, slot, Definition(definition), unit.hp, unit.maxHp, unit.movement, true,
            unit.cards, unit.level, attack, defence, IntrinsicRecovery(unit),
            Math.Max(10, country.GetCardPrice(card) + 2d * country.GetCardIndustry(card)) * (1 + unit.level * .2),
            country.AirstrikeRadius(), country.GetWarMedalLevel(AIR_FORCE_MEDAL) > 0 ? 1 : 0,
            Definition(CObjectDef.Instance().GetArmyDef(definition.combat.attack.payloadArmyId)), unit.morale, unit.moraleUpTurn);
    }

    /// <summary>Use the real structure and card-condition handlers against a detached
    /// area. This neither buys cards nor changes the scene, army objects or RNG.</summary>
    private TacticalRecruitmentOptions PreviewRecruitments(CardDef build, AreaStructureEffectDef effect, CArea source, CardDef[] available)
    {
        if (effect == null || build.effects.Count != 1) return null;
        var projected = new CArea { id = source.id, country = country, info = source.info.Clone(),
            army = (CArmy[])source.army.Clone(), armyCount = source.armyCount, installationType = source.installationType };
        var context = new CardEffectContext { sourceCountry = country, targetArea = projected,
            targetAreaId = source.id, targetArmyIndex = -1, card = build };
        if (!new AreaStructureEffectHandler().Apply(context, effect).Success) return null;
        var choices = available.Where(c => c.effects.Count == 1 && c.effects[0] is DraftArmyEffectDef && country.CanBuyCard(c))
            .Where(c => { context.card = c; return CardEffectExecutor.CanApply(context, out _); })
            .Select(c =>
            {
                var draft = (DraftArmyEffectDef)c.effects[0];
                var def = CObjectDef.Instance().GetArmyDef(draft.armyTypeId);
                return new TacticalRecruitCost((int)c.id, draft.armyTypeId, country.GetCardPrice(c),
                    country.GetCardIndustry(c), def.hp + def.maxAttack * 10d,
                    PreviewDraft(c, def, projected, source.armyCount));
            })
            .Where(c => c.Money + country.GetCardPrice(build) <= country.money
                && c.Industry + country.GetCardIndustry(build) <= country.industry)
            .OrderBy(c => c.CardId).ToArray();
        return choices.Length == 0 ? null : new(choices);
    }
}
