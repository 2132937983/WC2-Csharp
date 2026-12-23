using WC2.AI;

namespace WC2;

internal static class TacticalExecutionSelfTest
{
    internal static int Run(CCountry owner)
    {
        var scene = g_Scene;
        var manager = g_GameManager;
        var savedAreas = scene.areaList.ToArray();
        var savedLinks = scene.adjoin;
        int savedCount = scene.areaCount;
        long revision = manager.ActionRevision;
        bool ai = owner.ai;
        bool hosting = manager.AIAction;
        bool localHost = manager.localHost;
        bool skipMode = manager.SkipMode;
        var selection = owner.Ai;
        var forceCampaign = owner.AiCampaign;
        var countryAreas = manager.allCountry.ToDictionary(c => c, c => c.areaIdList.ToArray());
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical execution: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        CArmy Unit(CCountry country, int attack, bool harvest = false, bool counter = false)
        {
            var definition = new ArmyDef { id = 90000 + attack, name = "batch-test", hp = 100,
                movement = 3, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            if (!counter) { definition.combat.counter.range.minRange = 1000; definition.combat.counter.range.maxRange = 0; }
            definition.combat.movementRestoreAfterKill = harvest ? 1 : 0;
            var unit = new CArmy(); unit.Init(definition, country); unit.active = true;
            return unit;
        }
        void Layout(int[][] links, int[] owners)
        {
            scene.areaList.Clear(); scene.areaCount = links.Length; scene.adjoin = new int[links.Length * 17];
            foreach (var country in manager.allCountry) country.areaIdList.Clear();
            for (int id = 0; id < links.Length; id++)
            {
                var country = owners[id] == 0 ? owner : manager.allCountry[1];
                scene.areaList.Add(new CArea { id = id, country = country,
                    info = new AreaInfo { enable = true, armyPos = [id * 100, 0] } });
                country.areaIdList.Add(id);
                scene.adjoin[id * 17] = links[id].Length;
                for (int i = 0; i < links[id].Length; i++) scene.adjoin[id * 17 + i + 1] = links[id][i];
            }
            owner.FinishAction();
        }
        TacticalCapture Capture(TacticalCaptureContext context = null)
        {
            var capture = new TacticalCapture(manager, scene, owner, context);
            while (!capture.Step()) { }
            return capture;
        }
        AiPoll? Poll(TacticalOrderBatch batch)
        {
            for (int attempt = 0; attempt < 1000; attempt++)
            {
                var result = batch.Poll(owner);
                if (result?.Pending != true) return result;
            }
            throw new InvalidOperationException("Batch did not finish a bounded slice");
        }
        void Move(CArmy unit, int from, int to)
        {
            scene.GetArea(from).ClearAllArmy(); scene.GetArea(to).AddArmy(unit, false);
            unit.movement--; manager.ActionRevision++;
        }
        try
        {
            owner.ai = true;
            manager.localHost = true;
            owner.Ai = new("tactical-v2", selection.Policy);
            Layout([[1], [0]], [0, 0]);
            var identified = Unit(owner, 10);
            identified.instanceId = (long)int.MaxValue + 123456;
            scene.GetArea(0).AddArmy(identified, true);
            using (var identityCapture = Capture())
            {
                Check(identityCapture.Snapshot.Areas[0].Units[0].Key == identified.instanceId
                    && identityCapture.Bindings.ContainsKey(identified.instanceId),
                    "capture binds a unit ID above Int32 directly without remapping or truncation");
                var identityBatch = new TacticalOrderBatch(manager, scene, owner, identityCapture.Snapshot,
                    identityCapture.Bindings, [new(AiAction.Move, 0, 1, identified.instanceId, 1)], followCamera: false);
                Check(Poll(identityBatch)?.Action is { actionType: ActionNode.MOVE_NODE, armyIndex: 0 },
                    "a long instance ID resolves to the native integer stack slot at dispatch");
            }
            owner.FinishAction();
            owner.Ai = new("tactical-v6", selection.Policy);
            owner.AiCampaign = new() { Forces = new() { NextId = 2, Clusters = [new(1, AiForceRole.Garrison,
                0, 0, 0, "", 0, 0, [identified.instanceId], "native authority test")] } };
            using (var organizedCapture = Capture())
            {
                Check(organizedCapture.Snapshot.OrganizedPlanning, "v6 capture enables live persistent command organization");
                var unauthorized = new TacticalOrderBatch(manager, scene, owner, organizedCapture.Snapshot,
                    organizedCapture.Bindings, [new(AiAction.Move, 0, 1, identified.instanceId, 1, ClusterId: 2)], followCamera: false);
                Check(Poll(unauthorized) == null, "native dispatch rejects an order issued by a different command for the same unit ID");
                var authorized = new TacticalOrderBatch(manager, scene, owner, organizedCapture.Snapshot,
                    organizedCapture.Bindings, [new(AiAction.Move, 0, 1, identified.instanceId, 1, ClusterId: 1)], followCamera: false);
                Check(Poll(authorized)?.Action is { actionType: ActionNode.MOVE_NODE },
                    "native dispatch accepts a unit's actual command without changing movement rules");
                owner.FinishAction();
                var invalidated = new TacticalOrderBatch(manager, scene, owner, organizedCapture.Snapshot,
                    organizedCapture.Bindings, [new(AiAction.Move, 0, 1, identified.instanceId, 1, ClusterId: 1)], followCamera: false);
                owner.AiCampaign = owner.AiCampaign with { Forces = owner.AiCampaign.Forces.Copy() };
                Check(Poll(invalidated) == null, "a command ownership update invalidates already submitted stale orders");
            }
            scene.UnselectArea();
            Check(scene.ForceOverlayInfo().Count == 0, "force debugging shows no faction or command before a unit is selected");
            var otherCommandUnit = Unit(owner, 10);
            scene.GetArea(0).AddArmy(otherCommandUnit, true);
            owner.AiCampaign = owner.AiCampaign with { Forces = owner.AiCampaign.Forces with { NextId = 3,
                Clusters = owner.AiCampaign.Forces.Clusters.Append(new(2, AiForceRole.Attack, 0, 0, 1,
                    "separate-task", 0, 0, [otherCommandUnit.instanceId], "inspection fixture")).ToArray() } };
            scene.SelectArea(0);
            Check(scene.ForceOverlayInfo()[0].Contains("集群 1", StringComparison.Ordinal)
                && scene.ForceOverlayInfo().All(row => !row.Contains("separate-task", StringComparison.Ordinal)),
                "the inspector displays only the selected army's command even when another command shares its stack");
            scene.InspectSelectedArmy(1);
            Check(scene.ForceOverlayInfo()[0].Contains("集群 2", StringComparison.Ordinal)
                && scene.ForceOverlayInfo().Any(row => row.Contains("separate-task", StringComparison.Ordinal)),
                "changing inspected stack slot immediately changes the command and its task details");
            var defensive = new TacticalStrategicOperation(0, 0, 1, StrategicGoal.Protect, StrategicApproach.Hold,
                0, 0, 100, 100, 0, 500, [0,1], [1], [0], "display protected area");
            owner.AiCampaign = owner.AiCampaign with { Plans = [defensive], Forces = owner.AiCampaign.Forces with
                { Clusters = owner.AiCampaign.Forces.Clusters.Select(c => c.Id == 1 ? c with
                    { Task = defensive.PlanKey, ProtectedAreas = [1], PlanKeys = [defensive.PlanKey] } : c).ToArray() } };
            scene.InspectSelectedArmy(0);
            Check(scene.ForceOverlayInfo().Any(row => row.StartsWith("主目标：防守：", StringComparison.Ordinal)
                && row.Contains("地区 1", StringComparison.Ordinal)),
                "defense inspection names the protected area instead of showing only a generic defense label");
            var supportingCapture = defensive with { Region = 1, Anchor = 1, Target = 0, Goal = StrategicGoal.Capture };
            owner.AiCampaign = owner.AiCampaign with { Plans = [defensive, supportingCapture], Forces = owner.AiCampaign.Forces with
                { Clusters = owner.AiCampaign.Forces.Clusters.Select(c => c.Id == 1 ? c with
                    { SupportingTasks = [supportingCapture.PlanKey], PlanKeys = [defensive.PlanKey, supportingCapture.PlanKey] } : c).ToArray() } };
            var goalRows = scene.ForceOverlayInfo();
            Check(goalRows.Any(row => row.StartsWith("主目标：防守：", StringComparison.Ordinal) && row.Contains("地区 1", StringComparison.Ordinal)
                    && !row.Contains("地区 0", StringComparison.Ordinal))
                && goalRows.Any(row => row.StartsWith("协同目标 1：", StringComparison.Ordinal) && row.Contains("地区 0", StringComparison.Ordinal))
                && goalRows.Any(row => row.Contains("主目标实线", StringComparison.Ordinal)),
                "the inspector labels main and supporting objectives separately without mixing their protected areas");
            owner.AiCampaign = owner.AiCampaign with { Forces = owner.AiCampaign.Forces with
                { Clusters = owner.AiCampaign.Forces.Clusters.Select(c => c.Id == 1 ? c with
                    { SupportingTasks = [], PlanKeys = [defensive.PlanKey, supportingCapture.PlanKey] } : c).ToArray() } };
            Check(scene.ForceOverlayInfo().Any(row => row.StartsWith("协同目标 1：", StringComparison.Ordinal)
                    && row.Contains("地区 0", StringComparison.Ordinal)),
                "a plan stored in the command registry remains visible as a supporting objective even without a legacy task list: "
                    + string.Join(" | ", scene.ForceOverlayInfo()));
            var enemy = manager.allCountry.First(c => c != owner);
            var oldDefeat = enemy.defeatType; var oldSea = scene.GetArea(1).info.sea;
            var oldType = scene.GetArea(1).info.areaType; var oldCountry = scene.GetArea(1).country;
            try
            {
                enemy.defeatType = DEFEAT_TYPE.LAND;
                scene.GetArea(1).country = enemy;
                var elimination = new AiOperation(AiOperationKind.Elimination, 0, 1, 0, 0, 1, 0,
                    Elimination: new(enemy.id, enemy.defeatType, [1]));
                owner.AiCampaign = owner.AiCampaign with { Plans = [elimination], Forces = owner.AiCampaign.Forces with
                    { Clusters = owner.AiCampaign.Forces.Clusters.Select(c => c.Id == 1 ? c with
                        { Task = elimination.PlanKey, ProtectedAreas = [], PlanKeys = [elimination.PlanKey] } : c).ToArray() } };
                Check(scene.ForceOverlayInfo().Any(row => row.Contains("灭国 " + enemy.id, StringComparison.Ordinal)
                    && row.Contains("地区 1", StringComparison.Ordinal)),
                    "elimination inspection names its enemy and the current rule-critical territory");
                scene.GetArea(1).info.sea = true; manager.ActionRevision++;
                Check(scene.ForceOverlayInfo().Any(row => row.Contains("已无战败关键地块", StringComparison.Ordinal)),
                    "a LAND elimination display removes sea cells immediately when the world changes");
                scene.GetArea(1).info.sea = false; scene.GetArea(1).info.areaType = AREA_TYPE.NORMAL;
                enemy.defeatType = DEFEAT_TYPE.CORE; manager.ActionRevision++;
                Check(scene.ForceOverlayInfo().Any(row => row.Contains("已无战败关键地块", StringComparison.Ordinal)),
                    "a CORE elimination display excludes ordinary land instead of hardcoding the old target");
            }
            finally
            {
                enemy.defeatType = oldDefeat; scene.GetArea(1).info.sea = oldSea;
                scene.GetArea(1).info.areaType = oldType; scene.GetArea(1).country = oldCountry;
                manager.ActionRevision++;
            }
            scene.UnselectArea();
            Check(scene.ForceOverlayInfo().Count == 0, "clearing the map selection immediately hides command details");
            scene.GetArea(0).ClearAllArmy(); scene.GetArea(0).AddArmy(identified, false);
            owner.Ai = new("tactical-v2", selection.Policy);
            owner.AiCampaign = forceCampaign;
            var savedIdentity = new SaveArmyInfo();
            identified.SaveArmy(savedIdentity);
            var identityPath = Path.GetTempFileName();
            try
            {
                using (var file = new ecFile())
                {
                    Check(file.Open(identityPath, "wb") && SaveIO.WriteSaveArmyInfo(file, savedIdentity)
                        && file.GetCurPos() == SaveIO.SAVE_ARMY_INFO_SIZE,
                        "unit save record includes the complete signed 64-bit ID");
                }
                var restoredIdentity = new SaveArmyInfo();
                using (var file = new ecFile())
                    Check(file.Open(identityPath, "rb") && SaveIO.ReadSaveArmyInfo(file, restoredIdentity)
                        && restoredIdentity.instanceId == identified.instanceId,
                        "unit save roundtrip preserves IDs beyond the integer range");
                var savedIdentityArea = new SaveAreaInfo();
                scene.GetArea(0).SaveAera(savedIdentityArea);
                using (var file = new ecFile())
                    Check(file.Open(identityPath, "wb") && SaveIO.WriteSaveAreaInfo(file, savedIdentityArea)
                        && file.GetCurPos() == SaveIO.SAVE_AREA_INFO_SIZE,
                        "area save size includes all four expanded unit records");
                var restoredIdentityArea = new SaveAreaInfo();
                using (var file = new ecFile())
                    Check(file.Open(identityPath, "rb") && SaveIO.ReadSaveAreaInfo(file, restoredIdentityArea)
                        && restoredIdentityArea.army[0].instanceId == identified.instanceId,
                        "area save roundtrip preserves the long unit identity");
            }
            finally { File.Delete(identityPath); }
            Move(identified, 0, 1);
            using (var movedIdentityCapture = Capture())
                Check(movedIdentityCapture.Snapshot.Areas[1].Units[0].Key == identified.instanceId,
                    "a fresh capture after movement retains the same instance ID");
            Layout([[3], [3, 6], [3, 7], [0, 1, 2, 4, 5, 6, 7], [3, 6], [3, 7], [1, 3, 4], [2, 3, 5]],
                [0, 0, 0, 1, 1, 1, 1, 1]);
            owner.Ai = new("tactical-v3", selection.Policy);
            manager.AIAction = true; manager.SkipMode = true;
            foreach (int id in new[] { 0, 1, 2, 4, 5 })
            for (int i = 0; i < 4; i++)
            {
                var unit = Unit(scene.GetArea(id).country, 10);
                unit.basicAbilities.movement = 1; unit.movement = 1;
                scene.GetArea(id).AddArmy(unit, true);
            }
            using (var formationCapture = Capture())
            {
                var formation = TacticalFormationAdvance.Plan(new(formationCapture.Snapshot, CancellationToken.None), [0, 1, 2])
                    .First(p => p.Sequence.Commands.Any(c => c.Destination == 3));
                var batch = new TacticalOrderBatch(manager, scene, owner, formationCapture.Snapshot,
                    formationCapture.Bindings, formation.Sequence.Commands, followCamera: false);
                int moved = 0;
                AiPoll? next;
                while ((next = Poll(batch))?.Action is { } action)
                {
                    Check(action.actionType == ActionNode.MOVE_NODE,
                        "coordinated occupation dispatches only actual own-country movement actions");
                    owner.Action(new CountryAction(CountryAction.MOVE_ACTION, NO_CARD,
                        action.startAreaId, action.targetAreaId, action.armyIndex));
                    scene.GetArea(action.targetAreaId).Update(1);
                    owner.Update(0);
                    if (++moved > 12) throw new InvalidOperationException("Formation repeated a unit move");
                }
                Check(moved == 12 && scene.GetArea(3).armyCount == 4 && scene.GetArea(6).armyCount == 4
                    && scene.GetArea(7).armyCount == 4 && new[] { 3, 6, 7 }.All(id => scene.GetArea(id).country == owner),
                    "the full three-stack occupation executes as one revalidated batch across the foothold and support tiles");
                Check(new[] { 3, 6, 7 }.SelectMany(id => Enumerable.Range(0, scene.GetArea(id).armyCount)
                    .Select(slot => scene.GetArea(id).GetArmy(slot))).All(u => u.movement == 0),
                    "formation movement spends real AP once per unit and never grants extra movement");
            }
            Layout([[1, 2, 3], [0], [0, 3], [0, 2]], [0, 0, 1, 1]);
            var originalFront = new List<CArmy>();
            var originalReserve = new List<CArmy>();
            for (int id = 0; id < 3; id++)
            for (int i = 0; i < 4; i++)
            {
                var unit = Unit(scene.GetArea(id).country, 10);
                unit.basicAbilities.movement = 1; unit.movement = 1;
                scene.GetArea(id).AddArmy(unit, true);
                if (id == 0) originalFront.Add(unit);
                if (id == 1) originalReserve.Add(unit);
            }
            using (var rotationCapture = Capture())
            {
                var rotation = TacticalFrontlineRotation.Plan(new(rotationCapture.Snapshot, CancellationToken.None), [0, 1]).First();
                var batch = new TacticalOrderBatch(manager, scene, owner, rotationCapture.Snapshot,
                    rotationCapture.Bindings, rotation.Sequence.Commands, followCamera: false);
                int moved = 0;
                AiPoll? next;
                while ((next = Poll(batch))?.Action is { } action)
                {
                    Check(action.actionType == ActionNode.MOVE_NODE
                        && (moved % 2 == 0 ? action.startAreaId == 0 && action.targetAreaId == 3
                            : action.startAreaId == 1 && action.targetAreaId == 0),
                        "real rotation alternates contact-flank occupation and reserve refill");
                    owner.Action(new CountryAction(CountryAction.MOVE_ACTION, NO_CARD,
                        action.startAreaId, action.targetAreaId, action.armyIndex));
                    scene.GetArea(action.targetAreaId).Update(1);
                    owner.Update(0);
                    if (++moved > 8) throw new InvalidOperationException("Rotation repeated a completed move");
                }
                Check(moved == 8 && scene.GetArea(1).armyCount == 0
                    && Enumerable.Range(0, 4).All(slot => originalReserve.Contains(scene.GetArea(0).GetArmy(slot)))
                    && Enumerable.Range(0, 4).All(slot => originalFront.Contains(scene.GetArea(3).GetArmy(slot))),
                    "rotation actually transfers the blocked front stack sideways and brings its rear stack into contact");
                Check(originalFront.Concat(originalReserve).All(u => u.movement == 0)
                    && scene.GetArea(2).armyCount == 4,
                    "rotation charges each unit once without inflicting speculative damage on the enemy");
            }
            owner.Ai = new("tactical-v2", selection.Policy);
            manager.SkipMode = skipMode;
            Layout([[2], [2], [0, 1]], [0, 0, 1]);
            var support = Unit(owner, 4);
            var harvest = Unit(owner, 10, harvest: true);
            var defender = Unit(manager.allCountry[1], 1);
            scene.GetArea(0).AddArmy(support, false); scene.GetArea(1).AddArmy(harvest, false);
            scene.GetArea(2).AddArmy(defender, false);
            using (var capture = Capture())
            {
                long supportKey = capture.Snapshot.Areas[0].Units[0].Key;
                long harvestKey = capture.Snapshot.Areas[1].Units[0].Key;
                TacticalCommand[] orders = [new(AiAction.Attack, 0, 2, supportKey),
                    new(AiAction.Attack, 0, 2, supportKey), new(AiAction.Attack, 1, 2, harvestKey)];
                var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings, orders);
                Check(batch.Poll(owner)?.Action?.startAreaId == 0, "fire sequence starts with support while target is not harvestable");
                defender.hp = 40; support.movement--; manager.ActionRevision++;
                Check(batch.Poll(owner)?.Action?.startAreaId == 1 && batch.Continuing,
                    "actual damage promotes an earlier harvest without another full-map plan");
                defender.hp = 0; scene.GetArea(2).ClearAllArmy(); manager.ActionRevision++;
                Check(batch.Poll(owner) == null, "a cleared target stops leftover support fire");
                var interrupted = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings, orders);
                manager.ActionRevision++;
                Check(interrupted.Poll(owner) == null, "an unexpected action revision cancels a submitted sequence");
            }

            Layout([[1], [0, 2], [1]], [0, 0, 0]);
            var reserve = Unit(owner, 4); scene.GetArea(0).AddArmy(reserve, false);
            using (var capture = Capture())
            {
                long key = capture.Snapshot.Areas[0].Units[0].Key;
                var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    [new(AiAction.Move, 0, 1, key, 2)]);
                Check(Poll(batch)?.Action?.targetAreaId == 1, "support route submits the first legal player-style hop");
                Move(reserve, 0, 1);
                Check(Poll(batch)?.Action?.targetAreaId == 2 && batch.Continuing,
                    "support route continues to its destination without a planning round between hops");
                Move(reserve, 1, 2);
                Check(Poll(batch) == null && reserve.movement == 1,
                    "a complete route still spends the real movement cost for every hop");
            }

