namespace WC2.AI;

/// <summary>Main-thread local observation for an executing order. Refresh only the
/// shooter and target stacks; no dice rolls, full-map capture or worker wait.</summary>
internal sealed class TacticalLiveBoard
{
    private readonly CGameManager manager;
    private readonly CScene scene;
    private readonly Dictionary<long, CArmy> bindings;
    private readonly Dictionary<CArmy, long> keys;
    private readonly Dictionary<long, TacticalUnit> templates;
    private readonly Dictionary<long, int> positions = new();
    private readonly Dictionary<ForecastState, CombatForecast> forecasts = new();
    private long forecastRevision = -1;
    private readonly CFight calculator = new();
    private TacticalSnapshot board;
    private long landObservationRevision = -1;
    private TacticalSnapshot landObservation;
    internal int ForecastComputations
    {
        get; private set;
    }
    internal int ForecastCacheHits
    {
        get; private set;
    }
    internal int FullLocationScans
    {
        get; private set;
    }
    internal int ImpactChecks
    {
        get; private set;
    }

    private readonly record struct ArmyState(CArmy Army, ArmyDef Definition, int Hp, int MaxHp,
        int Movement, bool Active, int Cards, int Level, int Morale, int MoraleTurns)
    {
        internal static ArmyState Read(CArmy army) => new(army, army.basicAbilities, army.hp, army.maxHp,
            army.movement, army.active, army.cards, army.level, army.morale, army.moraleUpTurn);
    }
    private readonly record struct ForecastState(int Source, int Slot, int Target, CCountry DefenderCountry,
        INSTALLATION_TYPE SourceInstallation, INSTALLATION_TYPE TargetInstallation,
        AREA_TYPE SourceType, AREA_TYPE TargetType, ArmyState Attacker, ArmyState Defender);

    internal TacticalLiveBoard(CGameManager manager, CScene scene, TacticalSnapshot snapshot,
        Dictionary<long, CArmy> bindings)
    {
        this.manager = manager;
        this.scene = scene;
        this.bindings = new(bindings);
        keys = bindings.ToDictionary(p => p.Value, p => p.Key);
        templates = snapshot.Areas.SelectMany(a => a.Units).ToDictionary(u => u.Key);
        board = snapshot with
        {
            Areas = (TacticalArea[])snapshot.Areas.Clone(),
            CampaignState = manager.allCountry.ElementAtOrDefault(snapshot.Country)?.AiCampaign ?? snapshot.CampaignState
        };
    }

    internal CArmy Unit(long key) => bindings.GetValueOrDefault(key);

    internal bool IsLandingDeparture(int area, CArmy unit = null, int objective = -1)
        => board.LandingRegion?.ClusterAt(area) is { } cluster && cluster.DepartureLand.Contains(area)
            && TacticalLandingAccess.Resolve(ObserveLand()).Departure?.Normal(area, unit?.basicAbilities.movement ?? -1) == true
            && (objective < 0 || TacticalLandingAccess.Resolve(ObserveLand()).Departure.NormalTarget(area, objective));

    internal bool AllowsVoyageMove(int source, int destination, long key)
    {
        if (!board.AdaptivePlanning || !scene.GetArea(destination).info.sea || Unit(key)?.IsNavy() == true)
            return true;
        if (!Refresh(source) || !Refresh(destination))
            return false;
        var actor = board.Areas[source].Units.FirstOrDefault(u => u.Key == key);
        if (actor == null)
            return false;
        var touched = new HashSet<int>();
        bool escorted = board.Areas[destination].Owner == board.Country
            && board.Areas[destination].Units.Any(u => u.Hp > 0 && u.Definition.IsNavy());
        if (!escorted)
        {
            var query = new TacticalRules(board, CancellationToken.None);
            touched.UnionWith(query.Distances(destination, board.Policy.OccupationThreatRadius, coastalRings: true).Select(p => p.Id));
        }
        // Offshore passengers cannot use land-based support. A present escort
        // also bypasses the unescorted-risk query, so neither case needs far
        // bridgehead stacks to be refreshed on the main thread.
        if (!board.Areas[source].Sea && TacticalAmphibiousRoles.FireSupport(actor))
            foreach (var objective in (board.Campaign?.State ?? board.CampaignState)?.Operations ?? [])
                if (objective.Kind is AiOperationKind.Landing or AiOperationKind.Foothold or AiOperationKind.BridgeheadExpansion)
                    foreach (int id in (objective.ExpansionRing ?? []).Append(objective.Target))
                        if (id >= 0 && id < board.Areas.Length)
                        {
                            touched.Add(id);
                            touched.UnionWith(board.Areas[id].Neighbors);
                        }
        touched.Remove(source);
        touched.Remove(destination);
        foreach (int id in touched)
            if (!Refresh(id))
                return false;
        var owner = scene.GetArea(source).country;
        var observed = board with
        {
            Money = owner?.money ?? 0,
            Industry = owner?.industry ?? 0
        };
        return new TacticalVoyagePreferences(observed, CancellationToken.None).CanMove(actor, source, destination);
    }

