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
        int savedCount = scene.areaCount, savedCountry = manager.currentCountryIndex;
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
            var definition = new ArmyDef { id = id, name = "expedition-real-" + id,
                armyType = navy ? "destroyer" : "infantry", hp = hp, movement = 3,
                minAttack = 4, maxAttack = 4, isNavy = navy };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definitions.armyDefsById.Add(id, definition); armyIds.Add(id);
            return definition;
        }
        CardDef Card(int id, int price, CARD_TYPE type, CardEffectDef effect)
        {
            var card = new CardDef { id = (CARD_ID)id, key = "expedition-" + id,
                price = price, tech = 0, type = type };
            card.effects.Add(effect); definitions.cardDefsById.Add(id, card); cardIds.Add(id);
            return card;
        }
        CCountry Layout(bool port, bool skip, ArmyDef troop)
        {
            manager.allCountry.Clear(); manager.belligerentCountry.Clear();
            var owner = new CCountry { id = "expedition-own", name = "own", alliance = 1, ai = true,
                money = 1000, industry = 500, taxRate = 1, Ai = new("tactical-v3", new()) };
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
                scene.areaList.Add(new CArea { id = id, country = country,
                    info = new AreaInfo { enable = true, sea = id == 1,
                        areaType = id == 1 ? port ? PORT : NORMAL : LARGE_CITY,
                        armyPos = [id * 100, 0], constructionPos = [id * 100, 0] } });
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
        int Execute(CCountry owner, TacticalCapture capture, TacticalProposal proposal, float time)
        {
            var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                proposal.Sequence.Commands, followCamera: false);
            int count = 0;
            for (int poll = 0; poll < 10000; poll++)
            {
                var result = batch.Poll(owner);
                if (result?.Pending == true) continue;
                if (result?.Action is not { } action) return count;
                owner.Action(new CountryAction(action.actionType switch
                    { ActionNode.MOVE_NODE => CountryAction.MOVE_ACTION, ActionNode.ATTACK_NODE => CountryAction.ATTACK_ACTION,
                        _ => CountryAction.CARD_ACTION }, action.cardId,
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
                { type = "area-structure", slot = AreaStructureSlot.CONSTRUCTION, structure = AIRPORT,
                    operation = CardEffectOperation.ADJUST, levelDelta = 1 });
            var drop = Card(992004, 40, AIR_FORCE_TYPE_CARD, new AirborneDeployEffectDef
                { type = "airborne-deploy", armyTypeId = troop.id, capture = true });
            var recruit = Card(992005, 10, ARMY_TYPE_CARD, new DraftArmyEffectDef { type = "draft-army", armyTypeId = troop.id });
            var city = Card(992006, 10, DEVELOPMENT_TYPE_CARD, new AreaStructureEffectDef
                { type = "area-structure", slot = AreaStructureSlot.CONSTRUCTION, structure = CITY,
                    operation = CardEffectOperation.ADJUST, levelDelta = 1 });
            var landingTroop = Army(992013, 120);
            landingTroop.minAttack = landingTroop.maxAttack = 6;
            landingTroop.movement = 1; landingTroop.combat.movementRestoreAfterKill = 1;
            var retreatGun = Army(992014, 120);
            retreatGun.minAttack = retreatGun.maxAttack = 6;
            retreatGun.combat.attack.range.minRange = retreatGun.combat.attack.range.maxRange = 2000;
            retreatGun.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
            var factory = Card(992007, 20, DEVELOPMENT_TYPE_CARD, new AreaStructureEffectDef
                { type = "area-structure", slot = AreaStructureSlot.CONSTRUCTION, structure = INDUSTRY,
                    operation = CardEffectOperation.ADJUST, levelDelta = 1 });
            var breakthrough = Army(992015, 200); breakthrough.minAttack = breakthrough.maxAttack = 12;
            var industrialDraft = new DraftArmyEffectDef { type = "draft-army", armyTypeId = breakthrough.id };
            industrialDraft.conditions.Add(new TargetAreaLevelConditionDef
                { kind = AreaLevelKind.INDUSTRY, operation = NumericConditionOperator.GREATER_THAN, value = 0 });
            var industrialRecruit = Card(992008, 30, ARMY_TYPE_CARD, industrialDraft);
            definitions.resolvedCardTabVariants[0] = [cardIds.Select(id => (CARD_ID)id).ToList(), [], [], [], []];
            foreach (var pacing in new[] { (Skip: false, Time: 1 / 60f), (Skip: true, Time: 1f) })
            {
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
                definitions.resolvedCardTabVariants[0] = [cardIds.Select(id => (CARD_ID)id).ToList(), [], [], [], []];
                owner = Layout(false, pacing.Skip, troop);
                using (var capture = Capture(owner))
                {
                    Check(capture.Snapshot.Expeditions.Airports.Any(p => p.Operation.Id == (int)drop.id
                            && p.Operation.Area == 2 && p.Operation.LandingRecruitments != null)
                        && owner.GetNumAirport() == 0 && scene.GetArea(0).info.constructionType == NO_CONSTRUCTION
                        && scene.GetArea(2).country != owner && owner.money == 1000,
                        "airport preview checks future air range and local drafts without constructing or capturing anything");
                    var baseline = capture.Snapshot with { Expeditions = capture.Snapshot.Expeditions with
                        { Airports = capture.Snapshot.Expeditions.Airports.Select(p => p with
                            { Operation = p.Operation with { Footholds = null, LandingRecruitments = p.Operation.LandingRecruitments is { } catalog
                                ? new(catalog.Choices.Where(c => c.CardId == (int)recruit.id)) : null } }).ToArray() } };
                    var proposal = new TacticalExpeditionPlanner(baseline, new double[4], CancellationToken.None)
                        .Plan(new()).First(p => p.Reason.Contains("build airfield") && p.Sequence.Commands.Count == 3);
                    int airActions = Execute(owner, capture, proposal, pacing.Time);
                    Check(airActions == 3 && owner.GetNumAirport() == 1
                        && scene.GetArea(2).country == owner && scene.GetArea(2).armyCount == 2,
                        $"skip={pacing.Skip}: a real airport unlocks the drop and its immediate local recruit");
                    Check(owner.money == 930 && owner.industry == 500
                        && owner.GetCardTimes((int)build.id) == 1 && owner.GetCardTimes((int)drop.id) == 1
                        && owner.GetCardTimes((int)recruit.id) == 1,
                        "airport, airlift and beachhead recruitment charge exactly their combined real prices");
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
                scene.areaList.Add(new CArea { id = 4, country = enemy,
                    info = new AreaInfo { enable = true, armyPos = [400, 0], constructionPos = [400, 0] } });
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
                    var board = capture.Snapshot with { Cards = [], Policy = capture.Snapshot.Policy with
                        { CombatDepth = 3, CombatBranches = 8, ExtinctionBonus = 0 } };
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
                scene.areaList.Add(new CArea { id = 4, country = manager.allCountry[1],
                    info = new AreaInfo { enable = true, armyPos = [400, 0], constructionPos = [400, 0] } });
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
                        && TacticalForwardBasePlanner.Airborne(capture.Snapshot with { Policy = capture.Snapshot.Policy with
                            { ConstructionShare = 0 } }, operation, new double[5], new(), CancellationToken.None) == null,
                        "the full airlift chain must fund its combined prices and respect the construction budget switch");
                    Check(TacticalForwardBasePlanner.Airborne(capture.Snapshot with { Areas = capture.Snapshot.Areas.Select(a => a.Id == 3
                            ? a with { Enabled = false } : a).ToArray() }, operation, new double[5], new(), CancellationToken.None) == null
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
                definitions.resolvedCardTabVariants[0] = [cardIds.Select(id => (CARD_ID)id).ToList(), [], [], [], []];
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
                scene.areaList.Add(new CArea { id = 4, country = manager.allCountry[1],
                    info = new AreaInfo { enable = true, sea = true, areaType = PORT, armyPos = [200, 100], constructionPos = [200, 100] } });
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
                scene.areaList.Add(new CArea { id = 4, country = null,
                    info = new AreaInfo { enable = true, sea = true, armyPos = [200, 100] } });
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
