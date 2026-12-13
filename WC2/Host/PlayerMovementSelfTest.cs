namespace WC2;

/// <summary>Headless graph and route tests; no renderer, global scene or AI driver required.</summary>
internal static class PlayerMovementSelfTest
{
    private static CArmy liveArmy;
    private static int liveSource, liveTarget;
    private static bool liveAttack;

    /// <summary>Temporary Playground fixture using the real scene, input handler and animations.</summary>
    public static void Live(string mode)
    {
        var scene = g_Scene;
        var game = (CGameState)CStateManager.Instance().currentState;
        if (mode == "save-reload")
        {
            var manager = g_GameManager;
            manager.SaveGame("game2.sav");
            if (manager.MovementUndo == null) throw new InvalidOperationException("No checkpoint before saving");
            manager.MovementUndo = null;
            manager.LoadGame("playground/game2.sav");
            manager.RealLoadGame("playground/game2.sav");
            if (manager.MovementUndo == null || !manager.MovementUndo.IsValid(scene, manager))
                throw new InvalidOperationException("Saved movement checkpoint was not rebound to the loaded scene");
            game.UnselectArea();
            if (!game.UndoPlayerMovement()) throw new InvalidOperationException("Loaded checkpoint could not undo movement");
            liveArmy = scene.GetArea(liveSource).GetArmy(0);
            if (liveArmy == null || liveArmy.movement != liveArmy.basicAbilities.movement)
                throw new InvalidOperationException("Loaded undo did not restore action points");
            // Overwriting the same slot after undo must remove the old extension.
            manager.SaveGame("game2.sav");
            manager.LoadGame("playground/game2.sav");
            manager.RealLoadGame("playground/game2.sav");
            if (manager.MovementUndo != null) throw new InvalidOperationException("Save slot retained stale undo history");
            Log("PASS movement undo survives save/load and slot overwrite removes stale history");
            return;
        }
        if (mode == "classic")
        {
            g_GameSettings.enhancedMovement = false;
            game.SelectArea(liveSource);
            if (scene.SelectedMovementRange.Destinations.Any(id => !scene.CheckAdjacent(liveSource, id))
                || scene.SelectedMovementRange.AttackOrigins.Values.Any(id => id != liveSource))
                throw new InvalidOperationException("Classic mode leaked multi-step actions");
            Log("PASS disabled option restores adjacent-only movement and original attack origins");
            return;
        }
        if (mode == "sea")
        {
            game.UnselectArea();
            var water = scene.areaList.Where(a => a.info.sea).OrderByDescending(a => scene.DocumentMap.Geometry.Regions[a.id].Bounds.Width * scene.DocumentMap.Geometry.Regions[a.id].Bounds.Height).ToArray();
            foreach (var area in water) area.info.enable = false;
            var point = scene.DocumentMap.Anchor(water[0].id);
            scene.camera.SetPosAndScale(point.X, point.Y, 2);
            return;
        }
        if (mode == "undo")
        {
            if (!game.MovementUndoButton.IsShown)
                throw new InvalidOperationException("Undo button missing after movement");
            game.MovementUndoButton.GetAbsRect(out var bounds);
            ecGame.ecTouchBegin(bounds.x + bounds.w * .5f, bounds.y + bounds.h * .5f, 1);
            ecGame.ecTouchEnd(bounds.x + bounds.w * .5f, bounds.y + bounds.h * .5f, 1);
            if (scene.GetArea(liveSource).GetArmy(0) != liveArmy || liveArmy.movement != liveArmy.basicAbilities.movement
                || game.MovementUndoButton.IsShown || game.guiAttackBox.IsShown || game.UndoPlayerMovement())
                throw new InvalidOperationException("Single movement undo did not restore exact state or was repeatable");
            Log("PASS bottom undo button restores the complete route and movement points exactly once");
            return;
        }
        if (mode == "no-undo")
        {
            if (game.MovementUndoButton.IsShown || game.UndoPlayerMovement())
                throw new InvalidOperationException("Undo still available after combat");
            Log("PASS movement undo remains hidden after combat");
            return;
        }
        if (mode == "confirm")
        {
            game.OnEvent(Event.Button(game.guiAttackBox.buttonOk));
            if (game.UndoPlayerMovement())
                throw new InvalidOperationException("Attack did not invalidate movement undo");
            Log("PASS confirming attack invalidates the preceding movement checkpoint");
            return;
        }
        if (mode == "enemy-check")
        {
            if (scene.GetArea(liveSource).GetArmy(0) != liveArmy || liveArmy.movement != 0 || liveArmy.active)
                throw new InvalidOperationException("Enemy inspection allowed a unit action");
            Log("PASS clicking an enemy preview target cannot move or activate the enemy unit");
            return;
        }
        if (mode == "check")
        {
            bool found = scene.areaList.Any(a => a.GetArmy(0) == liveArmy && a.id != liveSource);
            if (!found || (liveAttack ? !game.guiAttackBox.IsShown || liveArmy.movement <= 0
                    : scene.GetArea(liveTarget).GetArmy(0) != liveArmy || liveArmy.movement != 0))
                throw new InvalidOperationException("Live movement/attack route did not complete");
            Log("PASS real input and movement animations complete the route" + (liveAttack ? " and open attack confirmation" : ""));
            return;
        }
        if (mode == "click")
        {
            var point = scene.DocumentMap.Anchor(liveTarget);
            float x = (point.X - scene.camera.centerPos[0]) * scene.camera.scale + ecGraphics.Instance().screenW / 2f;
            float y = (point.Y - scene.camera.centerPos[1]) * scene.camera.scale + ecGraphics.Instance().screenH / 2f;
            game.TouchBegin(x, y, 0);
            game.TouchEnd(x, y, 0);
            return;
        }
        if (game.guiBegin.IsShown)
            game.guiBegin.OnEvent(Event.Button(game.guiBegin.buttonOk));
        var player = g_GameManager.GetPlayerCountry();
        var foreign = g_GameManager.allCountry.First(c => c != player && c.ai);
        g_GameSettings.enhancedMovement = true;
        var owner = mode == "enemy" ? foreign : player;
        liveAttack = mode == "attack";
        int source = scene.areaList.OrderBy(a => Math.Abs(a.id - scene.areaCount / 2)).First(a => a.info.enable && !a.info.sea && !UnitMovementRange.IsBusy(a)
            && scene.BFS(a.id, 3, node => node.depth == 3).Any(id => !scene.GetArea(id).info.sea)).id;
        var depth = new Dictionary<int, int> { [source] = 0 };
        var queue = new Queue<int>();
        queue.Enqueue(source);
        while (queue.TryDequeue(out int id))
        {
            if (depth[id] == 3) continue;
            for (int i = 0; i < scene.GetNumAdjacentAreas(id); i++)
            {
                var next = scene.GetAdjacentArea(id, i);
                if (!next.info.enable || next.info.sea || depth.ContainsKey(next.id)) continue;
                depth.Add(next.id, depth[id] + 1);
                queue.Enqueue(next.id);
            }
        }
        liveSource = source;
        liveTarget = depth.First(p => p.Value == 3).Key;
        foreach (int id in depth.Keys)
        {
            var area = scene.GetArea(id);
            area.ClearAllArmy();
            area.country?.RemoveArea(id);
            area.country = owner;
            owner.AddArea(id);
        }
        var def = CObjectDef.Instance().armyDefsById.Values.First(a => a.name == "de-panzer");
        liveArmy = new CArmy();
        liveArmy.Init(def, owner);
        liveArmy.active = mode != "enemy";
        liveArmy.movement = mode == "enemy" ? 0 : def.movement;
        scene.GetArea(source).AddArmy(liveArmy, false);
        if (liveAttack || mode == "enemy")
        {
            var target = scene.GetArea(liveTarget);
            owner.RemoveArea(liveTarget);
            target.country = mode == "enemy" ? player : foreign;
            target.country.AddArea(liveTarget);
            var defender = new CArmy();
            defender.Init(def, target.country);
            target.AddArmy(defender, false);
        }
        var center = (scene.DocumentMap.Anchor(source) + scene.DocumentMap.Anchor(liveTarget)) / 2;
        scene.camera.SetPosAndScale(center.X, center.Y, 2);
        game.SelectArea(source);
        var preview = scene.SelectedMovementRange;
        if (preview == null || !preview.Destinations.Any(id => preview.Previous[id] != source))
            throw new InvalidOperationException("Missing multi-step arrow preview");
        if (mode == "enemy" && (liveArmy.active || liveArmy.movement != 0 || !preview.AttackOrigins.ContainsKey(liveTarget)))
            throw new InvalidOperationException("Enemy preview changed the unit or omitted its attack range");
        Log($"PASS {mode} preview: {preview.Destinations.Count} move targets, {preview.AttackOrigins.Count} attack targets; {liveSource}->{liveTarget}");
    }

    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string reason)
        {
            if (!value) throw new InvalidOperationException(reason);
            checks++;
            Console.WriteLine("PASS " + reason);
        }
        var owner = new CCountry { alliance = 'a' };
        var enemy = new CCountry { alliance = 'b', ai = true };
        var ally = new CCountry { alliance = 'a' };
        var definition = new ArmyDef { movement = 3 };
        definition.combat.attack.range = new ArmyCombatRange
        {
            minRange = 1000, maxRange = 1000, maxInclusive = true
        };
        var unit = new CArmy { basicAbilities = definition, country = owner, movement = 3, active = true };
        // A line with one alternate branch: 0-1-2-3-4 and 0-5-2.
        int[][] links = [[1, 5], [0, 2], [1, 3, 5], [2, 4], [3], [0, 2]];
        var scene = new CScene { areaCount = links.Length, adjoin = new int[17 * links.Length] };
        for (int id = 0; id < links.Length; id++)
        {
            scene.areaList.Add(new CArea { id = id, country = owner, info = new AreaInfo { enable = true } });
            scene.adjoin[id * 17] = links[id].Length;
            links[id].CopyTo(scene.adjoin, id * 17 + 1);
        }
        scene.GetArea(0).army[0] = unit;
        scene.GetArea(0).armyCount = 1;
        UnitMovementRange Search(int budget = 3) => UnitMovementRange.Search(scene, 0, unit, budget);
        var range = Search();
        Check(range.PathTo(3).SequenceEqual(new[] { 1, 2, 3 }), "BFS chooses one shortest predecessor route");
        Check(!range.CanReach(0) && !range.CanReach(4) && range.Remaining[3] == 0, "source excluded and movement budget respected");
        Check(range.Previous[2] == 1 && range.Previous[3] == 2, "arrows connect predecessor to destination instead of radiating from source");
        Check(range.ContinuesFrom(1) && range.ContinuesFrom(2) && !range.ContinuesFrom(3), "only terminal movement arrows animate; intermediate segments remain fully extended");
        Check(range.RemainingAfterOperation(scene, unit, 2) == 1 && range.RemainingAfterOperation(scene, unit, 3) == 0,
            "movement brightness uses the actual remaining balance, including nonadjacent destinations");
        Check(unit.movement == 3 && unit.active && scene.GetArea(2).country == owner, "range search never mutates units or ownership");
        scene.GetArea(1).info.enable = false;
        Check(Search().PathTo(3).SequenceEqual(new[] { 5, 2, 3 }), "disabled areas are avoided using an alternate route");
        scene.GetArea(5).info.enable = false;
        Check(!Search().CanReach(2), "disabled choke points block distant destinations");
        scene.GetArea(1).info.enable = scene.GetArea(5).info.enable = true;
        scene.GetArea(2).info.enable = false;
        var leaf = Search();
        Check(!leaf.ContinuesFrom(1) && leaf.RemainingAfterOperation(scene, unit, 1) == 2,
            "a graph leaf stays bright when movement remains; leaf depth does not imply exhaustion");
        scene.GetArea(2).info.enable = true;
        scene.GetArea(2).country = enemy;
        scene.GetArea(2).armyCount = 1;
        scene.GetArea(2).army[0] = new CArmy { basicAbilities = definition, country = enemy };
        Check(!Search().CanReach(2) && !Search().CanReach(3), "occupied enemy territory cannot be traversed");
        range = Search();
        range.FindAttackOrigins(scene, unit, owner);
        Check(range.AttackOrigins[2] == 1, "move then attack chooses a reachable firing position with movement left");
        Check(range.RemainingAfterOperation(scene, unit, 2) == 1,
            "attack marker includes approach movement and attack cost");
        scene.GetArea(2).installationType = ENTRENCHMENT;
        Check(range.RemainingAfterOperation(scene, unit, 2) == 0, "entrenchment makes the attack dark even with multiple movement points");
        definition.combat.traits |= ARMY_COMBAT_TRAIT_CROSS_ENTRENCHMENT;
        Check(range.RemainingAfterOperation(scene, unit, 2) == 1, "cross-entrenchment trait preserves movement in the same preview");
        definition.combat.traits = 0;
        scene.GetArea(2).installationType = NO_INSTALLATION;
        Check(range.ContinuesFrom(1) && !range.ContinuesFrom(5), "attack continuation makes its firing position intermediate; unused branch remains terminal");
        var shortRange = Search(1);
        shortRange.FindAttackOrigins(scene, unit, owner);
        Check(!shortRange.AttackOrigins.ContainsKey(2), "no move then attack after exhausting movement");
        scene.GetArea(2).country = ally;
        range = Search();
        range.FindAttackOrigins(scene, unit, owner);
        Check(!range.CanReach(2) && !range.AttackOrigins.ContainsKey(2), "allied garrisons block passage and cannot be attacked");
        scene.GetArea(2).country = enemy;
        scene.GetArea(2).armyCount = 0;
        Check(Search().CanReach(3), "empty foreign territory can be crossed before actual capture");
        scene.GetArea(2).country = owner;
        scene.GetArea(2).armyCount = AREA_RENDER_ARMY_LIMIT;
        Check(!Search().CanReach(2), "full friendly stacks block the route");
        scene.GetArea(2).armyCount = 0;
        scene.GetArea(2).info.sea = true;
        Check(!Search().CanReach(2), "land units require transport to enter sea");
        unit.AddCard(ARMY_CARD.CARRIER);
        Check(Search().CanReach(2) && Search().Remaining[2] == 0 && !Search().CanReach(3), "sea entry exhausts movement and stops expansion");
        scene.GetArea(2).info.sea = false;
        scene.GetArea(0).info.sea = true;
        Check(Search().CanReach(1) && !Search().CanReach(2), "sea departure also exhausts movement");
        scene.GetArea(0).info.sea = false;
        scene.GetArea(2).armyMovingIn = unit;
        Check(!Search().CanReach(2), "moving and drafting destinations are excluded");
        scene.GetArea(2).armyMovingIn = null;

        var order = new PlayerMovementOrder();
        Check(!order.Begin(scene, owner, 0, 3, 1, enhanced: false), "classic mode cannot execute a distant move");
        Check(order.Begin(scene, owner, 0, 1, 1, enhanced: false), "classic mode still supports normal adjacent movement orders");
        order.Cancel();
        Check(!order.Begin(scene, enemy, 0, 3, 1), "enemy actions are rejected even with a valid destination");
        Check(order.Begin(scene, owner, 0, 3, 1), "player may click a distant reachable area directly");
        int submitted = 0;
        void Submit(CountryAction action)
        {
            Check(action.actionType == CountryAction.MOVE_ACTION && scene.CheckAdjacent(action.startAreaId, action.targetAreaId), "route emits ordinary adjacent MOVE actions");
            Check(UnitMovementRange.CanStep(scene, action.startAreaId, action.targetAreaId, owner, unit), "every emitted hop uses shared movement validation");
            var from = scene.GetArea(action.startAreaId);
            var to = scene.GetArea(action.targetAreaId);
            from.armyCount = 0;
            from.army[0] = null;
            to.country = owner;
            to.army[0] = unit;
            to.armyCount = 1;
            unit.movement--;
            submitted++;
        }
        owner.action.actionType = CountryAction.MOVE_ACTION;
        order.Advance(scene, owner, 1, Submit);
        Check(submitted == 0, "next hop waits for the previous action to finish");
        owner.action.actionType = CountryAction.NO_ACTION;
        for (int i = 0; i < 4; i++) order.Advance(scene, owner, 1, Submit);
        Check(submitted == 3 && !order.IsActive && scene.GetArea(3).GetArmy(0) == unit && unit.movement == 0, "distant move completes all hops with exact cost");

        // Restore the start and make area 3 the enemy target, approached via area 2.
        scene.GetArea(3).army[0] = new CArmy { basicAbilities = definition, country = enemy };
        scene.GetArea(3).country = enemy;
        scene.GetArea(0).army[0] = unit;
        scene.GetArea(0).armyCount = 1;
        unit.movement = 3;
        int confirmedSource = -1, confirmedTarget = -1;
        Check(!order.Begin(scene, owner, 0, 3, 2, enhanced: false), "classic mode cannot execute move then attack");
        Check(order.Begin(scene, owner, 0, 3, 2), "occupied remote enemy target creates a move then attack order");
        for (int i = 0; i < 3; i++)
            order.Advance(scene, owner, 2, Submit, (from, to) => { confirmedSource = from; confirmedTarget = to; });
        Check(!order.IsActive && confirmedSource == 2 && confirmedTarget == 3 && unit.movement == 1, "attack confirmation opens only after arrival with action points remaining");
        Check(order.Begin(scene, owner, 2, 3, 2), "already in attack range does not require a move");
        int before = submitted;
        order.Advance(scene, owner, 2, Submit, (from, to) => confirmedSource = from);
        Check(submitted == before && confirmedSource == 2 && !order.IsActive, "direct attacks skip movement and use the same planner");
        Check(order.Begin(scene, owner, 2, 1, 2), "can plan another remaining move");
        order.Advance(scene, owner, 3, Submit);
        Check(!order.IsActive && submitted == before, "turn change cancels pending movement");
        Check(order.Begin(scene, owner, 2, 1, 3), "plan can be restarted after cancellation");
        scene.GetArea(1).info.enable = false;
        order.Advance(scene, owner, 3, Submit);
        Check(!order.IsActive && submitted == before, "changed destination is revalidated before any move");
        TestUndo(scene, owner, enemy, unit, Check);
        TestActionCosts(Check);
        Console.WriteLine($"Player movement: {checks} checks passed.");
    }

    private static void TestActionCosts(Action<bool, string> check)
    {
        var definition = new ArmyDef { movement = 4 };
        var unit = new CArmy { basicAbilities = definition, movement = 3 };
        var target = new CArea();
        check(ActionMovementRules.AfterAttack(unit, target, 3) == 2
            && ActionMovementRules.AfterAttack(unit, target, 1) == 0, "normal attacks pay one point and can either preserve or exhaust movement");
        definition.combat.movementRestoreAfterKill = 2;
        check(ActionMovementRules.SettleNormalBattle(3, false, 4, 2, true, 0, 0).Remaining == 4,
            "settlement applies configured kill refund and caps it at maximum movement");
        check(ActionMovementRules.SettleNormalBattle(3, false, 4, 2, true, 0, 1).Remaining == 3
            && ActionMovementRules.AfterAttack(unit, target, 3) == 2,
            "actual occupation has a separate cost while previews do not assume a conditional refund");
        target.installationType = ENTRENCHMENT;
        check(ActionMovementRules.SettleNormalBattle(3, true, 4, 2, true, 0, 0).Remaining == 0,
            "entrenchment exhaustion takes priority over a kill refund");
        definition.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
        definition.combat.attack.attackCost = 2;
        check(ActionMovementRules.CanAttack(unit, 2) && !ActionMovementRules.CanAttack(unit, 1),
            "air strikes require their full configured cost before launch");
        check(ActionMovementRules.AfterAttack(unit, target, 3) == 1
            && ActionMovementRules.AfterAttack(unit, target, 2) == 0,
            "yellow marker balance follows air strike cost without applying normal entrenchment rules");
        definition.combat.attack.attackCost = 0;
        check(ActionMovementRules.AfterAttack(unit, target, 3) == 0
            && ActionMovementRules.CanAttack(unit, 1), "air strike all-movement cost permits launch and exhausts the unit");
        check(ActionMovementRules.AfterAttack(unit, target, 3, airStrikeCost: 2) == 1,
            "air strike settlement retains the cost captured at launch");
        var owner = new CCountry { alliance = 'a' };
        var enemy = new CCountry { alliance = 'b' };
        var scene = new CScene { areaCount = 2, adjoin = new int[34] };
        scene.adjoin[0] = scene.adjoin[17] = 1;
        scene.adjoin[1] = 1; scene.adjoin[18] = 0;
        scene.areaList.Add(new CArea { id = 0, country = owner, info = new AreaInfo { enable = true } });
        scene.areaList.Add(new CArea { id = 1, country = enemy, armyCount = 1, info = new AreaInfo { enable = true } });
        definition.combat.attack.range.maxRange = 1000;
        definition.combat.attack.range.maxInclusive = true;
        definition.combat.attack.attackCost = 2;
        var range = UnitMovementRange.Search(scene, 0, unit, 3, adjacentOnly: true);
        range.FindAttackOrigins(scene, unit, owner, includeMovement: false);
        check(range.AttackOrigins.GetValueOrDefault(1, -1) == 0
            && range.RemainingAfterOperation(scene, unit, 1) == 1,
            "classic preview retains the actual movement balance for multi-point air strikes");
        definition.combat.attack.attackCost = 4;
        range.FindAttackOrigins(scene, unit, owner);
        check(range.AttackOrigins.Count == 0, "unaffordable air strikes are excluded from both immediate and approach targets");
        check(unit.movement == 3, "cost previews never mutate the real unit's movement");
    }

    private static void TestUndo(CScene scene, CCountry owner, CCountry enemy, CArmy unit, Action<bool, string> check)
    {
        var manager = new CGameManager { currentCountryIndex = 0, currentTurnNumMinusOne = 7 };
        manager.allCountry.AddRange(new[] { owner, enemy });
        owner.areaIdList.AddRange(new[] { 0, 1, 2, 4, 5 });
        enemy.areaIdList.Add(3);
        enemy.capitalIdList.Add(3);
        unit.movement = 2;
        unit.morale = (int)MORALE_HIGH;
        unit.moraleUpTurn = 2;
        unit.hp = 37;
        unit.maxHp = 97;
        unit.direction = -1;
        var checkpoint = new PlayerMovementUndo(scene, manager, owner, 2);
        var defender = scene.GetArea(3).GetArmy(0);
        // Emulate capture/conquest and the morale effects of movement outside the route.
        scene.GetArea(2).armyCount = 0;
        scene.GetArea(2).army[0] = null;
        scene.GetArea(3).army[0] = unit;
        scene.GetArea(3).country = owner;
        enemy.areaIdList.Clear();
        enemy.capitalIdList.Clear();
        enemy.defeated = true;
        unit.movement = 0;
        unit.direction = 1;
        unit.morale = (int)MORALE_UPSET;
        unit.moraleUpTurn = 0;
        manager.ActionRevision++;
        checkpoint.AcceptMove(manager.ActionRevision);
        check(checkpoint.Restore(scene, manager), "movement checkpoint restores after a completed route");
        check(scene.GetArea(2).GetArmy(0) == unit && scene.GetArea(3).GetArmy(0) == defender
            && scene.GetArea(3).country == enemy, "undo restores original army objects, stack order and captured ownership");
        check(enemy.areaIdList.SequenceEqual(new[] { 3 }) && enemy.capitalIdList.SequenceEqual(new[] { 3 }) && !enemy.defeated,
            "undo restores territory lists, capitals and conquest status");
        check(unit.movement == 2 && unit.morale == (int)MORALE_HIGH && unit.moraleUpTurn == 2
            && unit.hp == 37 && unit.maxHp == 97 && unit.direction == -1,
            "undo restores exact action points, morale duration, health and direction");
        check(!checkpoint.Restore(scene, manager), "movement undo is single use with no redo or older-history fallback");
        checkpoint = new PlayerMovementUndo(scene, manager, owner, 2);
        manager.ActionRevision++;
        check(!checkpoint.IsValid(scene, manager) && !checkpoint.Restore(scene, manager), "a subsequent action invalidates movement undo");
        checkpoint = new PlayerMovementUndo(scene, manager, owner, 2);
        manager.currentTurnNumMinusOne++;
        check(!checkpoint.IsValid(scene, manager), "movement history cannot cross turns");
        checkpoint = new PlayerMovementUndo(scene, manager, owner, 2);
        manager.currentCountryIndex = 1;
        check(!checkpoint.IsValid(scene, manager), "another country's turn cannot use the player's checkpoint");
    }
}