            Layout([[1], [0], [3], [2]], [0, 1, 0, 1]);
            var scout = Unit(owner, 3); var secondScout = Unit(owner, 3);
            scene.GetArea(0).AddArmy(scout, false); scene.GetArea(2).AddArmy(secondScout, false);
            using (var capture = Capture())
            {
                var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    [new(AiAction.Move, 0, 1, capture.Snapshot.Areas[0].Units[0].Key, 1),
                        new(AiAction.Move, 2, 3, capture.Snapshot.Areas[2].Units[0].Key, 3)], followCamera: false);
                Check(Poll(batch)?.Action?.targetAreaId == 1, "quiet expansion starts with a real legal occupation hop");
                Move(scout, 0, 1); scene.GetArea(1).country = owner;
                Check(Poll(batch)?.Action?.targetAreaId == 3 && batch.Continuing,
                    "another independent occupation continues without recapturing or replanning the map");
                Move(secondScout, 2, 3); scene.GetArea(3).country = owner;
                Check(Poll(batch) == null && scout.movement == 2 && secondScout.movement == 2,
                    "batched occupations charge movement separately for each unit");
            }

            Layout([[1], [0]], [0, 1]);
            var raider = Unit(owner, 4); raider.movement = 2;
            scene.GetArea(0).AddArmy(raider, false);
            using (var capture = Capture())
            {
                var orders = TacticalCaptureRaid.Plan(new(capture.Snapshot, CancellationToken.None),
                    capture.Snapshot.Areas[0], capture.Snapshot.Areas[1], capture.Snapshot.Areas[0].Units[0], 1, 1, 100);
                var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    orders.Sequence.Commands, followCamera: false);
                Check(Poll(batch)?.Action?.targetAreaId == 1, "capture-and-withdraw starts with an ordinary occupation hop");
                Move(raider, 0, 1); scene.GetArea(1).country = owner;
                Check(Poll(batch)?.Action?.targetAreaId == 0,
                    "the actual occupation is followed by its reserved return move without a planning pause");
                Move(raider, 1, 0);
                Check(Poll(batch) == null && raider.movement == 0 && scene.GetArea(1).country == owner,
                    "capture-and-withdraw retains territory and spends both movement points exactly");
            }
            Layout([[1], [0]], [0, 1]);
            var fragile = Unit(owner, 2); var guard = Unit(owner, 5);
            scene.GetArea(0).AddArmy(fragile, false); scene.GetArea(0).AddArmy(guard, true);
            using (var capture = Capture())
            {
                var units = capture.Snapshot.Areas[0].Units;
                var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    [new(AiAction.Front, 0, 0, units[1].Key), new(AiAction.Hold, 0, 0, units[0].Key),
                        new(AiAction.Hold, 0, 0, units[1].Key)]);
                AiPoll? result;
                do { result = batch.Poll(owner); } while (result?.Pending == true);
                Check(result == null && scene.GetArea(0).GetArmy(0) == guard && !fragile.active && !guard.active,
                    "end-turn guard ordering and rests finish in a bounded batch instead of per-unit planning pauses");
            }
            Layout([[1, 3], [0, 2], [1], [0]], [0, 0, 1, 0]);
            scene.GetArea(1).info.sea = true;
            scene.GetArea(3).info.areaType = CAPITAL;
            var passenger = Unit(owner, 5); scene.GetArea(0).AddArmy(passenger, false);
            scene.GetArea(3).AddArmy(Unit(owner, 2), false);
            var transportId = (CARD_ID)990021;
            var transportDefinition = new CardDef { id = transportId, key = "execution-test-transport",
                type = STRATEGY_TYPE_CARD, tech = 0, price = 10 };
            transportDefinition.effects.Add(new UnitBuffEffectDef { type = "buff-army",
                buff = UnitBuffKind.CARRIER, target = BuffArmyTarget.SELECTED });
            var definitions = CObjectDef.Instance();
            var tab = definitions.GetCardTab(owner)[4];
            int savedMoney = owner.money;
            var transportSelection = owner.Ai;
            try
            {
                owner.money = 1000;
                owner.Ai = owner.Ai with { Policy = owner.Ai.Policy with { CardTargetsPerCategory = 1 } };
                definitions.cardDefsById.Add((int)transportId, transportDefinition);
                tab.Add(transportId);
                using var capture = Capture();
                var carrier = capture.Snapshot.TransportCards.FirstOrDefault(c => c.Area == 0 && c.Buff == (int)CARRIER);
                Check(carrier != null, "capture preserves a safe rear coastal transport candidate outside frontline enhancement sites");
                var coastalBoard = capture.Snapshot with { Policy = capture.Snapshot.Policy with
                    { PlanningNodes = 256, CombatDepth = 0 } };
                Check(TacticalPlanner.Plan(coastalBoard, new(), CancellationToken.None).Proposals.Any(p =>
                    p.Card?.Id == (int)transportId && p.Sequence?.Commands.Count == 2),
                    "a verified rear-coast mission survives the shared search quota and keeps card-plus-embarkation together");
                var mission = TacticalTransportPlanner.Plan(new(capture.Snapshot, CancellationToken.None),
                    [capture.Snapshot.Areas[0]], new double[4], new()).Single(p => p.Card?.Id == (int)transportId);
                var batch = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    mission.Sequence.Commands, followCamera: false);
                Check(Poll(batch)?.Action?.actionType == ActionNode.CARD_NODE,
                    "a coastal mission starts by submitting its transportation card");
                owner.UseCard(transportDefinition, 0, 0); manager.ActionRevision++;
                var seaHop = Poll(batch)?.Action;
                Check(passenger.HasCard(CARRIER) && seaHop?.actionType == ActionNode.MOVE_NODE && seaHop.targetAreaId == 1,
                    "actual card use is immediately followed by the legal embarkation hop without a new worker plan");
                var unplannedEmbarkation = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    [new(AiAction.Move, 0, 1, carrier.UnitKey, 1)], followCamera: false);
                Check(Poll(unplannedEmbarkation) == null,
                    "an ordinary move sequence cannot initiate an unplanned sea crossing even after transport was purchased");
                var guardOwner = scene.GetArea(3).country;
                scene.GetArea(3).country = manager.allCountry[1];
                var changedCoast = new TacticalOrderBatch(manager, scene, owner, capture.Snapshot, capture.Bindings,
                    [new(AiAction.Move, 0, 1, carrier.UnitKey, 1, Embarkation: true)], followCamera: false);
                Check(Poll(changedCoast) == null,
                    "the final live embarkation guard stops a previously planned voyage when hostile land appears adjacent");
                scene.GetArea(3).country = guardOwner;
                Layout([[1, 2], [0, 2], [0, 1]], [1, 0, 0]);
                scene.GetArea(2).info.sea = true;
                scene.GetArea(0).AddArmy(Unit(manager.allCountry[1], 4), false);
                var blockader = Unit(owner, 5);
                var landGuard = Unit(owner, 3);
                scene.GetArea(1).AddArmy(blockader, true);
                scene.GetArea(1).AddArmy(landGuard, true);
                using (var ringCapture = Capture())
                {
                    var ring = TacticalCoastalEncirclement.Plan(new(ringCapture.Snapshot, CancellationToken.None),
                        [ringCapture.Snapshot.Areas[1]], new double[3], new(), [])
                        .First(p => p.UnitKey == ringCapture.Snapshot.Areas[1].Units[0].Key);
                    var ringBatch = new TacticalOrderBatch(manager, scene, owner, ringCapture.Snapshot,
                        ringCapture.Bindings, ring.Sequence.Commands, followCamera: false);
                    Check(Poll(ringBatch)?.Action?.actionType == ActionNode.CARD_NODE,
                        "a verified local blockade may purchase transport even with an adjacent hostile land objective");
                    owner.UseCard(transportDefinition, 1, 0); manager.ActionRevision++;
                    Check(Poll(ringBatch)?.Action?.targetAreaId == 2,
                        "the paired transport purchase is followed by direct embarkation to the missing sea flank");
                    var ringMove = ring.Sequence.Commands[1];
                    scene.GetArea(1).RemoveArmy(landGuard);
                    var brokenRing = new TacticalOrderBatch(manager, scene, owner, ringCapture.Snapshot,
                        ringCapture.Bindings, [ringMove], followCamera: false);
                    Check(Poll(brokenRing) == null,
                        "live blockade revalidation cancels embarkation after its land-side guard disappears");
                }
                const int coasts = 20;
                var links = Enumerable.Range(0, coasts).Select(i => new[] { i - 1, i + 1 }
                    .Where(n => n >= 0 && n < coasts).Append(coasts + i)
                    .Concat(i == 0 ? new[] { coasts * 2 + 1 } : []).ToArray()).ToList();
                links.AddRange(Enumerable.Range(0, coasts).Select(i => new[] { i - 1, i + 1 }
                    .Where(n => n >= 0 && n < coasts).Select(n => n + coasts).Append(i)
                    .Concat(i == coasts - 1 ? new[] { coasts * 2 } : []).ToArray()));
                links.Add([coasts * 2 - 1]); links.Add([0]);
                Layout(links.ToArray(), Enumerable.Range(0, coasts * 2 + 2).Select(i => i == coasts * 2 ? 1 : 0).ToArray());
                foreach (int id in Enumerable.Range(coasts, coasts)) scene.GetArea(id).info.sea = true;
                scene.GetArea(coasts * 2 + 1).info.areaType = CAPITAL;
                foreach (int id in Enumerable.Range(0, coasts)) scene.GetArea(id).AddArmy(Unit(owner, 5), false);
                scene.GetArea(coasts * 2 + 1).AddArmy(Unit(owner, 2), false);
                using var fleetCapture = Capture();
                Check(fleetCapture.Snapshot.TransportCards.Length == coasts,
                    "every eligible coast remains visible beyond the old sixteen-target and generic enhancement caps");
                var fleet = TacticalPlanner.Plan(fleetCapture.Snapshot, new(), CancellationToken.None).Proposals
                    .Where(p => p.Card?.Id == (int)transportId).ToArray();
                Check(fleet.Select(p => p.Source).Distinct().Count() >= 15
                    && fleet.All(p => p.Sequence?.Commands.Count == 2),
                    "a connected twenty-coast region can launch its mobile force together while retaining regional and capital guards");
            }
            finally
            {
                tab.Remove(transportId); definitions.cardDefsById.Remove((int)transportId);
                owner.SetCardTimes((int)transportId, 0); owner.SetCardRound((int)transportId, 0); owner.money = savedMoney;
                owner.Ai = transportSelection;
            }
            var cityId = (CARD_ID)990022;
            var cityDefinition = new CardDef { id = cityId, key = "execution-test-city",
                type = DEVELOPMENT_TYPE_CARD, tech = 0, price = 10 };
            cityDefinition.effects.Add(new AreaStructureEffectDef { type = "area-structure",
                slot = AreaStructureSlot.CONSTRUCTION, structure = CITY,
                operation = CardEffectOperation.ADJUST, levelDelta = 1 });
            var cityTab = definitions.GetCardTab(owner)[3];
            var economySelection = owner.Ai;
            int economyMoney = owner.money;
            try
            {
                owner.money = 1000;
                owner.Ai = owner.Ai with { Policy = owner.Ai.Policy with { CardTargetsPerCategory = 1 } };
                definitions.cardDefsById.Add((int)cityId, cityDefinition);
                cityTab.Add(cityId);
                Layout([[], [], []], [0, 0, 0]);
                scene.GetArea(0).info.constructionType = CITY;
                scene.GetArea(0).info.constructionLevel = MAX_CITY_LEVEL;
                scene.GetArea(1).info.constructionType = AIRPORT;
                scene.GetArea(1).info.constructionLevel = 1;
                scene.GetArea(2).info.constructionType = CITY;
                scene.GetArea(2).info.constructionLevel = 1;
                var economyBudget = new AiBudgetState { OpeningMoney = owner.money };
                for (int level = 1; level < MAX_CITY_LEVEL; level++)
                {
                    using var nextUpgrade = Capture();
                    var upgrade = TacticalPlanner.Plan(nextUpgrade.Snapshot, economyBudget, CancellationToken.None)
                        .Proposals.FirstOrDefault(p => p.Card?.Id == (int)cityId);
                    Check(upgrade?.Target == 2 && nextUpgrade.Snapshot.Cards.Single(c => c.Id == (int)cityId).TaxGain == 5,
                        $"rear construction finds level {level + 1} upgrade despite full-level and incompatible sites filling generic candidates");
                    owner.UseCard(cityDefinition, 2, 0); manager.ActionRevision++;
                    economyBudget.MoneySpent[(int)AiSpend.Construction] += 10;
                    Check(scene.GetArea(2).info.constructionLevel == level + 1,
                        $"a real rear city purchase advances to level {level + 1} and can be replanned again");
                }
                using var finished = Capture();
                Check(!finished.Snapshot.Cards.Any(c => c.Id == (int)cityId),
                    "rear city upgrading stops at the actual construction level limit");
            }
            finally
            {
                cityTab.Remove(cityId); definitions.cardDefsById.Remove((int)cityId);
                owner.SetCardTimes((int)cityId, 0); owner.SetCardRound((int)cityId, 0);
                owner.money = economyMoney; owner.Ai = economySelection;
            }
            Layout([[1], [0]], [0, 1]);
            var full = Unit(owner, 4);
            var woundedOne = Unit(owner, 3); woundedOne.hp = 20;
            var woundedTwo = Unit(owner, 5); woundedTwo.hp = 60;
            scene.GetArea(0).AddArmy(full, true); scene.GetArea(0).AddArmy(woundedOne, true);
            scene.GetArea(0).AddArmy(woundedTwo, true);
            using (var improvementCapture = Capture())
            {
                var supply = new CardDef { key = "preview-group-supply" };
                supply.effects.Add(new ArmyHealthEffectDef { type = "buff-army", target = BuffArmyTarget.ALL,
                    packedAmount = 0x8064 });
                var before = improvementCapture.Snapshot.Areas[0];
                var restored = improvementCapture.PreviewImprovement(supply, scene.GetArea(0), before, 0);
                Check(restored.Units.Count == 2 && restored.Units.All(u => u.Hp == u.MaxHp)
                    && woundedOne.hp == 20 && woundedTwo.hp == 60,
                    "group health preview resolves every wounded unit without changing the live stack");
                Check(ReferenceEquals(restored, improvementCapture.PreviewImprovement(supply, scene.GetArea(0), before, 0)),
                    "an unchanged card target reuses the detached improvement preview");
                var promotion = new CardDef { key = "preview-promotion" };
                promotion.effects.Add(new ArmyLevelEffectDef { type = "buff-army", target = BuffArmyTarget.FRONT, levels = 1 });
                var promoted = improvementCapture.PreviewImprovement(promotion, scene.GetArea(0), before, 0).Units.Single();
                Check(promoted.Level == 1 && promoted.AttackBonus > before.Units[0].AttackBonus && full.level == 0,
                    "promotion preview uses real level abilities without upgrading the live unit");
                var commander = new CardDef { key = "preview-commander" };
                commander.effects.Add(new UnitBuffEffectDef { type = "buff-army", target = BuffArmyTarget.SELECTED,
                    buff = UnitBuffKind.COMMANDER });
                bool alive = owner.commanderAlive;
                SetRandSeed(741); int nextRandom = GetRand(); SetRandSeed(741);
                var commanded = improvementCapture.PreviewImprovement(commander, scene.GetArea(0), before, 1).Units.Single();
                Check((commanded.Cards & (1 << (int)COMMANDER)) != 0 && !woundedOne.HasCard(COMMANDER)
                    && owner.commanderAlive == alive && GetRand() == nextRandom,
                    "commander preview provides actual capability changes without dialogue RNG or country side effects");
            }
            var airborneId = (CARD_ID)990023;
            const int airborneArmyId = 990030;
            var airborneDefinition = Unit(owner, 7).basicAbilities;
            airborneDefinition.id = airborneArmyId; airborneDefinition.hp = 127; airborneDefinition.armyType = "infantry";
            var airborneCard = new CardDef { id = airborneId, key = "execution-bound-airborne",
                type = AIR_FORCE_TYPE_CARD, tech = 0, price = 10 };
            airborneCard.effects.Add(new AirborneDeployEffectDef { type = "airborne-deploy",
                armyTypeId = airborneArmyId, capture = true });
            var airborneTab = definitions.GetCardTab(owner)[2];
            int airborneMoney = owner.money;
            int medal = owner.GetWarMedalLevel(INFANTRY_MEDAL);
            try
            {
                definitions.armyDefsById.Add(airborneArmyId, airborneDefinition);
                definitions.cardDefsById.Add((int)airborneId, airborneCard); airborneTab.Add(airborneId);
                owner.money = 1000; owner.SetWarMedalLevel(INFANTRY_MEDAL, 3);
                Layout([[1], [0, 2], [1], []], [0, 0, 1, 1]);
                scene.GetArea(1).info.sea = true;
                scene.GetArea(0).info.constructionType = AIRPORT; scene.GetArea(0).info.constructionLevel = 1;
                scene.GetArea(3).info.armyPos[0] = 1000;
                scene.GetArea(0).AddArmy(Unit(owner, 3), false);
                using var airborneCapture = Capture();
                var landing = airborneCapture.Snapshot.Cards.Single(c => c.Id == (int)airborneId);
                Check(landing.Area == 2 && landing.Deployment?.Capture == true
                    && landing.Recruit.Definition.id == airborneArmyId && landing.Recruit.Hp == 127
                    && landing.Recruit.Level == 0 && landing.Recruit.Cards == 0,
                    "airborne capture reads its bound unit and does not invent normal-recruitment medal bonuses");
                var airborneController = new TacticalAiController(manager, scene);
                var landingDeadline = System.Diagnostics.Stopwatch.StartNew();
                AiPoll airbornePoll;
                do
                {
                    airbornePoll = airborneController.Poll(owner);
                    if (landingDeadline.ElapsedMilliseconds > 5000) throw new InvalidOperationException("Airborne plan timed out");
                    if (airbornePoll.Pending) Thread.Yield();
                } while (airbornePoll.Pending);
                Check(airbornePoll.Action?.actionType == ActionNode.CARD_NODE
                    && airbornePoll.Action.cardId == airborneId && airbornePoll.Action.targetAreaId == 2,
                    "the real AI controller can submit a legal airborne mission onto foreign land across sea");
                airborneController.Reset();
                owner.UseCard(airborneCard, 2, 0);
                Check(scene.GetArea(2).country == owner && scene.GetArea(2).armyDrafting?.basicAbilities.id == airborneArmyId
                    && scene.GetArea(2).armyDrafting.hp == landing.Recruit.Hp && scene.GetArea(2).armyDrafting.level == 0,
                    "actual airborne deployment matches the preview's ownership payload HP and level");
            }
            finally
            {
                airborneTab.Remove(airborneId); definitions.cardDefsById.Remove((int)airborneId);
                definitions.armyDefsById.Remove(airborneArmyId);
                owner.SetCardTimes((int)airborneId, 0); owner.SetCardRound((int)airborneId, 0);
                owner.money = airborneMoney; owner.SetWarMedalLevel(INFANTRY_MEDAL, medal);
            }
            Layout([[1], [0]], [0, 0]);
            var changing = Unit(owner, 4);
            var unchanged = Unit(owner, 3);
            scene.GetArea(0).AddArmy(changing, true); scene.GetArea(0).AddArmy(unchanged, true);
            var observationContext = new TacticalCaptureContext();
            using (var before = Capture(observationContext))
            {
                changing.hp--;
                using var after = Capture(observationContext);
                Check(!ReferenceEquals(before.Snapshot.Areas[0], after.Snapshot.Areas[0])
                    && !ReferenceEquals(before.Snapshot.Areas[0].Units[0], after.Snapshot.Areas[0].Units[0])
                    && ReferenceEquals(before.Snapshot.Areas[0].Units[1], after.Snapshot.Areas[0].Units[1]),
                    "incremental observation replaces only the changed unit record inside a changed stack");
                Check(before.Snapshot.Areas[0].Units[0].Hp == 100 && after.Snapshot.Areas[0].Units[0].Hp == 99,
                    "allocation reduction never mutates a previously published worker snapshot");
                unchanged.AddCard(ASSAULT);
                using var buffed = Capture(observationContext);
                Check(buffed.Snapshot.Areas[0].Units[1].AttackBonus > after.Snapshot.Areas[0].Units[1].AttackBonus,
                    "unit-record reuse still observes new tactics and recalculated attack bonuses");
                scene.GetArea(1).info.enable = false;
                using var switched = Capture(observationContext);
                Check(!switched.Snapshot.Areas[1].Enabled
                    && ReferenceEquals(switched.Snapshot.Areas[0], buffed.Snapshot.Areas[0]),
                    "area-record reuse observes switch changes without reallocating an unrelated stack");
            }
            Layout([[1], [0]], [0, 0]);
            var resting = Unit(owner, 3); scene.GetArea(0).AddArmy(resting, false);
            var controller = new TacticalAiController(manager, scene);
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            AiPoll cleanup;
            bool returnedStaleAction = false;
            do
            {
                cleanup = controller.Poll(owner);
                returnedStaleAction |= cleanup.Action != null;
                if (deadline.ElapsedMilliseconds > 5000) throw new InvalidOperationException("Cleanup did not complete");
                if (cleanup.Pending) Thread.Yield();
            } while (cleanup.Pending);
            Check(!resting.active && !returnedStaleAction && cleanup.Action == null,
                "controller cleanup never dispatches a stale pre-batch hold or stack-slot command");
            controller.Reset();
            Layout([[1], [0]], [0, 0]);
            var firstGuard = Unit(owner, 3); firstGuard.hp = 100; firstGuard.active = false;
            var lastGuard = Unit(owner, 2); lastGuard.hp = 20; lastGuard.active = false;
            var middleGuard = Unit(owner, 4); middleGuard.hp = 70; middleGuard.active = false;
            scene.GetArea(0).AddArmy(firstGuard, true);
            scene.GetArea(0).AddArmy(lastGuard, true);
            scene.GetArea(0).AddArmy(middleGuard, true);
            var sortingController = new TacticalAiController(manager, scene);
            deadline.Restart();
            do
            {
                cleanup = sortingController.Poll(owner);
                if (deadline.ElapsedMilliseconds > 5000) throw new InvalidOperationException("Stack sorting did not finish");
                if (cleanup.Pending) Thread.Yield();
            } while (cleanup.Pending);
            Check(scene.GetArea(0).GetArmy(0) == firstGuard && scene.GetArea(0).GetArmy(1) == middleGuard
                && scene.GetArea(0).GetArmy(2) == lastGuard,
                "controller executes complete HP ordering with an already-correct first unit");
            sortingController.Reset();
            int infantryMedal = owner.GetWarMedalLevel(INFANTRY_MEDAL);
            try
            {
                owner.SetWarMedalLevel(INFANTRY_MEDAL, 3);
                var recruitDefinition = Unit(owner, 3).basicAbilities;
                recruitDefinition.armyType = "infantry";
                var draftCard = new CardDef { type = ARMY_TYPE_CARD, price = 50, industry = 10 };
                int count = scene.GetArea(0).armyCount;
                using var previewCapture = new TacticalCapture(manager, scene, owner);
                var recruit = previewCapture.PreviewDraft(draftCard, recruitDefinition, scene.GetArea(0), count);
                Check(recruit.Level == 2 && recruit.AttackBonus == 2 && recruit.Defence == 2
                    && (recruit.Cards & (1 << (int)ASSAULT)) != 0
                    && (recruit.Cards & (1 << (int)DEFENCE)) != 0,
                    "draft preview includes the actual level-two infantry medal and both tactics bonuses");
                Check(scene.GetArea(0).armyCount == count && scene.GetArea(0).armyDrafting == null,
                    "recruit bonus preview creates no live army or drafting animation");
            }
            finally { owner.SetWarMedalLevel(INFANTRY_MEDAL, infantryMedal); }
            void PendingAttack()
            {
                owner.action.actionType = CountryAction.ATTACK_ACTION;
                owner.action.startAreaId = 0; owner.action.targetAreaId = 1;
                owner.actionTimer = 0; owner.actionWaitCamera = false;
            }
            manager.AIAction = true;
            PendingAttack();
            Check(owner.CanAdvanceAiWithoutTime(), "a finished tactical presentation permits a zero-time execution step");
            owner.Update(0);
            Check(owner.IsActionFinish(), "a zero-time continuation can finish a ready action without advancing game clocks");
            PendingAttack(); scene.GetArea(1).armyMovingIn = resting;
            Check(!owner.CanAdvanceAiWithoutTime(), "zero-time execution never bypasses an actual moving unit");
            scene.GetArea(1).armyMovingIn = null; owner.FinishAction();
            PendingAttack(); owner.Update(.001f);
            Check(owner.IsActionFinish(), "tactical execution adds no fixed pause after real work finishes");
            PendingAttack(); owner.Update(.1f);
            Check(owner.IsActionFinish(), "tactical actions avoid the legacy fixed 0.6-second pause");
            PendingAttack(); scene.GetArea(1).armyMovingIn = resting; owner.Update(1);
            Check(!owner.IsActionFinish(), "accelerated tactical actions still wait for actual scene animation completion");
            scene.GetArea(1).armyMovingIn = null; owner.FinishAction();
            owner.Ai = AiSelection.Legacy;
            PendingAttack(); owner.Update(.1f);
            Check(owner.IsActionFinish(), "legacy AI shares the same automatic execution timing as tactical AI");
            owner.FinishAction(); owner.Ai = new("tactical-v2", selection.Policy); manager.AIAction = false; owner.ai = false;
            PendingAttack(); owner.Update(.1f);
            Check(!owner.IsActionFinish(), "a manually controlled country keeps normal timing even if its hosting policy is tactical");
        }
        finally
        {
            owner.FinishAction(); owner.ai = ai;
            owner.Ai = selection; manager.AIAction = hosting;
            owner.AiCampaign = forceCampaign;
            manager.localHost = localHost;
            manager.SkipMode = skipMode;
            manager.ActionRevision = revision;
            scene.areaList.Clear(); scene.areaList.AddRange(savedAreas); scene.areaCount = savedCount; scene.adjoin = savedLinks;
            foreach (var (country, areas) in countryAreas) { country.areaIdList.Clear(); country.areaIdList.AddRange(areas); }
        }
        return checks;
    }
}