    internal bool AllowsMaritimePurchase(TacticalCard card, CCountry owner)
    {
        if (!board.AdaptivePlanning || !(card.Buff == (int)CARRIER || card.Deployment != null
            || card.Recruit?.Definition.IsNavy() == true))
            return true;
        int target = board.Campaign?.LandingGoal
            ?? board.CampaignState?.Operations.FirstOrDefault(o => o.Kind == AiOperationKind.Landing)?.Target ?? -1;
        return (board.MaritimeFunding ?? new(0, 0, false)).CanPrepare(
            board with
            {
                Money = owner.money,
                Industry = owner.industry
            }, card.Money, card.Industry, target,
            preserveSeed: card.Buff == (int)CARRIER);
    }

    internal bool AllowsLandingSpace(int source, int target, long key, CCountry owner)
    {
        if (!Refresh(source) || !Refresh(target))
            return false;
        if (!TacticalLandingBatches.CanLeaveSea(board, board.Areas[source], key))
            return false;
        var observed = board with
        {
            Money = owner.money,
            Industry = owner.industry
        };
        int reserve = TacticalLandingBatches.ReservedSlots(observed, observed.Areas[target]);
        if (reserve == 0 && board.Policy.LandingRecruitmentSlots > 0 && scene.GetArea(target).country == owner)
            foreach (var card in CObjectDef.Instance().GetCardDefs(owner))
                if (card.effects.Count == 1 && card.effects[0] is DraftArmyEffectDef draft
                    && CObjectDef.Instance().GetArmyDef(draft.armyTypeId)?.IsNavy() == false
                    && owner.CanBuyCard(card) && owner.CheckCardTargetArea(card, target))
                {
                    reserve = board.Policy.LandingRecruitmentSlots;
                    break;
                }
        return scene.GetArea(target).armyCount < AREA_RENDER_ARMY_LIMIT - reserve;
    }

    /// <summary>Only a marked road-obstruction bypass may override the ordinary
    /// local land-objective veto. Refresh HP/ownership without a combat capture,
    /// RNG, or hypothetical unit bonuses, then reuse the same strategic query.</summary>
    internal bool AllowsLandingBypass(int target, int source = -1)
    {
        if (target < 0 || target >= scene.areaList.Count)
            return false;
        var observed = ObserveLand();
        return TacticalLandingAccess.BypassTarget(observed, target, source) >= 0;
    }

    private TacticalSnapshot ObserveLand()
    {
        if (landObservation != null && landObservationRevision == manager.ActionRevision) return landObservation;
        var areas = (TacticalArea[])board.Areas.Clone();
        for (int id = 0; id < areas.Length; id++)
        {
            var live = scene.GetArea(id);
            var old = areas[id];
            if (live.info.sea)
                continue;
            int owner = live.country == null ? -1 : manager.allCountry.IndexOf(live.country);
            int hp = Enumerable.Range(0, live.armyCount).Sum(i => Math.Max(0, live.GetArmy(i).hp));
            areas[id] = old with
            {
                Owner = owner,
                Alliance = live.country?.alliance ?? -1,
                Enabled = live.info.enable,
                Spectator = live.country?.IsSpectator == true,
                Units = hp <= 0 ? [] : [new(-1, 0, null, hp, hp, 0, false, 0, 0, 0, 0, 0, 0, 0, 0)]
            };
        }
        var observed = board with
        {
            Areas = areas
        };
        var access = TacticalLandingAccess.Resolve(observed);
        board = board with
        {
            LandingAccess = access
        };
        landObservationRevision = manager.ActionRevision;
        return landObservation = observed with { LandingAccess = access };
    }

