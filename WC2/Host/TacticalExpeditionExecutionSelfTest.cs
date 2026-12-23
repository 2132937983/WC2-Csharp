using WC2.AI;

namespace WC2;

/// <summary>Exercise prospective capture/airport legality and the resulting
/// real purchase batches, with exact money, ownership and unit-count checks.</summary>
internal static class TacticalExpeditionExecutionSelfTest
{
    internal static int Run()
    {
        var manager = g_GameManager;
        var scene = g_Scene;
        var definitions = CObjectDef.Instance();
        var states = CStateManager.Instance();
        var savedCountries = manager.allCountry.ToArray();
        var savedBelligerents = manager.belligerentCountry.ToArray();
        var savedAreas = scene.areaList.ToArray();
        var savedLinks = scene.adjoin;
        var savedData = scene.areaData;
        var savedCamera = scene.camera;
        var savedBomber = scene.bomber;
        var savedGame = states.GetStatePtr(GAME);
        var savedEffects = ecEffectManager.Instance().effect.ToArray();
        var savedTexts = g_FightTextMgr.existingText.ToArray();
        var savedTabs = definitions.resolvedCardTabVariants[0];
        int savedCount = scene.areaCount, savedCountry = manager.currentCountryIndex, savedTurn = manager.currentTurnNumMinusOne;
        var savedMode = manager.gameMode;
        bool savedHost = manager.localHost, savedAi = manager.AIAction, savedSkip = manager.SkipMode;
        long savedRevision = manager.ActionRevision;
        string savedAssets = AssetsRoot;
        int checks = 0;
        var cardIds = new List<int>();
        var armyIds = new List<int>();
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Expedition execution: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        ArmyDef Army(int id, int hp, bool navy = false)
        {
            var definition = new ArmyDef
            {
                id = id,
                name = "expedition-real-" + id,
                armyType = navy ? "destroyer" : "infantry",
                hp = hp,
                movement = 3,
                minAttack = 4,
                maxAttack = 4,
                isNavy = navy
            };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definitions.armyDefsById.Add(id, definition); armyIds.Add(id);
            return definition;
        }
        CardDef Card(int id, int price, CARD_TYPE type, CardEffectDef effect)
        {
            var card = new CardDef
            {
                id = (CARD_ID)id,
                key = "expedition-" + id,
                price = price,
                tech = 0,
                type = type
            };
            card.effects.Add(effect); definitions.cardDefsById.Add(id, card); cardIds.Add(id);
            return card;
        }
        CCountry Layout(bool port, bool skip, ArmyDef troop)
        {
            manager.allCountry.Clear(); manager.belligerentCountry.Clear();
            var owner = new CCountry
            {
                id = "expedition-own",
                name = "own",
                alliance = 1,
                ai = true,
                money = 1000,
                industry = 500,
                taxRate = 1,
                Ai = new("tactical-v3", new())
            };
            var enemy = new CCountry { id = "expedition-enemy", name = "enemy", alliance = 2, ai = true, taxRate = 1 };
            manager.allCountry.AddRange([owner, enemy]); manager.currentCountryIndex = 0;
            manager.localHost = true; manager.AIAction = true; manager.SkipMode = skip;
            manager.gameMode = CGameManager.MULTIPLAYER;
            scene.areaList.Clear(); scene.areaCount = 4; scene.areaData = null;
            scene.adjoin = new int[68]; scene.camera = new CCamera(); scene.bomber = new CBomber();
            int[][] links = [[1], [0, 2], [1, 3], [2]];
            for (int id = 0; id < links.Length; id++)
            {
                var country = id == 0 ? owner : enemy; country.areaIdList.Add(id);
                scene.areaList.Add(new CArea
                {
                    id = id,
                    country = country,
                    info = new AreaInfo
                    {
                        enable = true,
                        sea = id == 1,
                        areaType = id == 1 ? port ? PORT : NORMAL : LARGE_CITY,
                        armyPos = [id * 100, 0],
                        constructionPos = [id * 100, 0]
                    }
                });
                scene.adjoin[id * 17] = links[id].Length;
                for (int i = 0; i < links[id].Length; i++) scene.adjoin[id * 17 + i + 1] = links[id][i];
            }
            var unit = new CArmy(); unit.Init(troop, owner); unit.active = true;
            scene.GetArea(0).AddArmy(unit, true);
            var defender = new CArmy(); defender.Init(troop, enemy); defender.active = true;
            scene.GetArea(3).AddArmy(defender, true);
            ecEffectManager.Instance().effect.Clear(); g_FightTextMgr.existingText.Clear();
            return owner;
        }
        TacticalCapture Capture(CCountry owner)
        {
            var capture = new TacticalCapture(manager, scene, owner);
            while (!capture.Step()) { }
            return capture;
        }
        int Execute(CCountry owner, TacticalCapture capture, TacticalProposal proposal, float time,
            Action<TacticalOrderBatch> inspect = null, Action<ActionNode> observe = null)
        {
            var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                proposal.Sequence.Commands, followCamera: false);
            int count = 0;
            for (int poll = 0; poll < 10000; poll++)
            {
                var result = batch.Poll(owner);
                if (result?.Pending == true) continue;
                if (result?.Action is not { } action) { inspect?.Invoke(batch); return count; }
                observe?.Invoke(action);
                owner.Action(new CountryAction(action.actionType switch
                {
                    ActionNode.MOVE_NODE => CountryAction.MOVE_ACTION,
                    ActionNode.ATTACK_NODE => CountryAction.ATTACK_ACTION,
                    _ => CountryAction.CARD_ACTION
                }, action.cardId,
                    action.startAreaId, action.targetAreaId, action.armyIndex));
                bool settled = false;
                for (int tick = 0; tick < 2000; tick++)
                {
                    scene.Update(time);
                    if (!scene.IsBombing()) owner.Update(time);
                    if (owner.IsActionFinish() && !scene.IsBombing() && !scene.areaList.Any(UnitMovementRange.IsBusy))
                    { settled = true; break; }
                }
                if (!settled || ++count > 12) throw new InvalidOperationException("Expedition batch failed to settle");
            }
            throw new InvalidOperationException("Expedition batch did not finish");
        }
        try
        {
            AssetsRoot = Path.Combine(AppContext.BaseDirectory, "assets");
            states.RegisterState(new CGameState());
            var troop = Army(992010, 120);
            var navy = Army(992011, 400, navy: true);
            var landScreen = Army(992012, 400);
            var transport = Card(992001, 20, STRATEGY_TYPE_CARD, new UnitBuffEffectDef
            { type = "buff-army", target = BuffArmyTarget.SELECTED, buff = UnitBuffKind.CARRIER });
            var ship = Card(992002, 150, NAVY_TYPE_CARD, new DraftArmyEffectDef { type = "draft-army", armyTypeId = navy.id });
            var build = Card(992003, 20, DEVELOPMENT_TYPE_CARD, new AreaStructureEffectDef
            {
                type = "area-structure",
                slot = AreaStructureSlot.CONSTRUCTION,
                structure = AIRPORT,
                operation = CardEffectOperation.ADJUST,
                levelDelta = 1
            });
            var drop = Card(992004, 40, AIR_FORCE_TYPE_CARD, new AirborneDeployEffectDef
            { type = "airborne-deploy", armyTypeId = troop.id, capture = true });
            var recruit = Card(992005, 10, ARMY_TYPE_CARD, new DraftArmyEffectDef { type = "draft-army", armyTypeId = troop.id });
            var city = Card(992006, 10, DEVELOPMENT_TYPE_CARD, new AreaStructureEffectDef
            {
                type = "area-structure",
                slot = AreaStructureSlot.CONSTRUCTION,
                structure = CITY,
                operation = CardEffectOperation.ADJUST,
                levelDelta = 1
            });
            var landingTroop = Army(992013, 120);
            landingTroop.minAttack = landingTroop.maxAttack = 6;
            landingTroop.movement = 1; landingTroop.combat.movementRestoreAfterKill = 1;
            var retreatGun = Army(992014, 120);
            retreatGun.minAttack = retreatGun.maxAttack = 6;
            retreatGun.combat.attack.range.minRange = retreatGun.combat.attack.range.maxRange = 2000;
            retreatGun.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            var factory = Card(992007, 20, DEVELOPMENT_TYPE_CARD, new AreaStructureEffectDef
            {
                type = "area-structure",
                slot = AreaStructureSlot.CONSTRUCTION,
                structure = INDUSTRY,
                operation = CardEffectOperation.ADJUST,
                levelDelta = 1
            });
            var breakthrough = Army(992015, 200); breakthrough.minAttack = breakthrough.maxAttack = 12;
            var industrialDraft = new DraftArmyEffectDef { type = "draft-army", armyTypeId = breakthrough.id };
            industrialDraft.conditions.Add(new TargetAreaLevelConditionDef
            { kind = AreaLevelKind.INDUSTRY, operation = NumericConditionOperator.GREATER_THAN, value = 0 });
            var industrialRecruit = Card(992008, 30, ARMY_TYPE_CARD, industrialDraft);
            var baselineCards = cardIds.Select(id => (CARD_ID)id).ToList();
            var cityDraftEffect = new DraftArmyEffectDef { type = "draft-army", armyTypeId = breakthrough.id };
            cityDraftEffect.conditions.Add(new TargetAreaLevelConditionDef
            { kind = AreaLevelKind.CITY, operation = NumericConditionOperator.GREATER_THAN, value = 1 });
            var cityRecruit = Card(992009, 30, ARMY_TYPE_CARD, cityDraftEffect);
            var advancedBreakthrough = Army(992016, 300); advancedBreakthrough.minAttack = advancedBreakthrough.maxAttack = 18;
            var advancedDraft = new DraftArmyEffectDef { type = "draft-army", armyTypeId = advancedBreakthrough.id };
            advancedDraft.conditions.Add(new TargetAreaLevelConditionDef
            { kind = AreaLevelKind.INDUSTRY, operation = NumericConditionOperator.GREATER_THAN, value = 1 });
            var advancedRecruit = Card(992017, 50, ARMY_TYPE_CARD, advancedDraft);
            var counterTroop = Army(992020, 1000); counterTroop.minAttack = counterTroop.maxAttack = 100;
            var counterDraft = new DraftArmyEffectDef { type = "draft-army", armyTypeId = counterTroop.id };
            counterDraft.conditions.Add(new TargetAreaLevelConditionDef
            { kind = AreaLevelKind.INDUSTRY, operation = NumericConditionOperator.GREATER_THAN, value = 0 });
            var counterRecruit = Card(992021, 30, ARMY_TYPE_CARD, counterDraft);
            var controlWeakNavy = Army(992030, 120, true); controlWeakNavy.minAttack = controlWeakNavy.maxAttack = 1;
            var controlEnemyNavy = Army(992031, 200, true); controlEnemyNavy.minAttack = controlEnemyNavy.maxAttack = 20;
            var controlStrongNavy = Army(992032, 1600, true); controlStrongNavy.minAttack = controlStrongNavy.maxAttack = 60;
            var controlDraft = Card(992033, 120, NAVY_TYPE_CARD,
                new DraftArmyEffectDef { type = "draft-army", armyTypeId = controlStrongNavy.id });
            var strategyPayload = Army(992050, 100); strategyPayload.minAttack = strategyPayload.maxAttack = 5;
            var strategyStrike = Card(992051, 10, AIR_FORCE_TYPE_CARD, new StrategicStrikeEffectDef
            { type = "strategic-strike", armyTypeId = strategyPayload.id, payload = COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE });
            var conquestArmy = Army(992052, 500); conquestArmy.minAttack = conquestArmy.maxAttack = 40;
            var conquestDefender = Army(992053, 20); conquestDefender.minAttack = conquestDefender.maxAttack = 1;
            var groupHeal = Card(992054, 10, DEVELOPMENT_TYPE_CARD, new ArmyHealthEffectDef
            { type = "buff-army", target = BuffArmyTarget.ALL, packedAmount = 0x8064 });
            definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
            // v5 must price the opponent's capture -> upgrade -> newborn chain
            // through these same native conditions, not a fabricated cost table.
            var adaptiveOwner = Layout(false, false, troop);
            adaptiveOwner.Ai = new("tactical-v5", new());
            var adaptiveEnemy = manager.allCountry[1];
            adaptiveEnemy.money = 100; adaptiveEnemy.industry = 40;
            scene.GetArea(0).info.constructionType = CITY;
            scene.GetArea(0).info.constructionLevel = 1;
            definitions.resolvedCardTabVariants[0] = [[city.id, cityRecruit.id], [], [], [], []];
            using (var capture = Capture(adaptiveOwner))
            {
                var preview = capture.Snapshot.EnemyProduction.Single(p => p.Country == 1 && p.Area == 0);
                Check(capture.Snapshot.AdaptivePlanning && capture.Snapshot.Countries[1].Money == 100
                    && preview.Options.Options.Any(o => o.ProjectedCity == 2 && o.Builds.Count == 1
                        && o.Builds[0].Money == adaptiveEnemy.GetCardPrice(city)
                        && o.Recruits.Choices.Any(c => c.CardId == (int)cityRecruit.id
                            && c.Money == adaptiveEnemy.GetCardPrice(cityRecruit) && c.Recruit.Movement > 0)),
                    "v5 captures real enemy upgrade costs and newborn stats after prospective occupation");
                Check(scene.GetArea(0).country == adaptiveOwner && scene.GetArea(0).armyCount == 1
                    && scene.GetArea(0).info.constructionLevel == 1 && adaptiveEnemy.money == 100
                    && adaptiveEnemy.industry == 40 && adaptiveEnemy.GetCardTimes((int)city.id) == 0,
                    "opponent capability capture does not change live ownership army slots structures money or cooldowns");
            }
            definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
            foreach (var pacing in new[] { (Skip: false, Time: 1 / 60f), (Skip: true, Time: 1f) })
            {
                foreach (var defeat in new[] { DEFEAT_TYPE.LAND, DEFEAT_TYPE.CORE })
                {
                    var conqueror = Layout(false, pacing.Skip, conquestArmy);
                    conqueror.Ai = new("tactical-v5", new());
                    var loser = manager.allCountry[1]; loser.defeatType = defeat;
                    scene.GetArea(2).info.areaType = NORMAL;
                    if (defeat == DEFEAT_TYPE.LAND) { loser.RemoveArea(2); scene.GetArea(2).country = null; }
                    scene.adjoin[0] = 2; scene.adjoin[1] = 1; scene.adjoin[2] = 3;
                    scene.adjoin[3 * 17] = 2; scene.adjoin[3 * 17 + 1] = 0; scene.adjoin[3 * 17 + 2] = 2;
                    scene.GetArea(3).ClearAllArmy();
                    for (int index = 0; index < 2; index++)
                    {
                        var unit = new CArmy(); unit.Init(conquestDefender, loser); unit.active = true;
                        scene.GetArea(3).AddArmy(unit, false);
                    }
                    var remoteShip = new CArmy(); remoteShip.Init(controlWeakNavy, loser); remoteShip.active = true;
                    scene.GetArea(1).AddArmy(remoteShip, false);
                    definitions.resolvedCardTabVariants[0] = [[], [], [], [], []];
                    for (int shot = 0; shot < 2; shot++)
                    {
                        using var conquestCapture = Capture(conqueror);
                        var unit = conquestCapture.Snapshot.Areas[0].Units[0];
                        var proposal = new TacticalProposal(AiAction.Attack, 0, 3, 0, unit.Key, 1, "native conquest sequence",
                            Sequence: new([new(AiAction.Attack, 0, 3, unit.Key)]));
                        Check(Execute(conqueror, conquestCapture, proposal, pacing.Time) == 1,
                            $"skip={pacing.Skip}, {defeat}, shot={shot}: conquest uses exactly one native attack per defender");
                        if (shot == 0) Check(scene.GetArea(3).armyCount == 1 && scene.GetArea(1).armyCount == 1,
                            $"skip={pacing.Skip}, {defeat}: the first real defender death does not defeat its country or erase the navy");
                    }
                    Check(scene.GetArea(3).country == conqueror && scene.GetArea(1).armyCount == 0 && scene.GetArea(1).country == null
                        && (defeat != DEFEAT_TYPE.CORE || scene.GetArea(2).country == conqueror),
                        $"skip={pacing.Skip}, {defeat}: real final occupation matches predicted navy removal and territory settlement");
                }
                foreach (bool earlyKill in new[] { false, true })
                {
                    var strategyOwner = Layout(false, pacing.Skip, troop);
                    strategyOwner.Ai = new("tactical-v5", new());
                    scene.GetArea(0).info.constructionType = AIRPORT;
                    scene.GetArea(0).info.constructionLevel = 1;
                    scene.GetArea(3).info.armyPos[0] = 200;
                    var targetUnit = scene.GetArea(3).GetArmy(0);
                    targetUnit.hp = earlyKill ? 20 : 120;
                    int expectedHp = targetUnit.hp;
                    definitions.resolvedCardTabVariants[0] = [[strategyStrike.id], [], [], [], []];
                    using var strategyCapture = Capture(strategyOwner);
                    var option = strategyCapture.Snapshot.Cards.First(c => c.Id == (int)strategyStrike.id);
                    int money = strategyOwner.money;
                    var proposal = new TacticalProposal(AiAction.Card, 3, 3, 0, -1, 0, "verified strategic attack sequence", option,
                        Sequence: new([new(AiAction.Card, 3, 3, -1, Card: option), new(AiAction.Card, 3, 3, -1, Card: option)]));
                    int executed = Execute(strategyOwner, strategyCapture, proposal, pacing.Time);
                    int attacks = earlyKill ? 1 : 2;
                    Check(executed == attacks && strategyOwner.money == money - attacks * option.Money
                        && (earlyKill ? scene.GetArea(3).armyCount == 0 : targetUnit.hp == expectedHp - 50),
                        $"skip={pacing.Skip}, earlyKill={earlyKill}: strategic attack sequences pay and damage exactly once per executed shot and retire obsolete shots");
                }
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
                var navalOwner = Layout(true, pacing.Skip, troop);
                navalOwner.Ai = new("tactical-v5", new() { SeaControlPlanningNodes = 65536 });
                navalOwner.AiCampaign = new() { Operations = [new(AiOperationKind.Landing, 0, 3, 0, 0, 10, 0)] };
                manager.allCountry[1].RemoveArea(1); navalOwner.AddArea(1); scene.GetArea(1).country = navalOwner;
                scene.GetArea(2).info.sea = true;
                scene.GetArea(2).info.areaType = NORMAL;
                var coastalArmy = scene.GetArea(0).GetArmy(0); coastalArmy.AddCard(CARRIER);
                var spareArmy = new CArmy(); spareArmy.Init(troop, navalOwner); spareArmy.active = true; spareArmy.AddCard(CARRIER);
                scene.GetArea(0).AddArmy(spareArmy, true);
                var weakNavy = new CArmy(); weakNavy.Init(controlWeakNavy, navalOwner); weakNavy.active = true;
                scene.GetArea(1).AddArmy(weakNavy, true);
                var hostileNavy = new CArmy(); hostileNavy.Init(controlEnemyNavy, manager.allCountry[1]); hostileNavy.active = true;
                scene.GetArea(2).AddArmy(hostileNavy, true);
                definitions.resolvedCardTabVariants[0] = [[controlDraft.id], [], [], [], []];
                int navalCost = navalOwner.GetCardPrice(controlDraft), navalIndustry = navalOwner.GetCardIndustry(controlDraft);
                using (var navalCapture = Capture(navalOwner))
                {
                    var planning = TacticalLongTermPlanning.Prepare(navalCapture.Snapshot, CancellationToken.None);
                    Check(planning.Campaign.LandingGoal == 3 && !planning.Campaign.SeaControl.LandingReady,
                        $"skip={pacing.Skip}: real naval inferiority defers an otherwise valid persistent landing");
                    var draftNavy = TacticalSeaControlPlanner.Plan(planning, new(), CancellationToken.None).First(p => p.Card?.Id == (int)controlDraft.id);
                    Check(Execute(navalOwner, navalCapture, draftNavy, pacing.Time) == 1
                        && navalOwner.money == 1000 - navalCost && navalOwner.industry == 500 - navalIndustry
                        && scene.GetArea(1).armyCount == 2 && navalOwner.GetCardTimes((int)controlDraft.id) == 1,
                        $"skip={pacing.Skip}: a real matchup-selected fleet reinforcement pays native prices exactly once");
                }
                using (var navalCapture = Capture(navalOwner))
                {
                    var planning = TacticalLongTermPlanning.Prepare(navalCapture.Snapshot, CancellationToken.None);
                    Check(planning.Campaign.SeaControl.LandingReady,
                        $"skip={pacing.Skip}: only the actually spawned navy releases the naval superiority requirement");
                    var attackNavy = TacticalSeaControlPlanner.Plan(planning, new(), CancellationToken.None)
                        .First(p => p.Action == AiAction.Attack && p.Target == 2);
                    Check(Execute(navalOwner, navalCapture, attackNavy, pacing.Time) == 1 && hostileNavy.hp <= 0
                        && navalOwner.money == 1000 - navalCost && scene.GetArea(0).armyCount == 2,
                        $"skip={pacing.Skip}: assigned naval fire uses the normal battle pipeline while invasion troops remain ashore");
                }
                using (var navalCapture = Capture(navalOwner))
                {
                    var planning = TacticalLongTermPlanning.Prepare(navalCapture.Snapshot, CancellationToken.None);
                    planning = planning with { GarrisonReserved = [planning.Areas[0].Units.Last().Key] };
                    var departure = TacticalMaritimeOffensive.Plan(new(planning, CancellationToken.None), new double[4], new());
                    departure = planning.Campaign.SeaControl.Protect(departure);
                    Check(departure != null && departure.Sequence.Commands.Any(c => c.Embarkation && c.RequiresEmbarkEscort)
                        && planning.Campaign.Allows(departure) && Execute(navalOwner, navalCapture, departure, pacing.Time) == 1
                        && scene.GetArea(0).armyCount == 1 && scene.GetArea(1).armyCount == 2,
                        $"skip={pacing.Skip}: invasion embarks straight into existing naval cover after control is adequate");
                }
                var departureSpare = new CArmy(); departureSpare.Init(troop, navalOwner);
                departureSpare.active = true; departureSpare.AddCard(CARRIER); scene.GetArea(0).AddArmy(departureSpare, true);
                using (var navalCapture = Capture(navalOwner))
                {
                    var army = scene.GetArea(0).GetArmy(0);
                    long key = navalCapture.Bindings.Single(p => ReferenceEquals(p.Value, army)).Key;
                    var departure = new TacticalProposal(AiAction.Move, 0, 1, 0, key, 100, "promised escort departure", Destination: 1,
                        Sequence: new([new(AiAction.Move, 0, 1, key, 1, Embarkation: true, RequiresEmbarkEscort: true)]));
                    foreach (var navyUnit in Enumerable.Range(0, scene.GetArea(1).armyCount).Select(scene.GetArea(1).GetArmy).Where(u => u.IsNavy()).ToArray())
                        scene.GetArea(1).RemoveArmy(navyUnit);
                    Check(Execute(navalOwner, navalCapture, departure, pacing.Time) == 0 && scene.GetArea(0).armyCount == 2,
                        $"skip={pacing.Skip}: missing promised naval cover cancels live embarkation instead of stranding a passenger offshore");
                }
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
                foreach (int required in new[] { 2, 3 })
                foreach (bool cutReserve in new[] { false, true })
                {
                    var stagedOwner = Layout(false, pacing.Skip, troop);
                    stagedOwner.Ai = new("tactical-v5", new());
                    scene.adjoin[0] = 1; scene.adjoin[1] = 3;
                    scene.adjoin[3 * 17] = 1; scene.adjoin[3 * 17 + 1] = 0;
                    scene.GetArea(3).GetArmy(0).hp = 1;
                    for (int index = 1; index < required; index++)
                    {
                        var nextDefender = new CArmy(); nextDefender.Init(troop, manager.allCountry[1]); nextDefender.hp = 1;
                        scene.GetArea(3).AddArmy(nextDefender, true);
                    }
                    using (var capture = Capture(stagedOwner))
                    {
                        var preview = capture.PreviewDraft(recruit, troop, scene.GetArea(0), 1);
                        var planned = Enumerable.Range(0, 3).Select(i => preview with { Key = -5000 + i }).ToArray();
                        var purchase = new TacticalCard((int)recruit.id, 0, 0, -1, AiSpend.Reinforcement,
                            stagedOwner.GetCardPrice(recruit), stagedOwner.GetCardIndustry(recruit), troop.id, 100, -1, 0,
                            NO_CONSTRUCTION, NO_INSTALLATION, Recruit: preview);
                        var shots = planned.Select(u => new TacticalCommand(AiAction.Attack, 0, 3, u.Key)).ToArray();
                        var proposal = new TacticalProposal(AiAction.Card, 0, 0, 0, -1, 100, "staged production probe", purchase,
                            Sequence: TacticalCombatPlanner.RecruitmentOrders([purchase, purchase, purchase], planned, shots, 2),
                            CombatFunding: new("native-staged", 3, 2));
                        var smaller = proposal with { Score = 50, Reason = "independent two-recruit probe",
                            Sequence = TacticalCombatPlanner.RecruitmentOrders([purchase, purchase], planned.Take(2).ToArray(), shots.Take(2).ToArray(), 2),
                            CombatFunding = new("native-staged", 2, 2) };
                        var funding = TacticalBudgetAllocation.Resolve(capture.Snapshot with { CompetingBudgets = true,
                            Money = cutReserve ? purchase.Money * 2 : 1000,
                            Policy = capture.Snapshot.Policy with { EmergencyReserveFraction = 0 } },
                            new(), [proposal, smaller], CancellationToken.None);
                        Check(funding.Grants.Any(g => g.Request.Purpose == TacticalFundingPurpose.CombatContingency) != cutReserve
                            && stagedOwner.money == 1000,
                            $"skip={pacing.Skip}, cut={cutReserve}: real execution receives the common budget's conditional decision without charging a reservation");
                        proposal = funding.Proposals.Single();
                        int actions = Execute(stagedOwner, capture, proposal, pacing.Time);
                        int used = cutReserve ? 2 : required;
                        Check(actions == used * 2 && stagedOwner.GetCardTimes((int)recruit.id) == used
                            && stagedOwner.money == 1000 - used * purchase.Money
                            && (scene.GetArea(3).country == stagedOwner) == (used >= required),
                            $"skip={pacing.Skip}, cut={cutReserve}: staged plan uses {used} real recruits, never buys a denied continuation, and releases an unneeded funded fallback");
                    }
                }
                var deterministicOwner = Layout(false, pacing.Skip, troop);
                deterministicOwner.Ai = new("tactical-v5", new());
                scene.adjoin[0] = 2; scene.adjoin[1] = 2; scene.adjoin[2] = 3;
                scene.adjoin[3 * 17] = 2; scene.adjoin[3 * 17 + 1] = 0; scene.adjoin[3 * 17 + 2] = 2;
                scene.GetArea(0).info.areaType = NORMAL;
                scene.GetArea(3).GetArmy(0).hp = 100;
                int previousRestore = troop.combat.movementRestoreAfterKill;
                troop.combat.movementRestoreAfterKill = 1;
                try
                {
                    using var deterministicCapture = Capture(deterministicOwner);
                    long actorKey = deterministicCapture.Snapshot.Areas[0].Units[0].Key;
                    var weakShot = new TacticalCommand(AiAction.Attack, 0, 3, actorKey, ExpectedCounter: 50);
                    var impactProbe = new TacticalLiveBoard(manager, scene, deterministicCapture.Snapshot, deterministicCapture.Bindings);
                    Check(impactProbe.TryAttackImpact(weakShot, out var weakImpact)
                        && !weakImpact.CouldKill && !weakImpact.CouldLowerDice && impactProbe.ForecastComputations == 0,
                        "a non-free shot below every relevant HP boundary is rejected by the pure damage upper bound");
                    var cityPurchase = new TacticalCard((int)city.id, 0, 0, -1, AiSpend.Construction,
                        deterministicOwner.GetCardPrice(city), deterministicOwner.GetCardIndustry(city), -1, 0, -1, 0,
                        CITY, NO_INSTALLATION);
                    var cityStep = new TacticalCommand(AiAction.Card, 0, 0, -1, Card: cityPurchase);
                    var deterministicPlan = new TacticalProposal(AiAction.Card, 0, 0, 0, -1, 100, "deterministic prefix with uncertain attack", cityPurchase,
                        Sequence: new([cityStep, cityStep, cityStep, weakShot, new(AiAction.Move, 0, 2, actorKey, 2)]));
                    int reviewCount = -1, forecastCount = -1;
                    int actualSteps = Execute(deterministicOwner, deterministicCapture, deterministicPlan, pacing.Time,
                        completed => { reviewCount = completed.OutcomeReviewCount; forecastCount = completed.LiveForecastComputations; });
                    Check(actualSteps == 5 && reviewCount == 2 && forecastCount == 1
                        && deterministicOwner.GetCardTimes((int)city.id) == 3 && scene.GetArea(2).country == deterministicOwner,
                        $"skip={pacing.Skip}: three deterministic builds and a move do not reopen the plan; only the random attack does");
                }
                finally { troop.combat.movementRestoreAfterKill = previousRestore; }
                // A lucky free shot can make an ordinary counter-receiving
                // attack worthwhile before it can finish. Keep the unused
                // free shot as fallback and preserve its other-target order.
                foreach (int scenario in new[] { 0, 1, 2, 3 })
                {
                    var freeGun = Army(992100 + (pacing.Skip ? 10 : 0) + scenario, 140);
                    freeGun.minAttack = scenario == 1 ? 1 : scenario == 3 ? 8 : 4;
                    freeGun.maxAttack = scenario == 1 ? 1 : 8;
                    freeGun.combat.attack.range.maxRange = 2000;
                    freeGun.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
                    var handoffOwner = Layout(false, pacing.Skip, freeGun);
                    handoffOwner.Ai = new("tactical-v5", new());
                    var handoffEnemy = manager.allCountry[1];
                    var ordinary = Army(992120 + (pacing.Skip ? 10 : 0) + scenario, 200);
                    ordinary.minAttack = ordinary.maxAttack = 10;
                    var defenderDef = Army(992140 + (pacing.Skip ? 10 : 0) + scenario, 200);
                    defenderDef.minAttack = defenderDef.maxAttack = scenario == 2 ? 20 : 3;
                    handoffOwner.areaIdList.Clear(); handoffEnemy.areaIdList.Clear();
                    int[][] handoffLinks = [[1], [0, 2, 3], [1, 3], [1, 2]];
                    for (int id = 0; id < 4; id++)
                    {
                        var area = scene.GetArea(id);
                        area.ClearAllArmy(); area.country = id < 2 ? handoffOwner : handoffEnemy;
                        area.country.areaIdList.Add(id); area.info.sea = false; area.info.areaType = NORMAL;
                        scene.adjoin[id * 17] = handoffLinks[id].Length;
                        for (int edge = 0; edge < handoffLinks[id].Length; edge++)
                            scene.adjoin[id * 17 + edge + 1] = handoffLinks[id][edge];
                    }
                    CArmy Add(int area, ArmyDef definition, int hp)
                    {
                        var unit = new CArmy(); unit.Init(definition, scene.GetArea(area).country);
                        unit.hp = hp; unit.active = true; scene.GetArea(area).AddArmy(unit, true); return unit;
                    }
                    var freeArmy = Add(0, freeGun, 140);
                    Add(1, ordinary, 200);
                    var mainDefender = Add(2, defenderDef, 135);
                    Add(3, defenderDef, 1);
                    int seed = 1;
                    for (; seed < 10000; seed++)
                    {
                        SetRandSeed(seed);
                        int damage = 0;
                        for (int die = 0; die < 5; die++) damage += GetRand() % 5 + 4;
                        if (damage >= 35) break;
                    }
                    using var handoffCapture = Capture(handoffOwner);
                    long freeKey = handoffCapture.Snapshot.Areas[0].Units[0].Key;
                    long ordinaryKey = handoffCapture.Snapshot.Areas[1].Units[0].Key;
                    var freeShot = new TacticalCommand(AiAction.Attack, 0, 2, freeKey);
                    var ordinaryShot = new TacticalCommand(AiAction.Attack, 1, 2, ordinaryKey,
                        ExpectedCounter: scenario == 2 ? 100 : 15);
                    var probe = new TacticalLiveBoard(manager, scene, handoffCapture.Snapshot, handoffCapture.Bindings);
                    mainDefender.hp = 100;
                    Check(probe.Forecast(ordinaryShot, handoffOwner, out _, out _, out var handoffForecast)
                        && handoffForecast.CanCounter && handoffForecast.KillChance < .8,
                        "suppression handoff candidate receives retaliation and is not a one-shot finisher");
                    mainDefender.hp = 135;
                    SetRandSeed(seed);
                    var trace = new List<int>();
                    var orders = new List<TacticalCommand> { freeShot, freeShot, ordinaryShot };
                    if (scenario != 3) orders.Add(ordinaryShot);
                    orders.Add(new(AiAction.Attack, 0, 3, freeKey));
                    var proposal = new TacticalProposal(AiAction.Attack, 0, 2, 0, freeKey, 100, "suppression handoff",
                        Sequence: new(orders));
                    Execute(handoffOwner, handoffCapture, proposal, pacing.Time,
                        observe: action => { if (action.actionType == ActionNode.ATTACK_NODE) trace.Add(action.startAreaId); });
                    if (scenario == 0)
                        Check(trace.SequenceEqual(new[] { 0, 1, 1, 0 }) && freeArmy.movement == 1
                            && scene.GetArea(2).armyCount == 1 && scene.GetArea(2).country == handoffOwner
                            && scene.GetArea(3).country == handoffOwner,
                            $"skip={pacing.Skip}: a real lucky tier drop advances a non-finisher and saves a free shot for another direction");
                    else if (scenario == 3)
                        Check(trace.SequenceEqual(new[] { 0, 1, 0, 0 }) && mainDefender.hp > 0
                            && scene.GetArea(3).country == handoffOwner,
                            $"skip={pacing.Skip}: an unfinished handoff retains the free fallback and the other-target command");
                    else
                        Check(trace.Count >= 2 && trace[0] == 0 && trace[1] == 0,
                            $"skip={pacing.Skip}: {(scenario == 1 ? "no tier drop" : "an unprofitable counter exchange")} keeps the planned free shots first");
                }
                var fragileDef = Army(992400 + (pacing.Skip ? 1 : 0), 100);
                fragileDef.combat.counter.range.minRange = 1500;
                var shieldDef = Army(992410 + (pacing.Skip ? 1 : 0), 300);
                var protectionOwner = Layout(false, pacing.Skip, fragileDef);
                protectionOwner.Ai = new("tactical-v5", new());
                for (int id = 0; id < 4; id++) { scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL; }
                manager.allCountry[1].RemoveArea(1); protectionOwner.AddArea(1); scene.GetArea(1).country = protectionOwner;
                var fragileArmy = scene.GetArea(0).GetArmy(0); fragileArmy.hp = 30;
                var shieldArmy = new CArmy(); shieldArmy.Init(shieldDef, protectionOwner); shieldArmy.active = true;
                scene.GetArea(0).AddArmy(shieldArmy, true);
                var closeThreat = new CArmy(); closeThreat.Init(shieldDef, manager.allCountry[1]); closeThreat.active = true;
                scene.GetArea(2).AddArmy(closeThreat, true);
                using (var protectionCapture = Capture(protectionOwner))
                {
                    long fragileKey = protectionCapture.Bindings.Single(p => p.Value == fragileArmy).Key;
                    var move = new TacticalProposal(AiAction.Move, 0, 1, 0, fragileKey, 100, "fragile advance", Destination: 1);
                    var group = new TacticalProtectionPlanner(protectionCapture.Snapshot, [30, 40, 0, 0], CancellationToken.None).Coordinate(move);
                    Check(group.Sequence?.Commands.Count == 3 && Execute(protectionOwner, protectionCapture, group, pacing.Time) == 2
                        && scene.GetArea(0).armyCount == 0 && scene.GetArea(1).armyCount == 2 && scene.GetArea(1).GetArmy(0) == shieldArmy
                        && fragileArmy.movement == 2 && shieldArmy.movement == 2 && protectionOwner.money == 1000,
                        $"skip={pacing.Skip}: the real custom fragile unit and durable screen move together, retain exact AP and leave cover on top");
                }
                var reliefOwner = Layout(false, pacing.Skip, fragileDef);
                reliefOwner.Ai = new("tactical-v5", new());
                for (int id = 0; id < 4; id++) { scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL; }
                manager.allCountry[1].RemoveArea(1); reliefOwner.AddArea(1); scene.GetArea(1).country = reliefOwner;
                var waitingGun = scene.GetArea(0).GetArmy(0); waitingGun.hp = 30;
                var departingScreen = new CArmy(); departingScreen.Init(shieldDef, reliefOwner); departingScreen.active = true;
                scene.GetArea(0).AddArmy(departingScreen, true);
                var reliefThreat = new CArmy(); reliefThreat.Init(shieldDef, manager.allCountry[1]); reliefThreat.active = true;
                scene.GetArea(2).AddArmy(reliefThreat, true);
                using (var reliefCapture = Capture(reliefOwner))
                {
                    long screenKey = reliefCapture.Bindings.Single(p => p.Value == departingScreen).Key;
                    var original = new TacticalProposal(AiAction.Move, 0, 1, scene.GetArea(0).GetArmyIdx(departingScreen), screenKey,
                        200, "release strong screen", Destination: 1);
                    var replacement = new TacticalCoverReliefPlanner(reliefCapture.Snapshot, new(), CancellationToken.None).Relieve(original);
                    Check(replacement.Action == AiAction.Card && replacement.Sequence.Commands[0].Card.Recruit != null,
                        $"skip={pacing.Skip}: native capture supplies a real affordable cover replacement before departure");
                    reliefOwner.money = 0;
                    Check(Execute(reliefOwner, reliefCapture, replacement, pacing.Time) == 0
                        && scene.GetArea(0).GetArmyIdx(departingScreen) >= 0,
                        $"skip={pacing.Skip}: losing replacement funds cancels the chain without moving the previous screen");
                    reliefOwner.money = 1000;
                    int price = replacement.Card.Money;
                    Check(Execute(reliefOwner, reliefCapture, replacement, pacing.Time) == 2
                        && scene.GetArea(0).armyCount == 2 && scene.GetArea(0).GetArmyIdx(waitingGun) >= 0
                        && scene.GetArea(0).GetArmy(0) != waitingGun && scene.GetArea(1).GetArmyIdx(departingScreen) >= 0
                        && reliefOwner.money == 1000 - price,
                        $"skip={pacing.Skip}: actual paid replacement arrives and covers the gun before the old screen moves, charged exactly once");
                }
                var orderedOwner = Layout(false, pacing.Skip, fragileDef);
                orderedOwner.Ai = new("tactical-v5", new());
                for (int id = 0; id < 4; id++) { scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL; }
                manager.allCountry[1].RemoveArea(1); orderedOwner.AddArea(1); scene.GetArea(1).country = orderedOwner;
                var orderedGun = scene.GetArea(0).GetArmy(0); orderedGun.hp = 30;
                var earlyScreen = new CArmy(); earlyScreen.Init(troop, orderedOwner); earlyScreen.active = true;
                var lastScreen = new CArmy(); lastScreen.Init(shieldDef, orderedOwner); lastScreen.active = true;
                scene.GetArea(0).AddArmy(earlyScreen, true); scene.GetArea(0).AddArmy(lastScreen, true);
                var distantThreat = Army(992430 + (pacing.Skip ? 1 : 0), 200);
                distantThreat.combat.attack.range.maxRange = 2000;
                var rangedEnemy = new CArmy(); rangedEnemy.Init(distantThreat, manager.allCountry[1]); rangedEnemy.active = true;
                scene.GetArea(2).AddArmy(rangedEnemy, true);
                using (var orderedCapture = Capture(orderedOwner))
                {
                    long earlyKey = orderedCapture.Bindings.Single(p => p.Value == earlyScreen).Key;
                    long lastKey = orderedCapture.Bindings.Single(p => p.Value == lastScreen).Key;
                    var sequence = new TacticalProposal(AiAction.Move, 0, 1, scene.GetArea(0).GetArmyIdx(earlyScreen), earlyKey,
                        200, "two screens leave in order", Destination: 1,
                        Sequence: new([new(AiAction.Move, 0, 1, earlyKey, 1), new(AiAction.Move, 0, 1, lastKey, 1)]));
                    Check(new TacticalCoverReliefPlanner(orderedCapture.Snapshot, new(), CancellationToken.None).Relieve(sequence) == sequence
                        && Execute(orderedOwner, orderedCapture, sequence, pacing.Time) == 1
                        && scene.GetArea(1).GetArmyIdx(earlyScreen) >= 0 && scene.GetArea(0).GetArmyIdx(lastScreen) >= 0
                        && orderedOwner.money == 1000,
                        $"skip={pacing.Skip}: earlier screens move without a premature replacement purchase; only the actual last departure stops for reassessment");
                }
                using (var lastCapture = Capture(orderedOwner))
                {
                    long lastKey = lastCapture.Bindings.Single(p => p.Value == lastScreen).Key;
                    var sequence = new TacticalProposal(AiAction.Move, 0, 1, scene.GetArea(0).GetArmyIdx(lastScreen), lastKey,
                        200, "last screen leaves", Destination: 1);
                    var relief = new TacticalCoverReliefPlanner(lastCapture.Snapshot, new(), CancellationToken.None).Relieve(sequence);
                    Check(relief.Action == AiAction.Card && Execute(orderedOwner, lastCapture, relief, pacing.Time) == 2
                        && scene.GetArea(1).GetArmyIdx(lastScreen) >= 0 && scene.GetArea(0).armyCount == 2
                        && orderedOwner.money == 1000 - relief.Card.Money,
                        $"skip={pacing.Skip}: after the earlier departure frees space, the last screen gets a real paid replacement and continues without stalling");
                }
                var identityOwner = Layout(false, pacing.Skip, fragileDef);
                identityOwner.Ai = new("tactical-v5", new());
                for (int id = 0; id < 4; id++) { scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL; }
                manager.allCountry[1].RemoveArea(1); identityOwner.AddArea(1); scene.GetArea(1).country = identityOwner;
                var protectedGun = scene.GetArea(0).GetArmy(0); protectedGun.hp = 30;
                var largeGunDef = Army(992440 + (pacing.Skip ? 1 : 0), 100);
                largeGunDef.combat.counter.range.minRange = 1500;
                var largeGun = new CArmy(); largeGun.Init(largeGunDef, identityOwner); largeGun.active = true;
                var smallScreen = new CArmy(); smallScreen.Init(troop, identityOwner); smallScreen.hp = 10; smallScreen.active = true;
                scene.GetArea(0).AddArmy(largeGun, true); scene.GetArea(0).AddArmy(smallScreen, true);
                var identityThreat = new CArmy(); identityThreat.Init(distantThreat, manager.allCountry[1]); identityThreat.active = true;
                scene.GetArea(2).AddArmy(identityThreat, true);
                using (var identityCapture = Capture(identityOwner))
                {
                    long screenKey = identityCapture.Bindings.Single(p => p.Value == smallScreen).Key;
                    var leave = new TacticalProposal(AiAction.Move, 0, 1, scene.GetArea(0).GetArmyIdx(smallScreen), screenKey,
                        200, "only counter-capable unit leaves", Destination: 1,
                        Sequence: new([new(AiAction.Move, 0, 1, screenKey, 1)]));
                    Check(Execute(identityOwner, identityCapture, leave, pacing.Time) == 0
                        && scene.GetArea(0).GetArmyIdx(smallScreen) >= 0 && identityOwner.money == 1000,
                        $"skip={pacing.Skip}: a 100-HP non-counter gun cannot replace the last 10-HP close-counter screen during actual execution");
                }
                var focusOwner = Layout(false, pacing.Skip, fragileDef);
                focusOwner.Ai = new("tactical-v5", new());
                int[][] focusLinks = [[1, 2, 3], [0, 2], [0, 1, 3], [0, 2]];
                for (int id = 0; id < 4; id++)
                {
                    scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL;
                    scene.adjoin[id * 17] = focusLinks[id].Length;
                    for (int edge = 0; edge < focusLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = focusLinks[id][edge];
                }
                manager.allCountry[1].RemoveArea(1); focusOwner.AddArea(1); scene.GetArea(1).country = focusOwner;
                var focusShield = new CArmy(); focusShield.Init(shieldDef, focusOwner); focusShield.active = true;
                scene.GetArea(0).AddArmy(focusShield, true);
                var firstShooter = new CArmy(); firstShooter.Init(troop, focusOwner); firstShooter.active = true;
                scene.GetArea(1).AddArmy(firstShooter, true);
                for (int slot = 0; slot < 2; slot++)
                {
                    var layer = new CArmy(); layer.Init(troop, manager.allCountry[1]); layer.hp = 1;
                    scene.GetArea(2).AddArmy(layer, true);
                }
                using (var focusCapture = Capture(focusOwner))
                {
                    long openerKey = focusCapture.Bindings.Single(p => p.Value == firstShooter).Key;
                    long shieldKey = focusCapture.Bindings.Single(p => p.Value == focusShield).Key;
                    var focus = new TacticalProposal(AiAction.Attack, 1, 2, 0, openerKey, 200, "focus then last-screen harvest",
                        Sequence: new([new(AiAction.Attack, 1, 2, openerKey, ExpectedCounter: 1000, ExpectedDeath: 1),
                            new(AiAction.Attack, 0, 2, shieldKey, ExpectedCounter: 1000, ExpectedDeath: 1)]));
                    Check(Execute(focusOwner, focusCapture, focus, pacing.Time) == 1
                        && scene.GetArea(2).armyCount == 1 && scene.GetArea(0).GetArmyIdx(focusShield) >= 0,
                        $"skip={pacing.Skip}: focus fire removes the first defender, then live revalidation blocks the last screen's automatic occupation while a full-HP gun remains threatened");
                }
                var transitOwner = Layout(false, pacing.Skip, troop);
                transitOwner.Ai = new("tactical-v5", new());
                for (int id = 0; id < 4; id++) { scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL; }
                for (int id = 1; id <= 2; id++) { manager.allCountry[1].RemoveArea(id); transitOwner.AddArea(id); scene.GetArea(id).country = transitOwner; }
                var transitGun = new CArmy(); transitGun.Init(fragileDef, transitOwner); transitGun.active = true;
                scene.GetArea(1).AddArmy(transitGun, true);
                var traveler = scene.GetArea(0).GetArmy(0);
                using (var transitCapture = Capture(transitOwner))
                {
                    long travelerKey = transitCapture.Bindings.Single(p => p.Value == traveler).Key;
                    var transit = new TacticalProposal(AiAction.Move, 0, 1, 0, travelerKey, 200, "route crosses a vulnerable stack", Destination: 2,
                        Sequence: new([new(AiAction.Move, 0, 1, travelerKey, 2)]));
                    Check(Execute(transitOwner, transitCapture, transit, pacing.Time) == 1
                        && scene.GetArea(1).GetArmyIdx(traveler) >= 0 && scene.GetArea(2).armyCount == 0,
                        $"skip={pacing.Skip}: each route hop checks its actual source and cannot strip an intermediate full-HP gun of its only close-counter unit");
                }
                foreach (bool occupied in new[] { false, true })
                {
                    var neutralOwner = Layout(false, pacing.Skip, troop);
                    neutralOwner.Ai = new("tactical-v5", new());
                    manager.allCountry[1].alliance = (int)NEUTRAL;
                    scene.GetArea(0).info.areaType = NORMAL;
                    scene.adjoin[0] = 1; scene.adjoin[1] = 3;
                    scene.adjoin[51] = 1; scene.adjoin[52] = 0;
                    if (occupied) scene.GetArea(3).GetArmy(0).hp = 1;
                    else scene.GetArea(3).ClearAllArmy();
                    using var neutralCapture = Capture(neutralOwner);
                    var neutralPlan = TacticalPlanner.Plan(neutralCapture.Snapshot, new(), CancellationToken.None);
                    var proposal = neutralPlan.Proposals.First(p => occupied
                        ? p.Action == AiAction.Attack && p.Target == 3
                        : p.Action == AiAction.Move && p.Destination == 3);
                    // Validate the selected native neutral-entry action itself;
                    // post-capture construction is tested by its own scenarios.
                    proposal = proposal with { Sequence = new([TacticalCoverGuard.Commands(proposal)[0]]) };
                    Check(Execute(neutralOwner, neutralCapture, proposal, pacing.Time) >= 1
                        && scene.GetArea(3).country == neutralOwner && neutralOwner.money == 1000,
                        $"skip={pacing.Skip}: advanced AI really {(occupied ? "attacks and occupies" : "captures")} neutral territory through native rules without free spending");
                }
                var breakoutOwner = Layout(false, pacing.Skip, troop);
                breakoutOwner.Ai = new("tactical-v5", new() { OccupationThreatMode = 1, OccupationThreatRadius = 3 });
                var neutralGoal = new CCountry { id = "breakout-neutral", alliance = (int)NEUTRAL, ai = true, taxRate = 1 };
                manager.allCountry.Add(neutralGoal);
                scene.areaList.Clear(); scene.areaCount = 5; scene.adjoin = new int[85];
                foreach (var nation in manager.allCountry) nation.areaIdList.Clear();
                int[][] breakoutLinks = [[1, 2], [0], [0, 3], [2, 4], [3]];
                for (int id = 0; id < 5; id++)
                {
                    var nation = id == 0 ? breakoutOwner : id == 4 ? neutralGoal : manager.allCountry[1];
                    nation.areaIdList.Add(id);
                    scene.areaList.Add(new CArea
                    {
                        id = id,
                        country = nation,
                        info = new AreaInfo { enable = true, areaType = NORMAL, armyPos = [id * 100, 0], constructionPos = [id * 100, 0] }
                    });
                    scene.adjoin[id * 17] = breakoutLinks[id].Length;
                    for (int edge = 0; edge < breakoutLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = breakoutLinks[id][edge];
                }
                var escaping = new CArmy(); escaping.Init(troop, breakoutOwner); escaping.hp = 40; escaping.active = true;
                scene.GetArea(0).AddArmy(escaping, true);
                var superior = new CArmy(); superior.Init(shieldDef, manager.allCountry[1]); superior.active = true;
                scene.GetArea(1).AddArmy(superior, true);
                definitions.resolvedCardTabVariants[0] = [[], [], [], [], []];
                using (var breakoutCapture = Capture(breakoutOwner))
                {
                    var escape = TacticalBreakoutCapture.Plan(breakoutCapture.Snapshot, CancellationToken.None).First();
                    Check(escape.Destination == 4 && Execute(breakoutOwner, breakoutCapture, escape, pacing.Time) == 3
                        && scene.GetArea(4).country == breakoutOwner && scene.GetArea(4).GetArmyIdx(escaping) >= 0
                        && escaping.movement == 0 && breakoutOwner.money == 1000,
                        $"skip={pacing.Skip}: a genuinely weak unit captures neutral land at its full movement limit with exact AP and lower actual threat");
                }
                foreach (var nation in manager.allCountry) nation.areaIdList.Clear();
                for (int id = 0; id < 5; id++)
                {
                    var area = scene.GetArea(id);
                    Array.Clear(area.army); area.armyCount = 0;
                    area.country = id == 0 ? breakoutOwner : id == 4 ? neutralGoal : manager.allCountry[1];
                    area.country.areaIdList.Add(id);
                }
                escaping.Init(troop, breakoutOwner); escaping.hp = 40; escaping.active = true;
                superior.Init(shieldDef, manager.allCountry[1]); superior.active = true;
                scene.GetArea(0).AddArmy(escaping, true); scene.GetArea(1).AddArmy(superior, true);
                definitions.resolvedCardTabVariants[0] = [[factory.id, counterRecruit.id], [], [], [], []];
                using (var counterCapture = Capture(breakoutOwner))
                {
                    Check(counterCapture.Snapshot.LocalProductionSites.TryGetValue(0, out var production)
                        && production.Options.Any(o => o.Builds.Count == 1 && o.Recruits.Choices.Any(c => c.ArmyId == counterTroop.id)),
                        $"skip={pacing.Skip}: threatened own land captures native legal factory and counter-recruit capability");
                    var counter = TacticalBreakoutCapture.Plan(counterCapture.Snapshot, CancellationToken.None).First();
                    Check(counter.Action == AiAction.Card && counter.Sequence.Commands.Any(c => c.Action == AiAction.Attack)
                        && Execute(breakoutOwner, counterCapture, counter, pacing.Time) >= 3
                        && breakoutOwner.money == 950 && breakoutOwner.industry == 500
                        && scene.GetArea(1).country == breakoutOwner && scene.GetArea(4).country == neutralGoal,
                        $"skip={pacing.Skip}: real build draft counterattack charges exactly once and defeats the threat instead of fleeing");
                }
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
                var batchOwner = Layout(false, pacing.Skip, troop);
                batchOwner.Ai = new("tactical-v5", new());
                for (int id = 0; id < 4; id++) { scene.GetArea(id).info.sea = false; scene.GetArea(id).info.areaType = NORMAL; }
                manager.allCountry[1].RemoveArea(2); batchOwner.AddArea(2); scene.GetArea(2).country = batchOwner;
                using (var batchCapture = Capture(batchOwner))
                {
                    TacticalCard Purchase(int area) => new((int)recruit.id, area, 0, -1, AiSpend.Reinforcement,
                        batchOwner.GetCardPrice(recruit), batchOwner.GetCardIndustry(recruit), troop.id, 100, -1, 0,
                        NO_CONSTRUCTION, NO_INSTALLATION, Recruit: batchCapture.PreviewDraft(recruit, troop, scene.GetArea(area), 0));
                    var first = new TacticalProposal(AiAction.Card, 0, 0, 0, -1, 100, "ordinary draft", Purchase(0));
                    var second = new TacticalProposal(AiAction.Card, 2, 2, 0, -1, 90, "draft and move", Purchase(2),
                        Sequence: new([new(AiAction.Card, 2, 2, -1, Card: Purchase(2), ProducesUnitKey: -6000),
                            new(AiAction.Move, 2, 1, -6000, 1)]));
                    var collected = TacticalDeterministicBatch.Collect(batchCapture.Snapshot, new(), first,
                        [second, new(AiAction.Attack, 0, 3, 0, 0, 80, "random boundary")], _ => true);
                    Check(collected.Length == 3 && collected.Where(c => c.Card != null).Select(c => c.ProducesUnitKey).Distinct().Count() == 2,
                        "independent draft and draft-move plans share a batch with distinct spawned identities, ending before an attack");
                    int reviews = -1;
                    Check(Execute(batchOwner, batchCapture, first with { Sequence = new(collected) }, pacing.Time,
                        inspect: b => reviews = b.OutcomeReviewCount) == 3 && reviews == 0 && batchOwner.money == 980
                        && scene.GetArea(0).armyCount == 2 && scene.GetArea(1).country == batchOwner && scene.GetArea(1).armyCount == 1,
                        $"skip={pacing.Skip}: independent real recruits and the newborn move execute continuously with exact costs and no outcome review");
                    Check(TacticalDeterministicBatch.Collect(batchCapture.Snapshot with { Money = 10, Industry = 0 },
                        new(), first, [second], _ => true).Count(c => c.Card != null) == 1,
                        "deterministic production batching cannot promise another purchase beyond the shared treasury");
                    int buildsBefore = batchCapture.DraftTemplateBuilds, hitsBefore = batchCapture.DraftTemplateHits;
                    var template0 = batchCapture.PreviewDraft(recruit, troop, scene.GetArea(0), 0);
                    var template2 = batchCapture.PreviewDraft(recruit, troop, scene.GetArea(2), 2);
                    Check(template0 == template2 with { Slot = 0 } && batchCapture.DraftTemplateBuilds == buildsBefore
                        && batchCapture.DraftTemplateHits == hitsBefore + 2,
                        "draft previews reuse native newborn stats within one capture while preserving the requested slot");
                }
                foreach (int funds in new[] { 1000, 80, 0, 1001 })
                {
                    var relayOwner = Layout(false, pacing.Skip, troop);
                    relayOwner.Ai = new("tactical-v5", new() { ExpansionRelayNodes = 16384 });
                    relayOwner.money = funds;
                    var secondEnemy = new CCountry { id = "relay-other-enemy", alliance = 3, ai = true, taxRate = 1 };
                    manager.allCountry.Add(secondEnemy);
                    var actor = scene.GetArea(0).GetArmy(0); actor.movement = 2;
                    scene.areaList.Clear(); scene.areaCount = 9; scene.adjoin = new int[9 * 17];
                    foreach (var nation in manager.allCountry) nation.areaIdList.Clear();
                    for (int id = 0; id < 9; id++)
                    {
                        var nation = id == 0 ? relayOwner : id % 2 == 0 ? secondEnemy : manager.allCountry[1];
                        var area = new CArea
                        {
                            id = id,
                            country = nation,
                            info = new AreaInfo
                            {
                                enable = true,
                                areaType = id == 8 ? LARGE_CITY : NORMAL,
                                armyPos = [id * 100, 0],
                                constructionPos = [id * 100, 0]
                            }
                        };
                        nation.areaIdList.Add(id); scene.areaList.Add(area);
                        int[] links = new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 9).ToArray();
                        scene.adjoin[id * 17] = links.Length;
                        for (int i = 0; i < links.Length; i++) scene.adjoin[id * 17 + i + 1] = links[i];
                    }
                    scene.GetArea(0).AddArmy(actor, true);
                    definitions.resolvedCardTabVariants[0] = [[factory.id, industrialRecruit.id], [], [], [], []];
                    using var relayCapture = Capture(relayOwner);
                    var relay = TacticalExpansionRelayPlanner.Plan(relayCapture.Snapshot, new(), CancellationToken.None);
                    Check(funds == 0 ? relay == null : relay != null,
                        $"relay funds={funds}: native production availability controls whether the relay capability exists");
                    if (relay != null)
                    {
                        Check(TacticalExpansionDensity.Assess(relayCapture.Snapshot, 2) == TacticalExpansionDensity.Assess(scene, relayOwner, 2),
                            "detached and live relay production guards share exactly the same density calculation");
                        if (funds == 1001)
                        {
                            for (int slot = 0; slot < 3; slot++)
                            {
                                var reinforcement = new CArmy(); reinforcement.Init(breakthrough, scene.GetArea(3).country);
                                reinforcement.active = true; scene.GetArea(3).AddArmy(reinforcement, true);
                            }
                            Check(Execute(relayOwner, relayCapture, relay, pacing.Time) == 2 && relayOwner.money == funds
                                && relayOwner.GetCardTimes((int)factory.id) == 0 && scene.GetArea(2).info.constructionType == NO_CONSTRUCTION,
                                $"skip={pacing.Skip}: changed live enemy density cancels relay production before spending or handing over a new factory");
                            continue;
                        }
                        var noNewbornMoves = relayCapture.Snapshot with
                        {
                            ExpansionSites = relayCapture.Snapshot.ExpansionSites.ToDictionary(p => p.Key,
                            p => new TacticalFootholdOptions(p.Value.Options.Select(o => o with
                            {
                                Recruits = new(o.Recruits.Choices.Select(c => c with
                                { Recruit = c.Recruit with { Movement = 0, Active = false } }))
                            })))
                        };
                        var blockedRelay = TacticalExpansionRelayPlanner.Plan(noNewbornMoves, new(), CancellationToken.None);
                        Check(blockedRelay == null || blockedRelay.Sequence.Commands.All(c => c.Card == null),
                            "relay plans never assume that a newborn unable to act can continue the route");
                        var seaAreas = (TacticalArea[])relayCapture.Snapshot.Areas.Clone();
                        seaAreas[4] = seaAreas[4] with { Sea = true };
                        Check(TacticalExpansionRelayPlanner.Plan(relayCapture.Snapshot with { Areas = seaAreas }, new(), CancellationToken.None) == null,
                            "land production relays do not borrow a sea crossing to reach the valuable vacancy");
                        seaAreas[4] = relayCapture.Snapshot.Areas[4] with { Alliance = (int)NEUTRAL };
                        Check(TacticalExpansionRelayPlanner.Plan(relayCapture.Snapshot with { Areas = seaAreas }, new(), CancellationToken.None) != null,
                            "neutral territory follows normal foreign-capture rules instead of forming an artificial barrier");
                        int money = relay.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Money);
                        int reviews = -1;
                        Execute(relayOwner, relayCapture, relay, pacing.Time, inspect: b => reviews = b.OutcomeReviewCount);
                        Check(relayOwner.money == funds - money && reviews == 0
                            && (funds == 1000 ? scene.GetArea(8).country == relayOwner && money == 100
                                : scene.GetArea(5).country == relayOwner && scene.GetArea(8).country != relayOwner && money == 50),
                            $"skip={pacing.Skip}, funds={funds}: capture-build-recruit relays cross different enemies, respect shared costs and keep affordable partial progress");
                    }
                }
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
                var continuationOwner = Layout(false, pacing.Skip, troop);
                continuationOwner.Ai = new("tactical-v5", new());
                scene.adjoin[0] = 2; scene.adjoin[1] = 2; scene.adjoin[2] = 3;
                scene.adjoin[3 * 17] = 2; scene.adjoin[3 * 17 + 1] = 0; scene.adjoin[3 * 17 + 2] = 2;
                scene.GetArea(3).GetArmy(0).hp = 1;
                using (var continuationCapture = Capture(continuationOwner))
                {
                    long continuationKey = continuationCapture.Snapshot.Areas[0].Units[0].Key;
                    var continuationShot = new TacticalCommand(AiAction.Attack, 2, 3, continuationKey);
                    var cacheProbe = new TacticalLiveBoard(manager, scene, continuationCapture.Snapshot, continuationCapture.Bindings);
                    Check(cacheProbe.Forecast(continuationShot, continuationOwner, out _, out _, out var firstForecast)
                        && cacheProbe.Forecast(continuationShot, continuationOwner, out _, out _, out var secondForecast)
                        && firstForecast == secondForecast && cacheProbe.ForecastComputations == 1 && cacheProbe.ForecastCacheHits == 1,
                        "same-revision early-finish and execution checks reuse one actual combat forecast");
                    scene.GetArea(3).GetArmy(0).hp = 2;
                    Check(cacheProbe.Forecast(continuationShot, continuationOwner, out _, out _, out var changedForecast)
                        && changedForecast.Damage != firstForecast.Damage && cacheProbe.ForecastComputations == 2,
                        "a changed defender invalidates the local forecast even without an action revision");
                    scene.GetArea(3).GetArmy(0).hp = 1;
                    long cachedRevision = manager.ActionRevision;
                    manager.ActionRevision++;
                    Check(cacheProbe.Forecast(continuationShot, continuationOwner, out _, out _, out _)
                        && cacheProbe.ForecastComputations == 3,
                        "a settled action revision invalidates prior local forecasts");
                    manager.ActionRevision = cachedRevision;
                    var continuationTemplate = continuationCapture.PreviewDraft(recruit, troop, scene.GetArea(0), 1);
                    var continuationPurchase = new TacticalCard((int)recruit.id, 0, 0, -1, AiSpend.Reinforcement,
                        continuationOwner.GetCardPrice(recruit), continuationOwner.GetCardIndustry(recruit), troop.id, 100, -1, 0,
                        NO_CONSTRUCTION, NO_INSTALLATION, Recruit: continuationTemplate);
                    var continuationPlan = new TacticalProposal(AiAction.Card, 0, 0, 0, -1, 100, "finish before build then preserve move", continuationPurchase,
                        Sequence: new([new(AiAction.Card, 0, 0, -1, Card: continuationPurchase,
                                ProducesUnitKey: -6000, ReviewRecruitTarget: 3),
                            new(AiAction.Move, 0, 2, continuationKey, 2, FiringTarget: 3), continuationShot,
                            new(AiAction.Move, 3, 2, continuationKey, 2)]));
                    int continuationActions = Execute(continuationOwner, continuationCapture, continuationPlan, pacing.Time);
                    Check(continuationActions == 2 && continuationOwner.GetCardTimes((int)recruit.id) == 0
                        && continuationOwner.money == 1000 && scene.GetArea(2).country == continuationOwner
                        && scene.GetArea(3).country == continuationOwner,
                        $"skip={pacing.Skip}: early finishing avoids an unnecessary purchase and preserves the original capture move");
                    Check(cacheProbe.Locate(continuationKey, 0, out int observedArea, out _) && observedArea == 2,
                        "a moved finisher is found after its original source hint becomes stale");
                    int locationScans = cacheProbe.FullLocationScans;
                    Check(cacheProbe.Locate(continuationKey, 0, out _, out _) && cacheProbe.FullLocationScans == locationScans,
                        "rechecking a moved unit reuses its verified location instead of scanning the map");
                }
                var multiTargetOwner = Layout(false, pacing.Skip, troop);
                multiTargetOwner.Ai = new("tactical-v5", new());
                scene.adjoin[0] = 2; scene.adjoin[1] = 2; scene.adjoin[2] = 3;
                scene.adjoin[3 * 17] = 2; scene.adjoin[3 * 17 + 1] = 0; scene.adjoin[3 * 17 + 2] = 2;
                scene.GetArea(3).GetArmy(0).hp = 1;
                var secondTargetArmy = new CArmy(); secondTargetArmy.Init(troop, manager.allCountry[1]); secondTargetArmy.hp = 1;
                scene.GetArea(2).AddArmy(secondTargetArmy, true);
                using (var multiCapture = Capture(multiTargetOwner))
                {
                    long actorKey = multiCapture.Snapshot.Areas[0].Units[0].Key;
                    var firstShot = new TacticalCommand(AiAction.Attack, 0, 3, actorKey);
                    var multiProposal = new TacticalProposal(AiAction.Attack, 0, 3, 0, actorKey, 100, "retain second combat target",
                        Sequence: new([firstShot, firstShot, new(AiAction.Attack, 3, 2, actorKey)]));
                    Check(Execute(multiTargetOwner, multiCapture, multiProposal, pacing.Time) == 2
                        && scene.GetArea(2).country == multiTargetOwner && scene.GetArea(3).country == multiTargetOwner,
                        $"skip={pacing.Skip}: clearing one focus skips its redundant shot and continues the original second-target attack");
                }
                if (pacing.Skip)
                {
                    var animationOwner = Layout(false, true, troop);
                    for (int id = 4; id < 1004; id++) scene.areaList.Add(new CArea { id = id });
                    scene.areaCount = scene.areaList.Count;
                    scene.Update(0);
                    var animationDraft = new CArmy(); animationDraft.Init(troop, animationOwner);
                    scene.GetArea(0).draftingArmyOffset = -1;
                    scene.GetArea(0).armyDrafting = animationDraft;
                    scene.Update(0);
                    Check(scene.LastAnimationScanCount == 1 && scene.GetArea(0).armyDrafting == animationDraft,
                        "fixed-screen skip visits one running animation instead of 1004 static areas");
                    scene.Update(1);
                    Check(scene.GetArea(0).armyDrafting == null && scene.GetArea(0).GetArmyIdx(animationDraft) >= 0,
                        "indexed skip still commits the real draft completion callback");
                    scene.Update(0);
                    Check(scene.LastAnimationScanCount == 0, "a settled skip tick does not rescan idle areas");
                    var replacementDraft = new CArmy(); replacementDraft.Init(troop, animationOwner);
                    var replacementArea = new CArea
                    {
                        id = 0,
                        country = animationOwner,
                        armyDrafting = replacementDraft,
                        draftingArmyOffset = -1
                    };
                    scene.areaList[0] = replacementArea;
                    scene.Update(1);
                    Check(replacementArea.armyDrafting == null && replacementArea.GetArmyIdx(replacementDraft) >= 0,
                        "same-size map replacement reseeds pending animations rather than retaining stale area identities");
                }
                var owner = Layout(true, pacing.Skip, troop);
                using (var capture = Capture(owner))
                {
                    Check(capture.Snapshot.Expeditions.Ports[1].Choices.Any(c => c.CardId == (int)ship.id)
                        && scene.GetArea(1).country != owner && !scene.GetArea(0).GetArmy(0).HasCard(CARRIER)
                        && owner.money == 1000,
                        "prospective naval capture discovers legal ship purchases without changing ownership, cards or money");
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[4], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("seize port"));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 3
                        && scene.GetArea(1).country == owner && scene.GetArea(1).armyCount == 2
                        && Enumerable.Range(0, 2).Count(i => scene.GetArea(1).GetArmy(i).IsNavy()) == 1,
                        $"skip={pacing.Skip}: real transport purchase, port capture and ship draft execute exactly once");
                    Check(owner.money == 830 && owner.industry == 500
                        && owner.GetCardTimes((int)transport.id) == 1 && owner.GetCardTimes((int)ship.id) == 1,
                        "the naval foothold pays both actual prices and records each card once");
                }
                foreach (bool roadCleared in new[] { false, true })
                {
                    owner = Layout(false, pacing.Skip, troop);
                    manager.currentTurnNumMinusOne = 4;
                    owner.Ai = new("tactical-v5", new() { LandingBypassProbability = 1 });
                    for (int id = 4; id <= 6; id++)
                    {
                        scene.areaList.Add(new CArea { id = id, country = owner,
                            info = new AreaInfo { enable = true, sea = false, armyPos = [id * 100, 0] } });
                        owner.AddArea(id);
                    }
                    scene.areaCount = 7; scene.adjoin = new int[7 * 17];
                    int[][] bypassLinks = [[1,4], [0,2], [1,3], [2,6], [0,5], [4,6], [5,3]];
                    for (int id = 0; id < bypassLinks.Length; id++)
                    {
                        scene.adjoin[id * 17] = bypassLinks[id].Length;
                        for (int edge = 0; edge < bypassLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = bypassLinks[id][edge];
                    }
                    owner.AiCampaign = new() { StrategicOperations = [new(6, 6, 3,
                        StrategicGoal.Capture, StrategicApproach.Reinforce, 0, 4, 200, 1000, 100, 300,
                        [0,4,5,6], [6], [0], "stalled land attack", LastProgressTurn: 0, NeedsSiegeReinforcement: true)] };
                    scene.GetArea(2).info.areaType = scene.GetArea(3).info.areaType = NORMAL;
                    scene.GetArea(3).GetArmy(0).hp = scene.GetArea(3).GetArmy(0).maxHp = 1000;
                    var reserve = new CArmy(); reserve.Init(troop, owner); reserve.active = true;
                    scene.GetArea(0).AddArmy(reserve, true);
                    using var bypassCapture = Capture(owner);
                    var bypassBoard = bypassCapture.Snapshot;
                    bypassBoard = bypassBoard with
                    {
                        LandingAccess = TacticalLandingAccess.Resolve(bypassBoard),
                        Maritime = TacticalMaritimeCampaign.Assess(bypassBoard, CancellationToken.None)
                    };
                    bypassBoard = bypassBoard with { Campaign = new(bypassBoard, CancellationToken.None) };
                    Check(bypassBoard.Campaign.LandingGoal == 2
                        && TacticalTransportPlanner.HasLandObjective(new(bypassBoard, CancellationToken.None),
                            bypassBoard.Areas[0], bypassBoard.Areas[0].Units[0], 5),
                        $"skip={pacing.Skip}: a real blocked land corridor creates a sea bypass despite nearby land objectives");
                    var bypass = TacticalMaritimeOffensive.Plan(new(bypassBoard, CancellationToken.None), new double[7], new());
                    Check(bypass?.Sequence.Commands.Any(c => c.Embarkation && c.LandingBypassTarget == 2) == true,
                        "road-obstruction embarkation explicitly names its validated bypass objective");
                    if (roadCleared) scene.GetArea(3).GetArmy(0).hp = 1;
                    int actions = Execute(owner, bypassCapture, bypass, pacing.Time);
                    Check(roadCleared ? actions == 0 && owner.money == 1000 && scene.GetArea(0).armyCount == 2
                        : actions == 2 && owner.money == 980 && scene.GetArea(0).armyCount == 1 && scene.GetArea(1).armyCount == 1,
                        $"skip={pacing.Skip}, cleared={roadCleared}: bypass revalidates real road HP before buying transport and embarking with exact costs");
                }
                manager.currentTurnNumMinusOne = savedTurn;
                owner = Layout(true, pacing.Skip, troop);
                definitions.resolvedCardTabVariants[0] = [[transport.id], [], [], [], []];
                using (var capture = Capture(owner))
                {
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[4], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("seize port"));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(1).country == owner
                        && scene.GetArea(1).armyCount == 1 && owner.money == 980,
                        $"skip={pacing.Skip}: a real port capture executes without any navy card being available");
                }
                owner = Layout(false, pacing.Skip, landScreen);
                owner.Ai = new("tactical-v4", new());
                manager.allCountry[1].RemoveArea(1); owner.areaIdList.Add(1);
                scene.GetArea(1).country = owner; scene.GetArea(1).info.sea = false;
                scene.GetArea(1).info.areaType = NORMAL;
                scene.GetArea(0).info.constructionType = CITY; scene.GetArea(0).info.constructionLevel = 1;
                for (int i = 0; i < 3; i++)
                {
                    var guard = new CArmy(); guard.Init(landScreen, owner); guard.active = true;
                    scene.GetArea(0).AddArmy(guard, true);
                }
                for (int i = 0; i < 4; i++)
                {
                    var defender = new CArmy(); defender.Init(troop, manager.allCountry[1]);
                    scene.GetArea(2).AddArmy(defender, true);
                }
                breakthrough.combat.movementRestoreAfterKill = 1;
                definitions.resolvedCardTabVariants[0] = [[city.id, cityRecruit.id], [], [], [], []];
                using (var capture = Capture(owner))
                {
                    Check(capture.Snapshot.HarvestPreparations.Any(p => p.Area == 0 && p.VacateUnitKey >= 0
                        && p.Options.Options.Any(o => o.Builds.Count == 1 && o.Recruits.Choices.Any(c => c.CardId == (int)cityRecruit.id)))
                        && scene.GetArea(0).armyCount == 4 && scene.GetArea(0).info.constructionLevel == 1,
                        "native capture previews a full factory's exact vacancy and harvester-unlocking upgrade without mutating the map");
                    var preparation = TacticalHarvestPreparationPlanner.Plan(capture.Snapshot, new double[4], new(), CancellationToken.None)
                        .First(p => p.Source == 0 && p.Action == AiAction.Move && p.Sequence.Commands.Count == 3);
                    Check(Execute(owner, capture, preparation, pacing.Time) == 3
                        && scene.GetArea(0).armyCount == 4 && scene.GetArea(1).armyCount == 1
                        && scene.GetArea(0).info.constructionLevel == 2
                        && Enumerable.Range(0, scene.GetArea(0).armyCount).Any(i => scene.GetArea(0).GetArmy(i).basicAbilities.id == breakthrough.id)
                        && owner.money == 960 && owner.industry == 500,
                        $"skip={pacing.Skip}: a real full factory relocates one army upgrades and recruits the missing harvester with exact payment");
                }
                owner.AiCampaign = new() { Operations = [new(AiOperationKind.Landing, 0, 2, 0, 0, 1, 120, AssaultCommitted: true)] };
                var originalBeachOwner = scene.GetArea(2).country;
                scene.GetArea(2).country = new CCountry { id = "landing-ally", alliance = owner.alliance };
                Check(TacticalAiController.RefreshLandingOwnership(owner, scene) && owner.AiCampaign.Operations.Length == 0
                    && owner.AiCampaign.LandingLossTurn == -1 && !TacticalAiController.RefreshLandingOwnership(owner, scene),
                    "live ally ownership invalidates a prepared landing exactly once so planning can resume instead of repeatedly resetting");
                owner.AiCampaign = new() { Operations = [new(AiOperationKind.Landing, 0, 2, 0, 0, 1, 120, AssaultCommitted: true)] };
                scene.GetArea(2).country = owner;
                Check(!TacticalAiController.RefreshLandingOwnership(owner, scene)
                    && owner.AiCampaign.Operations.Single().Kind == AiOperationKind.Foothold,
                    "actual owned-beach transition completes the voyage without aborting ongoing foothold purchase batches");
                scene.GetArea(2).country = originalBeachOwner;
                breakthrough.combat.movementRestoreAfterKill = 0;
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
                owner = Layout(false, pacing.Skip, troop);
                using (var capture = Capture(owner))
                {
                    Check(capture.Snapshot.Expeditions.Airports.Any(p => p.Operation.Id == (int)drop.id
                            && p.Operation.Area == 2 && p.Operation.LandingRecruitments != null)
                        && owner.GetNumAirport() == 0 && scene.GetArea(0).info.constructionType == NO_CONSTRUCTION
                        && scene.GetArea(2).country != owner && owner.money == 1000,
                        "airport preview checks future air range and local drafts without constructing or capturing anything");
                    var baseline = capture.Snapshot with
                    {
                        Expeditions = capture.Snapshot.Expeditions with
                        {
                            Airports = capture.Snapshot.Expeditions.Airports.Select(p => p with
                            {
                                Operation = p.Operation with
                                {
                                    Footholds = null,
                                    LandingRecruitments = p.Operation.LandingRecruitments is { } catalog
                                ? new(catalog.Choices.Where(c => c.CardId == (int)recruit.id)) : null
                                }
                            }).ToArray()
                        }
                    };
                    var proposal = new TacticalExpeditionPlanner(baseline with { PersistentPlanning = true }, new double[4], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("build airfield") && p.Sequence.Commands.Count == 3);
                    Check(proposal.FootholdTarget == 2 && !TacticalAiController.CompleteReachedFoothold(owner, scene, 2, manager.currentTurnNumMinusOne),
                        "airport-first airdrop carries the expansion target but cannot complete before actual deployment");
                    int airActions = Execute(owner, capture, proposal, pacing.Time);
                    Check(airActions == 3 && owner.GetNumAirport() == 1
                        && scene.GetArea(2).country == owner && scene.GetArea(2).armyCount == 2,
                        $"skip={pacing.Skip}: a real airport unlocks the drop and its immediate local recruit");
                    Check(owner.money == 930 && owner.industry == 500
                        && owner.GetCardTimes((int)build.id) == 1 && owner.GetCardTimes((int)drop.id) == 1
                        && owner.GetCardTimes((int)recruit.id) == 1,
                        "airport, airlift and beachhead recruitment charge exactly their combined real prices");
                    owner.Ai = new("tactical-v5", new());
                    Check(TacticalAiController.CompleteReachedFoothold(owner, scene, proposal.FootholdTarget, manager.currentTurnNumMinusOne)
                        && owner.AiCampaign.Operations.Any(o => o.Kind == AiOperationKind.BridgeheadExpansion && o.Target == 2),
                        "actual airport-first airborne capture creates the same persistent expansion task as a sea landing");
                }
                owner = Layout(true, pacing.Skip, troop);
                scene.GetArea(0).info.areaType = NORMAL;
                scene.GetArea(0).GetArmy(0).AddCard(CARRIER);
                var screen = new CArmy(); screen.Init(landScreen, owner); screen.active = true; screen.AddCard(CARRIER);
                scene.GetArea(0).AddArmy(screen, true);
                using (var capture = Capture(owner))
                {
                    var proposal = TacticalLandingScreenPlanner.Plan(new(capture.Snapshot, CancellationToken.None),
                        [0, 80, 0, 0], new()).First();
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(1).armyCount == 2
                        && scene.GetArea(1).GetArmy(0) == screen && owner.money == 1000,
                        $"skip={pacing.Skip}: a real high-HP ground screen crosses first and is placed on top without free purchases");
                }
                for (int slot = 0; slot < scene.GetArea(1).armyCount; slot++)
                { scene.GetArea(1).GetArmy(slot).movement = 3; scene.GetArea(1).GetArmy(slot).active = true; }
                using (var capture = Capture(owner))
                {
                    var proposal = TacticalLandingScreenPlanner.Plan(new(capture.Snapshot, CancellationToken.None),
                        new double[4], new()).First(p => p.Sequence.Commands.Any(c => c.Destination == 2));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(2).country == owner
                        && scene.GetArea(2).armyCount == 2 && scene.GetArea(2).GetArmy(0) == screen,
                        "the same transported ground screen and passenger jointly land through real moves on the next planning round");
                }
                owner = Layout(true, pacing.Skip, troop);
                scene.GetArea(2).info.areaType = scene.GetArea(3).info.areaType = NORMAL;
                for (int i = 0; i < 3; i++)
                { var unit = new CArmy(); unit.Init(troop, owner); unit.active = true; scene.GetArea(0).AddArmy(unit, true); }
                using (var capture = Capture(owner))
                {
                    var board = capture.Snapshot;
                    Check(board.Countries[0].MoneyIncome == owner.GetTaxes()
                        && board.Countries[1].MoneyIncome == manager.allCountry[1].GetTaxes(),
                        "country income comparisons capture actual tax incomes rather than granting an AI subsidy");
                    board = board with { Maritime = TacticalMaritimeCampaign.Assess(board, CancellationToken.None) };
                    board = board with { GarrisonReserved = TacticalGarrison.RegionalReserves(board, CancellationToken.None) };
                    var proposal = TacticalMaritimeOffensive.Plan(new(board, CancellationToken.None), [0, 100, 0, 0], new());
                    Check(proposal?.MaritimePriority == true,
                        $"skip={pacing.Skip}: sea exposure above the old cutoff still produces a mandatory real embarkation batch");
                    Check(Execute(owner, capture, proposal, pacing.Time) == 6 && scene.GetArea(0).armyCount == 1
                        && scene.GetArea(1).armyCount == 3 && owner.money == 940 && owner.industry == 500
                        && owner.GetCardTimes((int)transport.id) == 3,
                        $"skip={pacing.Skip}: one income-backed batch buys three transports and embarks all mobile troops while retaining the city guard");
                }
                owner = Layout(false, pacing.Skip, troop);
                owner.Ai = new("tactical-v4", new());
                owner.AiCampaign = new() { Operations = [new(AiOperationKind.Landing, 0, 2, 0, 0, 2, 0)] };
                var beforeV4Tabs = definitions.resolvedCardTabVariants[0];
                definitions.resolvedCardTabVariants[0] = [[transport.id, recruit.id], [], [], [], []];
                try
                {
                    using (var capture = Capture(owner))
                    {
                        var cost = capture.Snapshot.LandingCosts.Single(c => c.Area == 2);
                        Check(capture.Snapshot.PersistentPlanning && capture.Snapshot.PostAttackPlanning
                            && cost.BuildCard == -1 && cost.DraftCard == (int)recruit.id && cost.Money == 10
                            && scene.GetArea(2).armyCount == 0 && scene.GetArea(2).country != owner && owner.money == 1000,
                            $"skip={pacing.Skip}: v4 prices a legal foothold recruit on a detached captured area without mutating ownership resources or armies");
                    }
                    owner.money = owner.industry = 0;
                    using (var capture = Capture(owner))
                        Check(capture.Snapshot.LandingCosts.Single(c => c.Area == 2).Money == 10 && owner.money == 0,
                            "an unlocked but currently unaffordable foothold still supplies a real savings target without creating money");
                }
                finally { definitions.resolvedCardTabVariants[0] = beforeV4Tabs; }
                owner = Layout(false, pacing.Skip, troop);
                owner.Ai = new("tactical-v4", new());
                var convoyEnemy = manager.allCountry[1];
                foreach (var country in manager.allCountry) country.areaIdList.Clear();
                scene.areaList.Clear(); scene.areaCount = 7; scene.adjoin = new int[7 * 17];
                for (int id = 0; id < 7; id++)
                {
                    var country = id < 5 ? owner : convoyEnemy;
                    country.areaIdList.Add(id);
                    scene.areaList.Add(new CArea
                    {
                        id = id,
                        country = country,
                        info = new AreaInfo
                        {
                            enable = true,
                            sea = id is > 0 and < 5,
                            areaType = NORMAL,
                            armyPos = [id * 100, 0],
                            constructionPos = [id * 100, 0]
                        }
                    });
                    int[] neighbors = new[] { id - 1, id + 1 }.Where(n => n >= 0 && n < 7).ToArray();
                    scene.adjoin[id * 17] = neighbors.Length;
                    for (int i = 0; i < neighbors.Length; i++) scene.adjoin[id * 17 + i + 1] = neighbors[i];
                }
                var convoyTroop = new CArmy(); convoyTroop.Init(troop, owner); convoyTroop.AddCard(CARRIER);
                var convoyShip = new CArmy(); convoyShip.Init(navy, owner);
                scene.GetArea(3).AddArmy(convoyTroop, true); scene.GetArea(1).AddArmy(convoyShip, true);
                owner.AiCampaign = new()
                {
                    Operations = [new(AiOperationKind.Landing, 0, 5,
                    manager.currentTurnNumMinusOne, manager.currentTurnNumMinusOne, 4, 0)]
                };
                for (int phase = 0; phase < 4; phase++)
                {
                    // Refresh only the two participants as on a subsequent turn;
                    // every submitted hop still pays the real sea AP cost.
                    foreach (var army in new[] { convoyTroop, convoyShip })
                    { army.active = true; army.movement = army.basicAbilities.movement; }
                    using var capture = Capture(owner);
                    // This fixture isolates convoy movement; post-capture
                    // purchasing chains have separate execution checks below.
                    var movementOnly = capture.Snapshot with
                    {
                        Cards = [],
                        Expeditions = capture.Snapshot.Expeditions with { Ground = null, Airports = [] }
                    };
                    var plan = TacticalPlanner.Plan(movementOnly, new(), CancellationToken.None);
                    owner.AiCampaign = plan.CampaignState;
                    var proposal = plan.Proposals.First();
                    int actions = Execute(owner, capture, proposal, pacing.Time);
                    Check(phase switch
                    {
                        0 => actions == 1 && scene.GetArea(2).armyCount == 1 && scene.GetArea(2).GetArmy(0) == convoyShip
                            && scene.GetArea(3).GetArmy(0) == convoyTroop && convoyShip.movement == 0,
                        1 => actions == 1 && scene.GetArea(3).armyCount == 2 && scene.GetArea(3).GetArmy(0) == convoyShip,
                        2 => actions == 2 && scene.GetArea(4).armyCount == 2 && scene.GetArea(4).GetArmy(0) == convoyShip
                            && convoyShip.movement == 0 && convoyTroop.movement == 0,
                        _ => actions == 1 && scene.GetArea(5).country == owner && scene.GetArea(5).GetArmy(0) == convoyTroop
                            && scene.GetArea(4).GetArmy(0) == convoyShip && owner.money == 1000 && owner.industry == 500
                    }, $"skip={pacing.Skip}: real convoy phase {phase} approaches joins advances and lands without free sea AP or resource spend");
                }
                owner = Layout(false, pacing.Skip, troop);
                manager.allCountry[1].RemoveArea(2); owner.AddArea(2); scene.GetArea(2).country = owner;
                scene.GetArea(3).ClearAllArmy(); scene.GetArea(3).info.enable = false;
                using (var capture = Capture(owner))
                {
                    var scores = TacticalEconomy.RearScores(capture.Snapshot, new(), new double[4]);
                    var proposal = TacticalEconomy.Batch(capture.Snapshot, new(), scores);
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && owner.money == 980
                        && owner.GetCardTimes((int)city.id) == 2 && new[] { 0, 2 }.All(id => scene.GetArea(id).info.constructionType == CITY),
                        "a real economic batch builds at two sites and charges each actual purchase exactly once");
                }
                owner = Layout(false, pacing.Skip, landingTroop);
                var enemy = manager.allCountry[1];
                var rearEnemy = scene.GetArea(3).GetArmy(0); scene.GetArea(3).ClearAllArmy();
                scene.areaList.Add(new CArea
                {
                    id = 4,
                    country = enemy,
                    info = new AreaInfo { enable = true, armyPos = [400, 0], constructionPos = [400, 0] }
                });
                enemy.AddArea(4); scene.GetArea(4).AddArmy(rearEnemy, true);
                scene.areaCount = 5; scene.adjoin = new int[85];
                int[][] jointLinks = [[2], [3], [0, 3], [1, 2], []];
                for (int id = 0; id < 5; id++)
                {
                    scene.adjoin[id * 17] = jointLinks[id].Length;
                    for (int edge = 0; edge < jointLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = jointLinks[id][edge];
                    scene.GetArea(id).info.sea = id is 0 or 1 or 3;
                    scene.GetArea(id).info.areaType = NORMAL;
                }
                enemy.RemoveArea(1); owner.AddArea(1); scene.GetArea(1).country = owner;
                scene.GetArea(0).GetArmy(0).AddCard(CARRIER);
                var vessel = new CArmy(); vessel.Init(navy, owner); vessel.active = true; vessel.movement = 1;
                vessel.basicAbilities = TacticalDefinitions.Copy(navy);
                vessel.basicAbilities.minAttack = vessel.basicAbilities.maxAttack = 8;
                vessel.basicAbilities.combat.attack.range.maxRange = 2000;
                vessel.basicAbilities.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
                scene.GetArea(1).AddArmy(vessel, true);
                var coastalEnemy = new CArmy(); coastalEnemy.Init(troop, enemy); coastalEnemy.hp = 65; coastalEnemy.active = true;
                scene.GetArea(2).AddArmy(coastalEnemy, true);
                using (var capture = Capture(owner))
                {
                    var board = capture.Snapshot with
                    {
                        Cards = [],
                        Policy = capture.Snapshot.Policy with
                        { CombatDepth = 3, CombatBranches = 8, ExtinctionBonus = 0 }
                    };
                    var proposal = TacticalCombatPlanner.Plan(board, [0], new double[5], new(), 65536, CancellationToken.None).First();
                    int jointActions = Execute(owner, capture, proposal, pacing.Time);
                    Check(jointActions == 3 && scene.GetArea(2).country == owner
                        && scene.GetArea(2).armyCount == 1 && scene.GetArea(0).armyCount == 0
                        && vessel.movement == 0 && scene.GetArea(2).GetArmy(0).movement == 0
                        && owner.money == 1000 && owner.industry == 500 && scene.GetArea(4).GetArmy(0) == rearEnemy,
                        $"skip={pacing.Skip}: real naval fire, transported harvest and shore entry execute together without free AP, purchases or collateral damage");
                }
                owner = Layout(false, pacing.Skip, retreatGun);
                scene.GetArea(0).info.areaType = NORMAL;
                manager.allCountry[1].RemoveArea(2); owner.AddArea(2); scene.GetArea(2).country = owner;
                scene.GetArea(2).info.areaType = NORMAL;
                scene.GetArea(3).ClearAllArmy();
                int[][] retreatLinks = [[1, 2], [0], [0], []];
                scene.adjoin = new int[68];
                for (int id = 0; id < 4; id++)
                {
                    scene.adjoin[id * 17] = retreatLinks[id].Length;
                    for (int edge = 0; edge < retreatLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = retreatLinks[id][edge];
                }
                var touching = new CArmy(); touching.Init(TacticalDefinitions.Copy(troop), manager.allCountry[1]);
                touching.basicAbilities.movement = 1; touching.movement = 1; touching.active = true;
                scene.GetArea(1).AddArmy(touching, true);
                using (var capture = Capture(owner))
                {
                    var proposal = TacticalRetreatFirePlanner.Plan(new(capture.Snapshot, CancellationToken.None), [0]).First();
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(0).armyCount == 0
                        && scene.GetArea(2).armyCount == 1 && scene.GetArea(2).GetArmy(0).movement == 1
                        && touching.hp == 90 && owner.money == 1000 && owner.industry == 500,
                        $"skip={pacing.Skip}: retreat and fire executes both real actions with exact AP and damage instead of returning to the blind spot");
                }
                owner = Layout(false, pacing.Skip, troop);
                scene.GetArea(0).info.constructionType = AIRPORT; scene.GetArea(0).info.constructionLevel = 1;
                scene.GetArea(2).info.areaType = NORMAL;
                scene.GetArea(2).info.constructionType = CITY; scene.GetArea(2).info.constructionLevel = 1;
                scene.GetArea(3).info.areaType = NORMAL;
                var targetEnemy = scene.GetArea(3).GetArmy(0); scene.GetArea(3).ClearAllArmy();
                scene.areaList.Add(new CArea
                {
                    id = 4,
                    country = manager.allCountry[1],
                    info = new AreaInfo { enable = true, armyPos = [400, 0], constructionPos = [400, 0] }
                });
                manager.allCountry[1].AddArea(4); scene.GetArea(4).AddArmy(targetEnemy, true);
                scene.areaCount = 5; scene.adjoin = new int[85];
                int[][] baseLinks = [[1], [0, 2], [1, 3], [2, 4], [3]];
                for (int id = 0; id < 5; id++)
                {
                    scene.adjoin[id * 17] = baseLinks[id].Length;
                    for (int edge = 0; edge < baseLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = baseLinks[id][edge];
                }
                definitions.resolvedCardTabVariants[0] = [[drop.id, factory.id, industrialRecruit.id], [], [], [], []];
                using (var capture = Capture(owner))
                {
                    var operation = capture.Snapshot.Cards.First(c => c.Id == (int)drop.id && c.Area == 2);
                    var proposal = TacticalForwardBasePlanner.Airborne(capture.Snapshot, operation, new double[5], new(), CancellationToken.None);
                    Check(proposal != null && proposal.Sequence.Commands.Any(c => c.UnitKey == TacticalForwardBasePlanner.ActorKey
                        && c.Action == AiAction.Move && c.Destination == 3)
                        && proposal.Sequence.Commands.Any(c => c.Card?.Id == (int)factory.id),
                        "the airlift prospect sees that only a move beyond air range unlocks a real buildable forward factory");
                    Check(TacticalForwardBasePlanner.Airborne(capture.Snapshot with { Money = 80 }, operation,
                        new double[5], new(), CancellationToken.None) == null
                        && TacticalForwardBasePlanner.Airborne(capture.Snapshot with
                        {
                            Policy = capture.Snapshot.Policy with
                            { ConstructionShare = 0 }
                        }, operation, new double[5], new(), CancellationToken.None) == null,
                        "the full airlift chain must fund its combined prices and respect the construction budget switch");
                    Check(TacticalForwardBasePlanner.Airborne(capture.Snapshot with
                    {
                        Areas = capture.Snapshot.Areas.Select(a => a.Id == 3
                            ? a with { Enabled = false } : a).ToArray()
                    }, operation, new double[5], new(), CancellationToken.None) == null
                        && scene.GetArea(2).armyCount == 0 && scene.GetArea(3).info.constructionType == NO_CONSTRUCTION && owner.money == 1000,
                        "a blocked continuation invalidates the airlift chain without spawning units or constructing a preview factory");
                    Check(Execute(owner, capture, proposal, pacing.Time) == 5 && scene.GetArea(3).country == owner
                        && scene.GetArea(3).info.constructionType == INDUSTRY && scene.GetArea(3).armyCount == 2
                        && scene.GetArea(2).armyCount == 0 && targetEnemy.hp == 60
                        && owner.money == 910 && owner.industry == 500
                        && owner.GetCardTimes((int)drop.id) == 1 && owner.GetCardTimes((int)factory.id) == 1
                        && owner.GetCardTimes((int)industrialRecruit.id) == 1,
                        $"skip={pacing.Skip}: a real drop moves, constructs, recruits and immediately attacks using the two correctly bound new units");
                }
                owner = Layout(false, pacing.Skip, troop);
                for (int id = 0; id < 4; id++)
                { scene.GetArea(id).info.areaType = NORMAL; scene.GetArea(id).info.sea = false; }
                scene.GetArea(3).ClearAllArmy();
                var forwardEnemy = new CArmy(); forwardEnemy.Init(troop, manager.allCountry[1]); forwardEnemy.active = true;
                scene.GetArea(2).AddArmy(forwardEnemy, true);
                using (var capture = Capture(owner))
                {
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[4], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason == "capture build recruit and continue");
                    Check(Execute(owner, capture, proposal, pacing.Time) == 4 && scene.GetArea(1).country == owner
                        && scene.GetArea(1).info.constructionType == INDUSTRY && scene.GetArea(1).armyCount == 2
                        && forwardEnemy.hp == 60 && owner.money == 950 && owner.industry == 500,
                        "ordinary capture also builds a legal factory, drafts and sends the new unit straight into combat");
                }
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
                owner = Layout(true, pacing.Skip, troop);
                manager.allCountry[1].RemoveArea(1); scene.GetArea(1).country = null;
                using (var capture = Capture(owner))
                {
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[4], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("seize port"));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 3 && scene.GetArea(1).country == owner
                        && scene.GetArea(1).armyCount == 2 && owner.money == 830,
                        "a real unowned port can be captured and commission a navy through normal ownership and payment rules");
                }
                owner = Layout(true, pacing.Skip, troop);
                manager.allCountry[1].RemoveArea(1); scene.GetArea(1).country = null;
                scene.GetArea(1).info.areaType = NORMAL;
                scene.areaList.Add(new CArea
                {
                    id = 4,
                    country = manager.allCountry[1],
                    info = new AreaInfo { enable = true, sea = true, areaType = PORT, armyPos = [200, 100], constructionPos = [200, 100] }
                });
                manager.allCountry[1].AddArea(4); scene.areaCount = 5; scene.adjoin = new int[85];
                int[][] neutralSeaLinks = [[1], [0, 2, 4], [1, 3], [2], [1]];
                for (int id = 0; id < 5; id++)
                {
                    scene.adjoin[id * 17] = neutralSeaLinks[id].Length;
                    for (int edge = 0; edge < neutralSeaLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = neutralSeaLinks[id][edge];
                }
                using (var capture = Capture(owner))
                {
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[5], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("seize port"));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(1).country == owner
                        && scene.GetArea(1).armyCount == 1 && scene.GetArea(4).country != owner && owner.money == 980,
                        "unowned open sea is a legal first embarkation step toward a port rather than being excluded for lacking a country");
                }
                scene.GetArea(1).GetArmy(0).movement = 3; scene.GetArea(1).GetArmy(0).active = true;
                using (var capture = Capture(owner))
                {
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[5], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("seize port"));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(4).country == owner
                        && scene.GetArea(4).armyCount == 2 && owner.money == 830,
                        "the next planned sea leg completes the port capture and naval purchase without re-buying transport");
                }
                owner = Layout(false, pacing.Skip, troop);
                scene.GetArea(0).ClearAllArmy();
                var shipCover = new CArmy(); shipCover.Init(navy, owner); shipCover.active = true;
                var firstPassenger = new CArmy(); firstPassenger.Init(troop, owner); firstPassenger.AddCard(CARRIER); firstPassenger.active = true;
                var secondPassenger = new CArmy(); secondPassenger.Init(troop, owner); secondPassenger.AddCard(CARRIER); secondPassenger.active = true;
                manager.allCountry[1].RemoveArea(1); owner.AddArea(1); scene.GetArea(1).country = owner;
                scene.GetArea(1).AddArmy(shipCover, true); scene.GetArea(1).AddArmy(firstPassenger, true); scene.GetArea(1).AddArmy(secondPassenger, true);
                scene.areaList.Add(new CArea
                {
                    id = 4,
                    country = null,
                    info = new AreaInfo { enable = true, sea = true, armyPos = [200, 100] }
                });
                scene.areaCount = 5; scene.adjoin = new int[85];
                int[][] escortLinks = [[1], [0, 4], [3, 4], [2], [1, 2]];
                for (int id = 0; id < 5; id++)
                {
                    scene.adjoin[id * 17] = escortLinks[id].Length;
                    for (int edge = 0; edge < escortLinks[id].Length; edge++) scene.adjoin[id * 17 + edge + 1] = escortLinks[id][edge];
                }
                using (var capture = Capture(owner))
                {
                    var proposal = TacticalLandingScreenPlanner.Plan(new(capture.Snapshot, CancellationToken.None), new double[5], new())
                        .First(p => p.Sequence.Commands.Count(c => c.Action == AiAction.Move) == 3);
                    Check(Execute(owner, capture, proposal, pacing.Time) == 3 && scene.GetArea(1).armyCount == 0
                        && scene.GetArea(4).armyCount == 3 && scene.GetArea(4).GetArmy(0) == shipCover
                        && new[] { shipCover, firstPassenger, secondPassenger }.All(u => u.movement == 0)
                        && owner.money == 1000,
                        $"skip={pacing.Skip}: the actual naval shield and every passenger move as one cohort through unowned sea and keep the shield on top");
                }
                CCountry Foothold(CONSTRUCTION_TYPE structure)
                {
                    var nation = Layout(false, pacing.Skip, landScreen);
                    nation.Ai = new("tactical-v4", new());
                    var actor = scene.GetArea(0).GetArmy(0); scene.GetArea(0).ClearAllArmy();
                    actor.AddCard(CARRIER); actor.active = true;
                    manager.allCountry[1].areaIdList.Remove(1); nation.areaIdList.Add(1);
                    scene.GetArea(1).country = nation; scene.GetArea(1).AddArmy(actor, true);
                    scene.GetArea(2).info.areaType = NORMAL;
                    scene.GetArea(2).info.constructionType = structure;
                    scene.GetArea(2).info.constructionLevel = structure == NO_CONSTRUCTION ? 0 : 1;
                    scene.GetArea(3).info.areaType = NORMAL;
                    scene.adjoin[17] = 3; scene.adjoin[18] = 0; scene.adjoin[19] = 2; scene.adjoin[20] = 3;
                    scene.adjoin[51] = 2; scene.adjoin[52] = 1; scene.adjoin[53] = 2;
                    nation.AiCampaign = new()
                    {
                        Operations = [new(AiOperationKind.Landing, 0, 3,
                        manager.currentTurnNumMinusOne, manager.currentTurnNumMinusOne, 1, 120)]
                    };
                    return nation;
                }
                foreach (bool industrySite in new[] { false, true })
                {
                    owner = Foothold(industrySite ? INDUSTRY : CITY);
                    var upgrade = industrySite ? factory : city;
                    var wantedDraft = industrySite ? advancedRecruit : cityRecruit;
                    definitions.resolvedCardTabVariants[0] = [[upgrade.id, wantedDraft.id,
                        industrySite ? industrialRecruit.id : recruit.id], [], [], [], []];
                    using (var capture = Capture(owner))
                    {
                        Check(capture.Snapshot.Expeditions.Ground[2].Options.Any(o => o.Builds.Count > 0
                            && o.Recruits.Choices.Any(c => c.CardId == (int)wantedDraft.id))
                            && scene.GetArea(2).country != owner && scene.GetArea(2).info.constructionLevel == 1 && owner.money == 1000,
                            "a vacant neighboring foothold previews real upgrades and newly unlocked recruits without changing the existing map");
                        var plan = TacticalPlanner.Plan(capture.Snapshot, new(), CancellationToken.None);
                        var proposal = plan.Proposals.First();
                        Check(proposal.FootholdTarget == 2 && proposal.Sequence.Commands[0].Destination == 2
                            && proposal.Sequence.Commands.Any(c => c.Card?.Id == (int)wantedDraft.id)
                            && !proposal.Sequence.Commands.TakeWhile(c => c.Destination != 2).Any(c => c.Action == AiAction.Attack),
                            "the real planner exploits an adjacent empty site before trying to clear the original guarded landing point");
                        int money = proposal.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Money);
                        int industry = proposal.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Industry);
                        var controller = new TacticalAiController(manager, scene);
                        var deadline = System.Diagnostics.Stopwatch.StartNew();
                        AiPoll submitted;
                        do
                        {
                            submitted = controller.Poll(owner);
                            if (deadline.ElapsedMilliseconds > 5000) throw new InvalidOperationException("Foothold controller timeout");
                            if (submitted.Pending) Thread.Yield();
                        } while (submitted.Pending);
                        Check(submitted.Action?.actionType == ActionNode.MOVE_NODE && submitted.Action.targetAreaId == 2
                            && owner.AiCampaign.Operations.Any(o => o.Kind == AiOperationKind.Landing && o.Target == 3)
                            && !TacticalAiController.CompleteReachedFoothold(owner, scene, 2, manager.currentTurnNumMinusOne),
                            "dispatching an alternative landing keeps the old voyage until real ownership changes");
                        controller.Reset();
                        int actions = Execute(owner, capture, proposal, pacing.Time);
                        Check(actions >= 4 && scene.GetArea(2).country == owner && scene.GetArea(2).info.constructionLevel >= 2
                            && Enumerable.Range(0, scene.GetArea(2).armyCount).Select(scene.GetArea(2).GetArmy)
                                .Any(a => a.basicAbilities.id == (industrySite ? advancedBreakthrough.id : breakthrough.id))
                            && owner.money == 1000 - money && owner.industry == 500 - industry
                            && scene.GetArea(1).armyCount == 0,
                            $"skip={pacing.Skip}: sea capture upgrades the {(industrySite ? "industry" : "city")} recruits stronger troops and acts with exact combined prices");
                        Check(TacticalAiController.CompleteReachedFoothold(owner, scene, 2, manager.currentTurnNumMinusOne),
                            "actual alternative landing creates independent development and releases the previous voyage");
                        using var developed = Capture(owner);
                        Check(owner.AiCampaign.Operations.Any(o => o.Kind == AiOperationKind.Foothold && o.Target == 2)
                            && owner.AiCampaign.Operations.All(o => o.Kind != AiOperationKind.Landing || o.Target != 2)
                            && developed.Snapshot.Expeditions.Ground.ContainsKey(2),
                            "the real completed sea entry keeps post-entry development previews after removing its voyage lock");
                    }
                }
                owner = Foothold(NO_CONSTRUCTION);
                owner.money = owner.industry = 0;
                definitions.resolvedCardTabVariants[0] = [[city.id, recruit.id], [], [], [], []];
                using (var capture = Capture(owner))
                {
                    var proposal = TacticalPlanner.Plan(capture.Snapshot, new(), CancellationToken.None).Proposals.First();
                    Check(proposal.FootholdTarget == 2 && proposal.Sequence.Commands.All(c => c.Card == null)
                        && Execute(owner, capture, proposal, pacing.Time) == 1 && scene.GetArea(2).country == owner
                        && owner.money == 0 && owner.industry == 0 && scene.GetArea(2).armyCount == 1,
                        "a vacant neighboring white tile can be captured without inventing construction money or waiting for the original defended beach to clear");
                }
                owner = Foothold(NO_CONSTRUCTION);
                owner.Ai = new("tactical-v5", new());
                var otherHostile = new CCountry { id = "en-route-third-party", alliance = 3, ai = true, taxRate = 1 };
                manager.allCountry.Add(otherHostile);
                manager.allCountry[1].RemoveArea(2); otherHostile.AddArea(2); scene.GetArea(2).country = otherHostile;
                using (var capture = Capture(owner))
                {
                    var landing = TacticalAdjacentLanding.Plan(new(capture.Snapshot, CancellationToken.None)).First(p => p.Destination == 2);
                    Check(Execute(owner, capture, landing, pacing.Time) == 1
                        && TacticalAiController.CompleteReachedFoothold(owner, scene, 2, manager.currentTurnNumMinusOne)
                        && owner.AiCampaign.Operations.Any(o => o.Kind == AiOperationKind.BridgeheadExpansion && o.Target == 2)
                        && owner.AiCampaign.Operations.All(o => o.Kind != AiOperationKind.Landing),
                        $"skip={pacing.Skip}: landing on a different enemy faction creates a real bridgehead and releases the old sea objective");
                    var nextWave = new CArmy(); nextWave.Init(landScreen, owner); nextWave.AddCard(CARRIER); nextWave.active = true;
                    scene.GetArea(1).AddArmy(nextWave, true);
                }
                using (var refreshed = Capture(owner))
                {
                    var next = TacticalPlanner.Plan(refreshed.Snapshot, new(), CancellationToken.None);
                    Check(next.CampaignState.Operations.Where(o => o.Kind == AiOperationKind.Landing).All(o => o.SecondFront && o.Origin == 0)
                        && next.CampaignState.Operations.Any(o => o.Kind == AiOperationKind.BridgeheadExpansion && o.Target == 2),
                        $"skip={pacing.Skip}: a direct land front suppresses ordinary redundant voyages while a separate safe island may open a verified second front");
                }
                owner = Foothold(CITY);
                definitions.resolvedCardTabVariants[0] = [[city.id, cityRecruit.id, recruit.id], [], [], [], []];
                city.round = 1;
                using (var capture = Capture(owner))
                    Check(capture.Snapshot.Expeditions.Ground[2].Options.All(o => o.Builds.Count <= 1),
                        "a construction card with a real cooldown cannot be repeated several times in one projected upgrade chain");
                city.round = 0;

                owner = Foothold(AIRPORT);
                definitions.resolvedCardTabVariants[0] = [[drop.id, recruit.id], [], [], [], []];
                for (int id = 4; id < 7; id++)
                {
                    scene.areaList.Add(new CArea
                    {
                        id = id,
                        country = manager.allCountry[1],
                        info = new AreaInfo
                        {
                            enable = true,
                            sea = id == 4,
                            areaType = NORMAL,
                            armyPos = [id == 5 ? 300 : id == 6 ? 400 : 250, id == 4 ? 100 : 0],
                            constructionPos = [id == 5 ? 300 : id == 6 ? 400 : 250, id == 4 ? 100 : 0]
                        }
                    });
                    manager.allCountry[1].areaIdList.Add(id);
                }
                var remoteGuard = new CArmy(); remoteGuard.Init(troop, manager.allCountry[1]);
                scene.GetArea(6).AddArmy(remoteGuard, true);
                scene.areaCount = 7; scene.adjoin = new int[119];
                int[][] airBaseLinks = [[1], [0, 2, 3], [1, 3, 4], [1, 2], [2, 5], [4, 6], [5]];
                for (int id = 0; id < 7; id++)
                {
                    scene.adjoin[id * 17] = airBaseLinks[id].Length;
                    for (int i = 0; i < airBaseLinks[id].Length; i++) scene.adjoin[id * 17 + i + 1] = airBaseLinks[id][i];
                }
                owner.SetCardRound((int)drop.id, 2);
                using (var capture = Capture(owner))
                    Check(capture.Snapshot.Expeditions.Ground[2].Options.All(o => o.AirOperations?.Length is not > 0),
                        "a captured airport cannot bypass the country's actual airborne card cooldown");
                owner.SetCardRound((int)drop.id, 0);
                using (var capture = Capture(owner))
                {
                    Check(capture.Snapshot.Expeditions.Ground[2].Options.Any(o => o.AirOperations?.Any(c => c.Area == 5) == true)
                        && owner.GetNumAirport() == 0 && scene.GetArea(2).country != owner && owner.money == 1000,
                        "the prospective airport supplies legal airborne access without being made owned during preview");
                    var proposal = new TacticalExpeditionPlanner(capture.Snapshot, new double[7], CancellationToken.None).Plan(new())
                        .First(p => p.FootholdTarget == 2 && p.Sequence.Commands.Any(c => c.Card?.Deployment != null));
                    int money = proposal.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Money);
                    int industry = proposal.Sequence.Commands.Where(c => c.Card != null).Sum(c => c.Card.Industry);
                    Check(Execute(owner, capture, proposal, pacing.Time) >= 2 && scene.GetArea(2).country == owner
                        && scene.GetArea(5).country == owner && scene.GetArea(5).armyCount > 0
                        && owner.money == 1000 - money && owner.industry == 500 - industry && owner.GetCardTimes((int)drop.id) == 1,
                        $"skip={pacing.Skip}: a real sea capture immediately operates its captured airport and continues the airborne foothold chain");
                }
                owner = Layout(false, pacing.Skip, troop);
                owner.Ai = new("tactical-v5", new());
                definitions.resolvedCardTabVariants[0] = [[recruit.id], [], [], [], []];
                scene.GetArea(0).ClearAllArmy();
                foreach (int id in new[] { 1, 2 })
                {
                    manager.allCountry[1].RemoveArea(id); owner.AddArea(id); scene.GetArea(id).country = owner;
                }
                for (int i = 0; i < 3; i++)
                {
                    var passenger = new CArmy(); passenger.Init(troop, owner); passenger.AddCard(CARRIER); passenger.active = true;
                    scene.GetArea(1).AddArmy(passenger, true);
                }
                using (var capture = Capture(owner))
                {
                    var passengers = capture.Snapshot.Areas[1].Units;
                    var commands = passengers.Select(u => new TacticalCommand(AiAction.Move, 1, 2, u.Key, 2)).ToArray();
                    var proposal = new TacticalProposal(AiAction.Move, 1, 2, 0, passengers[0].Key, 1, "native batch bound",
                        Destination: 2, Sequence: new(commands));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(2).armyCount == 2
                        && scene.GetArea(1).armyCount == 1, $"skip={pacing.Skip}: native landing execution stops at the configured batch size");
                }
                using (var capture = Capture(owner))
                {
                    var passenger = capture.Snapshot.Areas[1].Units.Single();
                    var proposal = new TacticalProposal(AiAction.Move, 1, 2, 0, passenger.Key, 1, "native next batch",
                        Destination: 2, Sequence: new([new(AiAction.Move, 1, 2, passenger.Key, 2)]));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 1 && scene.GetArea(2).armyCount == 3
                        && owner.CheckCardTargetArea(recruit, 2),
                        "a later native batch lands again during the same turn and retains an immediately usable recruit slot");
                }
                owner = Layout(false, pacing.Skip, troop);
                owner.Ai = new("tactical-v5", new());
                definitions.resolvedCardTabVariants[0] = [[groupHeal.id], [], [], [], []];
                scene.GetArea(0).GetArmy(0).hp = 20;
                manager.allCountry[1].RemoveArea(1); owner.AddArea(1); scene.GetArea(1).country = owner;
                scene.GetArea(1).info.sea = false;
                var woundedNeighbor = new CArmy(); woundedNeighbor.Init(troop, owner); woundedNeighbor.hp = 20; woundedNeighbor.active = true;
                var healthyGuard = new CArmy(); healthyGuard.Init(troop, owner); healthyGuard.active = true;
                scene.GetArea(1).AddArmy(woundedNeighbor, true); scene.GetArea(1).AddArmy(healthyGuard, true);
                using (var capture = Capture(owner))
                {
                    var snapshot = capture.Snapshot;
                    var pressure = new double[4];
                    var proposal = TacticalHealingGatherPlanner.Plan(snapshot, pressure, new(),
                        new(snapshot, pressure, CancellationToken.None), CancellationToken.None).First();
                    Check(Execute(owner, capture, proposal, pacing.Time) == 2 && scene.GetArea(0).armyCount == 2
                        && scene.GetArea(0).GetArmy(0).hp == troop.hp && woundedNeighbor.hp == woundedNeighbor.maxHp
                        && scene.GetArea(1).armyCount == 1 && scene.GetArea(1).GetArmy(0) == healthyGuard
                        && owner.money == 990 && owner.GetCardTimes((int)groupHeal.id) == 1,
                        $"skip={pacing.Skip}: native movement gathers wounded troops before a single fully charged group heal");
                }
                owner = Layout(false, pacing.Skip, troop);
                owner.Ai = new("tactical-v5", new());
                scene.GetArea(0).GetArmy(0).AddCard(CARRIER);
                scene.GetArea(2).info.sea = true;
                var coastThreat = new CArmy(); coastThreat.Init(controlEnemyNavy, manager.allCountry[1]); coastThreat.active = true;
                scene.GetArea(2).AddArmy(coastThreat, true);
                using (var capture = Capture(owner))
                {
                    var actor = capture.Snapshot.Areas[0].Units.Single();
                    var proposal = new TacticalProposal(AiAction.Move, 0, 1, 0, actor.Key, 1, "unsafe native coast approach",
                        Destination: 1, Sequence: new([new(AiAction.Move, 0, 1, actor.Key, 1, Embarkation: true)]));
                    Check(Execute(owner, capture, proposal, pacing.Time) == 0 && scene.GetArea(0).armyCount == 1
                        && scene.GetArea(1).armyCount == 0 && owner.money == 1000,
                        $"skip={pacing.Skip}: live execution refuses an unescorted transport stop under actual coastal fire");
                    var reservedBoard = capture.Snapshot with { MaritimeFunding = new(990, 0, true) };
                    var liveBudget = new TacticalLiveBoard(manager, scene, reservedBoard, capture.Bindings);
                    var paidTransport = new TacticalCard((int)transport.id, 0, 0, actor.Key, AiSpend.Enhancement,
                        20, 0, 0, 0, (int)CARRIER, 0, NO_CONSTRUCTION, NO_INSTALLATION);
                    Check(!liveBudget.AllowsMaritimePurchase(paidTransport, owner) && owner.money == 1000,
                        "live preparation cannot spend the land battle reserve even when the native card is affordable");
                    var awardedBudget = new TacticalLiveBoard(manager, scene,
                        reservedBoard with { CompetingBudgets = true }, capture.Bindings);
                    Check(awardedBudget.AllowsMaritimePurchase(paidTransport, owner) && owner.money == 1000,
                        "a common-budget-approved native preparation is not vetoed again by an unapproved legacy reserve");
                    Check(!awardedBudget.AllowsMaritimePurchase(paidTransport with { Money = 1001 }, owner),
                        "common budget approval never overrides the live country's real purchase balance");
                }
                definitions.resolvedCardTabVariants[0] = [baselineCards, [], [], [], []];
            }
        }
        finally
        {
            foreach (int id in cardIds) definitions.cardDefsById.Remove(id);
            foreach (int id in armyIds) definitions.armyDefsById.Remove(id);
            definitions.resolvedCardTabVariants[0] = savedTabs;
            manager.allCountry.Clear(); manager.allCountry.AddRange(savedCountries);
            manager.belligerentCountry.Clear(); manager.belligerentCountry.AddRange(savedBelligerents);
            manager.currentCountryIndex = savedCountry; manager.gameMode = savedMode;
            manager.currentTurnNumMinusOne = savedTurn;
            manager.localHost = savedHost; manager.AIAction = savedAi; manager.SkipMode = savedSkip;
            manager.ActionRevision = savedRevision;
            scene.areaList.Clear(); scene.areaList.AddRange(savedAreas); scene.areaCount = savedCount;
            scene.adjoin = savedLinks; scene.areaData = savedData; scene.camera = savedCamera; scene.bomber = savedBomber;
            states.states[(int)GAME] = savedGame;
            ecEffectManager.Instance().effect.Clear(); ecEffectManager.Instance().effect.AddRange(savedEffects);
            g_FightTextMgr.existingText.Clear(); g_FightTextMgr.existingText.AddRange(savedTexts);
            AssetsRoot = savedAssets;
        }
        return checks;
    }
}
