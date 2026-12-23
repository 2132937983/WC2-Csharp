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
    private readonly List<TacticalRecoveryOption> recoveryOptions = new();
    private TacticalExpeditionOptions expeditions;
    internal readonly Dictionary<long, CArmy> Bindings = new();
    private readonly TacticalArea[] areas;
    internal long Revision { get; }
    internal int Turn { get; }
    internal TacticalSnapshot Snapshot { get; private set; }
    private readonly bool profile = Environment.GetEnvironmentVariable("WC2_AI_PERF") == "1";
    private readonly Dictionary<string, double> phaseTimes = new();
    private string phase = "areas";
    private readonly long started = Stopwatch.GetTimestamp();
    internal double ActiveMilliseconds { get; private set; }
    internal int SliceCount { get; private set; }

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
        SliceCount++;
        try
        {
            for (int i = 0; i < policy.CaptureItemsPerFrame; i++)
            {
                long before = profile ? Stopwatch.GetTimestamp() : 0;
                bool more = work.MoveNext();
                if (profile) phaseTimes[phase] = phaseTimes.GetValueOrDefault(phase) + Stopwatch.GetElapsedTime(before).TotalMilliseconds;
                if (!more)
                {
                    if (profile) Log($"AI PERF capture {country.id}: slices={SliceCount}; wall={Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms; "
                        + string.Join("; ", phaseTimes.Select(p => $"{p.Key}={p.Value:0.0} ms")));
                    return true;
                }
                if (clock.Elapsed.TotalMilliseconds >= policy.CaptureMilliseconds) return false;
            }
            return false;
        }
        finally { ActiveMilliseconds += clock.Elapsed.TotalMilliseconds; }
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

        if (country.Ai.AdaptivePlanning && country.Ai.Policy.RecoveryPreparationWeight > 0)
            foreach (var card in ownCards.Where(c => c.effects.Count == 1 && c.effects[0] is ArmyHealthEffectDef { Amount: > 0 }))
            foreach (var area in areas.Where(a => a.Enabled && !a.Busy && a.Owner == owners[country] && a.Units.Length > 0))
            {
                var health = (ArmyHealthEffectDef)card.effects[0];
                int slots = health.target == BuffArmyTarget.SELECTED ? area.Units.Length : 1;
                for(int slot=0;slot<slots;slot++)
                    if (PreviewRecovery(card,area,slot) is { } option) recoveryOptions.Add(option);
                yield return 0;
            }
        phase = "cards";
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
                    && areas[n].Alliance != country.alliance);
                foreach (var category in Enum.GetValues<AiSpend>())
                {
                    if (category == AiSpend.Strike
                        ? a.Owner < 0 || a.Alliance == country.alliance || a.Units.Length == 0
                        : a.Owner != ownerId || (category == AiSpend.Enhancement && a.Units.Length == 0)) continue;
                    double priority = TacticalPreferences.CaptureSitePriority(a, category, front,
                        guardThreat.GetValueOrDefault(a.Id), country.Ai.Policy);
                    sites[category].Enqueue(a, priority);
                    if (sites[category].Count > country.Ai.Policy.CardTargetsPerCategory) sites[category].Dequeue();
                }
            }
            if ((a.Id & 15) == 0) yield return 0;
        }
        double NuclearPriority(TacticalArea area) => TacticalStrikePlanner.NuclearTargetValue(area)
            * (country.Ai.AdaptivePlanning && country.AiCampaign.StrategicOperations.Any(o =>
                TacticalSiegeAssaultPlanner.Stalled(country.Ai.Policy, Turn, o)
                && (o.Target == area.Id || o.ProgressAreas?.Contains(area.Id) == true))
                ? country.Ai.Policy.SiegeNuclearPriority : 1);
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
            bool strengthNuclear = country.Ai.PostAttackPlanning
                && strike?.payload == COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR;
            var cardSites = airborne != null ? areas.Where(a => a.Enabled && !a.Sea && !a.Spectator
                    && (a.Owner == ownerId || a.Units.Length == 0 && (a.Owner < 0
                        || a.Alliance != country.alliance)))
                : strengthNuclear ? TacticalStrikePlanner.NuclearSites(areas, country.alliance,
                    country.Ai.Policy.CardTargetsPerCategory, id => country.CheckCardTargetArea(card, id),
                    NuclearPriority)
                : carrier ? CarrierSites(areas, ownerId, int.MaxValue)
                : category == AiSpend.Construction ? ConstructionSites(areas, ownerId, country.alliance,
                    country.Ai.Policy.CardTargetsPerCategory, sites[category].UnorderedItems.Select(p => p.Element),
                    a => country.CheckCardTargetArea(card, a.Id))
                : sites[category].UnorderedItems.Select(p => p.Element).OrderBy(a => a.Id);
            foreach (var a in cardSites)
            {
                yield return 0;
                if (!a.Enabled || a.Busy || (strike == null && airborne == null && a.Owner != ownerId)
                    || (strike != null && (a.Owner < 0 || a.Alliance == country.alliance)))
                    continue;
                int slots = buff == null || buff.target != BuffArmyTarget.SELECTED ? Math.Min(1, a.Units.Length) : a.Units.Length;
                if (buff == null) slots = 1;
                for (int slot = 0; slot < slots; slot++)
                {
                    bool valid = buff != null ? country.CheckCardTargetArmy(card, a.Id, slot)
                        : country.CheckCardTargetArea(card, a.Id);
                    if (!valid && country.Ai.AdaptivePlanning && card.effects.Count == 1
                        && buff is ArmyHealthEffectDef { Amount: > 0 })
                        valid = CanHealAfterDamage(card, scene.GetArea(a.Id), slot);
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
                            airborne != null && country.Ai.PostAttackPlanning
                                ? PreviewLandingRecruitments(scene.GetArea(a.Id), def, ownCards) : null,
                            airborne != null && country.Ai.PostAttackPlanning
                                ? PreviewFootholds(scene.GetArea(a.Id), def, ownCards) : null,
                            Repeatable: RepeatableDraft(card) || RepeatableStrike(card)
                                || buff is ArmyHealthEffectDef && card.round <= 0 && !card.commanderCooldown,
                            HealingProfile: card.effects.Count == 1 && buff is ArmyHealthEffectDef { Amount: > 0 } health
                                ? new(health.Amount, health.IsPercent, health.target == BuffArmyTarget.ALL) : null);
                        int hostileNeighbors = a.Neighbors.Count(n => areas[n].Owner >= 0
                            && areas[n].Alliance != country.alliance);
                        double priority = TacticalPreferences.CardOpportunityPriority(a, category, hostileNeighbors,
                            guardThreat.GetValueOrDefault(a.Id), opportunity, country.Ai.Policy);
                        if (strengthNuclear) priority = NuclearPriority(a);
                        if (airborne != null && opportunity.Recruit is { } payload)
                        {
                            // A generic frontline-site ranking would retain only
                            // dangerous local drops and discard overseas openings
                            // before the worker could evaluate them.
                            double incoming = a.Neighbors.Select(n => areas[n])
                                .Where(n => n.Owner >= 0 && n.Alliance != country.alliance)
                                .Sum(n => n.Units.Sum(u => TacticalUnitStrength.Evaluate(u).Output));
                            bool landContact = a.Neighbors.Any(n => !areas[n].Sea && areas[n].Owner == ownerId);
                            bool coast = a.Neighbors.Any(n => areas[n].Sea && areas[n].Enabled);
                            priority = TacticalPreferences.AirborneSitePriority(a, a.Owner != ownerId, landContact,
                                coast, incoming, payload, country.Ai.Policy);
                        }
                        if (category == AiSpend.Construction && gains.Tax + gains.Industry > 0
                            && !a.Neighbors.Any(n => areas[n].Owner >= 0 && areas[n].Alliance != country.alliance && areas[n].Units.Length > 0))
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
        phase = "expeditions";
        if (country.Ai.PostAttackPlanning)
            foreach (int step in CaptureExpeditions(ownCards)) yield return step;
        phase = "expansion relay";
        foreach (int step in CaptureExpansionSites(ownCards)) yield return step;
        phase = "countries";
        var countries = new List<TacticalCountry>();
        // EndTurn walks this runtime list, including the player moved to index
        // zero. Keep these indices as tactical IDs instead of original XML IDs.
        for (int id = 0; id < manager.allCountry.Count; id++)
        {
            var observed = manager.allCountry[id];
            bool income = country.Ai.PostAttackPlanning;
            countries.Add(new(id, observed.id, observed.alliance, observed.defeatType,
                income ? observed == country ? moneyIncome : observed.GetTaxes() : 0,
                income ? observed == country ? industryIncome : observed.GetIndustrys() : 0,
                country.Ai.AdaptivePlanning ? observed.money : 0,
                country.Ai.AdaptivePlanning ? observed.industry : 0));
            yield return 0;
        }
        var landingCosts = new List<TacticalLandingCost>();
        var harvestPreparations = new List<TacticalHarvestPreparation>();
        phase = "harvest";
        if (country.Ai.PersistentPlanning)
            foreach (var preparation in CaptureHarvestPreparations(ownCards))
            {
                if (preparation != null) harvestPreparations.Add(preparation);
                yield return 0;
            }
        phase = "landing costs";
        if (country.Ai.PersistentPlanning)
            foreach (var area in areas.Where(a => a.Enabled && !a.Sea && !a.Spectator
                && (country.AiCampaign.Operations.Any(o => o.Kind is AiOperationKind.Landing or AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion && o.Target == a.Id)
                    || a.Neighbors.Any(n => areas[n].Enabled && areas[n].Sea)
                        && (a.Owner < 0 || a.Alliance != country.alliance))))
            {
                if (PreviewLandingCost(scene.GetArea(area.Id), ownCards) is { } cost) landingCosts.Add(cost);
                yield return 0;
            }
        var enemyProduction = new List<TacticalEnemyProduction>();
        phase = "enemy production";
        if (country.Ai.AdaptivePlanning)
            foreach (var preview in CaptureEnemyProduction())
            {
                if (preview != null) enemyProduction.Add(preview);
                yield return 0;
            }
        phase = "cover replacements";
        var coverRecruits = new List<TacticalCard>();
        bool CoverThreat(int id) => areas[id].Enabled && !areas[id].Spectator && areas[id].Units.Length > 0
            && areas[id].Owner >= 0 && areas[id].Alliance != country.alliance;
        if (country.Ai.AdaptivePlanning && country.Ai.Policy.ProtectionValueWeight > 0)
            foreach (var area in areas.Where(a => a.Owner == ownerId && a.Enabled && !a.Sea && !a.Busy
                && a.Neighbors.Any(id => areas[id].Enabled && (CoverThreat(id) || areas[id].Neighbors.Any(CoverThreat)))
                && a.Units.Length > 1 && a.Units.Any(u => TacticalCoverGuard.NeedsScreen(u, country.Ai.Policy))))
                foreach (var choice in PreviewClaimedDraftChoices(scene.GetArea(area.Id), ownCards, navy: false, sliced: true))
                {
                    yield return 0;
                    if (choice == null) continue;
                    coverRecruits.Add(new(choice.CardId, area.Id, 0, -1, AiSpend.Reinforcement, choice.Money, choice.Industry,
                        choice.ArmyId, choice.Power, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: choice.Recruit));
                }
        phase = "local counter / siege production";
        var localProduction = new Dictionary<int, TacticalFootholdOptions>();
        if (country.Ai.AdaptivePlanning)
            foreach (int id in LocalProductionCandidates(ownerId))
            {
                if (id < 0) { yield return 0; continue; }
                var options = new List<TacticalFootholdOption>();
                foreach (var option in PreviewSiteCapability(id, id, Claim(scene.GetArea(id)), ownCards,
                    allowAir: false, sliced: true))
                {
                    if (option != null) options.Add(option);
                    yield return 0;
                }
                localProduction[id] = new(options);
            }
        Snapshot = new(manager.allCountry.IndexOf(country), country.alliance, Turn, Revision,
            country.money, country.industry, country.Ai.Policy, areas,
            countries.ToArray(),
            cards.ToArray(), new(CObjectDef.Instance().weaponArmorDamageRates), context.SupportMoved.Order().ToArray(),
            transports.ToArray(), ResourceDemand: resourceDemand, MoneyIncome: moneyIncome, IndustryIncome: industryIncome,
            PostAttackPlanning: country.Ai.PostAttackPlanning, Expeditions: expeditions,
            PersistentPlanning: country.Ai.PersistentPlanning,
            CampaignState: country.Ai.PersistentPlanning ? country.AiCampaign.DetachedCopy() : null,
            LandingCosts: landingCosts.ToArray(), HarvestPreparations: harvestPreparations.ToArray(), CoverRecruits: coverRecruits.ToArray(),
            AdaptivePlanning: country.Ai.AdaptivePlanning, OrganizedPlanning: country.Ai.OrganizedPlanning,
            EnemyProduction: enemyProduction.ToArray(), ExpansionSites: expansionSites,
            LocalProductionSites: localProduction,
            LandingArmorReferenceHp: TacticalLandingAccess.ArmorReference(CObjectDef.Instance().armyDefsById.Values),
            RecoveryOptions: recoveryOptions.ToArray());
        context.Previous = Snapshot;
    }

    public void Dispose() => work.Dispose();

    internal static bool RepeatableDraft(CardDef card)
    {
        bool Stable(CardConditionDef condition) => condition is TargetAreaLevelConditionDef
            || condition is CardConditionGroupDef group && group.children.All(Stable);
        return card.round <= 0 && !card.commanderCooldown && card.id != COMMANDER_CARD
            && card.effects.Count == 1 && card.effects[0] is DraftArmyEffectDef draft
            && draft.conditions.All(Stable);
    }

    internal static bool RepeatableStrike(CardDef card) => card.round <= 0 && !card.commanderCooldown
        && card.effects.Count == 1 && card.effects[0] is StrategicStrikeEffectDef;

    private static IEnumerable<TacticalArea> ConstructionSites(TacticalArea[] board, int owner, int alliance,
        int limit, IEnumerable<TacticalArea> regular, Func<TacticalArea, bool> legal)
    {
        // Filter for this particular building before applying the site cap.
        // Full-level cities or incompatible buildings must not hide an upgrade
        // elsewhere merely by occupying the generic high-value candidate slots.
        var front = regular.Where(legal).OrderByDescending(a => a.Neighbors.Count(n => board[n].Owner >= 0
                && board[n].Alliance != alliance))
            .ThenByDescending(a => Math.Max(a.City, a.Industry)).ThenBy(a => a.Id).ToArray();
        var rear = board.Where(a => a.Enabled && !a.Busy && !a.Sea && a.Owner == owner && !a.Neighbors.Any(n =>
                board[n].Owner >= 0 && board[n].Alliance != alliance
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
    internal TacticalUnit PreviewDraft(CardDef card, ArmyDef definition, CArea area, int slot, bool applyBonuses = true,
        CCountry sourceCountry = null)
    {
        var country = sourceCountry ?? this.country;
        var key = (country, card, definition, applyBonuses, area.country, area.info.areaType, area.installationType);
        if (draftTemplates.TryGetValue(key, out var saved))
        {
            DraftTemplateHits++;
            return saved.Slot == slot ? saved : saved with { Slot = slot };
        }
        DraftTemplateBuilds++;
        var unit = CArmy.CreateDraft(definition, country);
        if (applyBonuses) country.ApplyDraftBonuses(unit, card);
        var (attack, defence) = previewCalculator.GetArmyExtraAttackDefence(area, unit);
        defence -= area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL ? 1 : 0;
        var result = new TacticalUnit(-1, slot, Definition(definition), unit.hp, unit.maxHp, unit.movement, unit.active,
            unit.cards, unit.level, attack, defence, IntrinsicRecovery(unit),
            Math.Max(10, country.GetCardPrice(card) + 2d * country.GetCardIndustry(card)) * (1 + unit.level * .2),
            country.AirstrikeRadius(), country.GetWarMedalLevel(AIR_FORCE_MEDAL) > 0 ? 1 : 0,
            Definition(CObjectDef.Instance().GetArmyDef(definition.combat.attack.payloadArmyId)), unit.morale, unit.moraleUpTurn);
        draftTemplates.Add(key, result);
        return result;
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