    internal bool AllowsCoverDeparture(IReadOnlyList<TacticalCommand> commands)
    {
        if (commands.Count == 0 || commands[0].Action is not (AiAction.Move or AiAction.Attack))
            return true;
        var current = commands[0];
        if (!Locate(current.UnitKey, current.Source, out int actualSource, out _))
            return false;
        // Combat may have advanced this unit since the sequence was planned.
        // Always check the stack it is actually leaving, not its old source.
        if (actualSource != current.Source)
            commands = new[] { current with { Source = actualSource } }.Concat(commands.Skip(1)).ToArray();
        var touched = new HashSet<int>();
        foreach (var command in commands.Take(1).Where(c => c.Action is AiAction.Move or AiAction.Attack))
        {
            if (!Locate(command.UnitKey, command.Source, out int source, out _))
                continue;
            var area = scene.GetArea(source);
            if (area.info.sea || area.armyCount < 2)
                continue;
            if (!Enumerable.Range(0, area.armyCount).Select(area.GetArmy).Any(u => u.hp > 0
                && u.hp < board.Policy.ProtectionAbsoluteCoverHp
                && !CombatCounterRules.ContainsDistance(u.basicAbilities.combat.counter.range, 0, area.country?.AirstrikeRadius() ?? 0)))
                continue;
            foreach (int id in new TacticalRules(board, CancellationToken.None).Distances(source, 2).Select(p => p.Id))
                touched.Add(id);
            if (command.Action == AiAction.Attack)
                touched.Add(command.Target);
        }
        if (touched.Count == 0)
            return true;
        foreach (int id in touched)
            if (!Refresh(id))
                return false;
        return TacticalCoverGuard.Allows(board, commands, CancellationToken.None);
    }

    internal bool BindProduced(long key, CArmy army, TacticalUnit template, int area = -1)
    {
        if (key >= -1 || army == null || template == null || bindings.ContainsKey(key) || keys.ContainsKey(army)
            || army.basicAbilities.id != template.Definition.id)
            return false;
        bindings.Add(key, army);
        keys.Add(army, key);
        templates.Add(key, template with
        {
            Key = key
        });
        if (area >= 0)
            positions[key] = area;
        return true;
    }

    internal bool Locate(long key, int hint, out int area, out int slot)
    {
        area = slot = -1;
        var unit = Unit(key);
        if (unit == null || unit.hp <= 0)
            return false;
        if (hint >= 0 && hint < scene.areaCount && scene.GetArea(hint).GetArmyIdx(unit) is int index && index >= 0)
        {
            area = hint;
            slot = index;
            positions[key] = area;
            return true;
        }
        if (positions.TryGetValue(key, out int cached) && cached != hint
            && cached >= 0 && cached < scene.areaCount && scene.GetArea(cached).GetArmyIdx(unit) is int cachedSlot && cachedSlot >= 0)
        {
            area = cached;
            slot = cachedSlot;
            return true;
        }
        FullLocationScans++;
        foreach (var candidate in scene.areaList)
            if (candidate.GetArmyIdx(unit) is int found && found >= 0)
            {
                area = candidate.id;
                slot = found;
                positions[key] = area;
                return true;
            }
        return false;
    }

    private bool Refresh(int id)
    {
        var area = scene.GetArea(id);
        var units = new List<TacticalUnit>();
        for (int slot = 0; slot < area.armyCount; slot++)
        {
            var unit = area.GetArmy(slot);
            if (!keys.TryGetValue(unit, out long key) || !templates.TryGetValue(key, out var template))
                return false;
            if (template.Definition.id != unit.basicAbilities.id)
                return false;
            var (attack, defence) = calculator.GetArmyExtraAttackDefence(area, unit);
            defence -= area.installationType is FORT or ENTRENCHMENT || area.info.areaType == CAPITAL ? 1 : 0;
            units.Add(template with
            {
                Slot = slot,
                Hp = unit.hp,
                MaxHp = unit.maxHp,
                Movement = unit.movement,
                Active = unit.active,
                Cards = unit.cards,
                Level = unit.level,
                AttackBonus = attack,
                Defence = defence,
                Morale = unit.morale,
                MoraleTurns = unit.moraleUpTurn
            });
        }
        board.Areas[id] = board.Areas[id] with
        {
            Owner = manager.allCountry.IndexOf(area.country),
            Alliance = area.country?.alliance ?? -1,
            Enabled = area.info.enable,
            Busy = UnitMovementRange.IsBusy(area),
            Sea = area.info.sea,
            Type = area.info.areaType,
            Installation = area.installationType,
            Units = units.ToArray()
        };
        return true;
    }

    internal bool Forecast(TacticalCommand command, CCountry owner, out int source, out int slot, out CombatForecast forecast)
    {
        forecast = default;
        if (!Locate(command.UnitKey, command.Source, out source, out slot))
            return false;
        var unit = Unit(command.UnitKey);
        var target = scene.GetArea(command.Target);
        if (scene.GetArea(source).country != owner || target?.country == null || target.country.IsSpectator
            || target.country.alliance == owner.alliance
            || target.armyCount == 0 || !unit.active || !ActionMovementRules.CanAttack(unit, unit.movement)
            || UnitMovementRange.IsBusy(scene.GetArea(source)) || UnitMovementRange.IsBusy(target))
            return false;
        if (forecastRevision != manager.ActionRevision)
        {
            forecasts.Clear();
            forecastRevision = manager.ActionRevision;
        }
        var origin = scene.GetArea(source);
        var state = new ForecastState(source, slot, command.Target, target.country,
            origin.installationType, target.installationType, origin.info.areaType, target.info.areaType,
            ArmyState.Read(unit), ArmyState.Read(target.GetArmy(0)));
        if (forecasts.TryGetValue(state, out forecast))
        {
            ForecastCacheHits++;
            return true;
        }
        // Cache successes only. Animation completion can make a busy area usable
        // without another revision; stack order and unit stats are in the key.
        if (!scene.CheckAttackable(source, command.Target, slot) || !Refresh(source) || !Refresh(command.Target))
            return false;
        forecast = new TacticalRules(board, CancellationToken.None).Forecast(board.Areas[source], board.Areas[command.Target],
            board.Areas[source].Units[slot], board.Areas[command.Target].Units[0]);
        ForecastComputations++;
        forecasts[state] = forecast;
        return true;
    }

    internal bool TryAttackImpact(TacticalCommand command, out CombatAttackImpact impact)
    {
        impact = default;
        if (!Locate(command.UnitKey, command.Source, out int source, out _)
            || command.Target < 0 || command.Target >= scene.areaCount)
            return false;
        var target = scene.GetArea(command.Target);
        var army = Unit(command.UnitKey);
        if (target.armyCount == 0 || army == null || !army.active || army.movement <= 0)
            return false;
        ImpactChecks++;
        return calculator.TryGetAttackImpact(army, target.GetArmy(0), scene.GetArea(source), target, out impact);
    }

    /// <summary>Shared exchange preference, without a fresh siege search or a
    /// strategic-objective bonus. Forecast has already refreshed these stacks.</summary>
    internal double ExchangeValue(TacticalCommand command, CombatForecast forecast)
    {
        if (!Locate(command.UnitKey, command.Source, out int source, out _))
            return double.NegativeInfinity;
        var actor = board.Areas[source].Units.FirstOrDefault(u => u.Key == command.UnitKey);
        var target = board.Areas[command.Target];
        if (actor == null || target.Units.Length == 0)
            return double.NegativeInfinity;
        return TacticalPreferences.HitValue(board.Policy, target, actor, forecast, default,
            0, 0, false, ActionMovementRules.ExhaustsNormalAttack(target.Installation, actor.Definition.combat.traits));
    }
}
