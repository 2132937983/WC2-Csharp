using WC2.AI;

namespace WC2;

/// <summary>Submit real country actions with different algorithms and time
/// chunks. Assert exact resources, payload damage, AP and stack counts; this is
/// execution parity, not a comparison of independently chosen AI strategies.</summary>
internal static class AiExecutionIntegritySelfTest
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
        var savedAdjoin = scene.adjoin;
        var savedAreaData = scene.areaData;
        var savedCamera = scene.camera;
        var savedBomber = scene.bomber;
        var savedGame = states.GetStatePtr(GAME);
        var savedEffects = ecEffectManager.Instance().effect.ToArray();
        var savedTexts = g_FightTextMgr.existingText.ToArray();
        string savedAssets = AssetsRoot;
        int savedCount = scene.areaCount;
        int savedCountry = manager.currentCountryIndex;
        var savedMode = manager.gameMode;
        bool savedHost = manager.localHost, savedAutomatic = manager.AIAction, savedSkip = manager.SkipMode;
        long savedRevision = manager.ActionRevision;
        int checks = 0;
        var cardIds = new List<int>();
        const int armyId = 991010, payloadId = 991011;
        var definition = new ArmyDef { id = armyId, name = "execution-integrity", armyType = "infantry",
            hp = 100, movement = 3, minAttack = 2, maxAttack = 2 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        var payload = new ArmyDef { id = payloadId, name = "integrity-payload", armyType = "airstrike",
            hp = 100, minAttack = 4, maxAttack = 4 };
        CardDef Card(int id, CARD_TYPE type, CardEffectDef effect, int price = 37, int industry = 11)
        {
            var card = new CardDef { id = (CARD_ID)id, key = "integrity-" + id, type = type,
                price = price, industry = industry, tech = 0 };
            card.effects.Add(effect);
            definitions.cardDefsById.Add(id, card);
            cardIds.Add(id);
            return card;
        }
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("AI execution integrity: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        CArmy Unit(CCountry owner)
        {
            var unit = new CArmy();
            unit.Init(definition, owner); unit.active = true;
            return unit;
        }
        CCountry Layout(string engine, bool skip)
        {
            manager.allCountry.Clear(); manager.belligerentCountry.Clear();
            var owner = new CCountry { id = "integrity-own", alliance = 1, ai = true,
                money = 1000, industry = 500, Ai = new(engine, new()) };
            var enemy = new CCountry { id = "integrity-enemy", alliance = 2, ai = true };
            manager.allCountry.AddRange([owner, enemy]);
            manager.currentCountryIndex = 0; manager.localHost = true;
            manager.AIAction = true; manager.SkipMode = skip; manager.gameMode = CGameManager.MULTIPLAYER;
            scene.areaList.Clear(); scene.areaCount = 4; scene.areaData = null;
            scene.adjoin = new int[68];
            int[][] links = [[1, 2], [0], [0], []];
            for (int id = 0; id < 4; id++)
            {
                var country = id is 0 or 2 ? owner : enemy;
                country.areaIdList.Add(id);
                scene.areaList.Add(new CArea { id = id, country = country,
                    info = new AreaInfo { enable = true, armyPos = [id * 100, 0] } });
                scene.adjoin[id * 17] = links[id].Length;
                for (int n = 0; n < links[id].Length; n++) scene.adjoin[id * 17 + n + 1] = links[id][n];
            }
            scene.GetArea(0).info.constructionType = AIRPORT;
            scene.GetArea(0).info.constructionLevel = 1;
            scene.camera = new CCamera(); scene.bomber = new CBomber();
            ecEffectManager.Instance().effect.Clear(); g_FightTextMgr.existingText.Clear();
            return owner;
        }
        void Tick(CCountry owner, float time)
        {
            scene.Update(time);
            if (!scene.IsBombing()) owner.Update(time);
        }
        void Drain(CCountry owner, float time)
        {
            for (int i = 0; i < 2000; i++)
            {
                Tick(owner, time);
                if (owner.IsActionFinish() && !scene.IsBombing() && !scene.areaList.Any(UnitMovementRange.IsBusy)) return;
            }
            throw new InvalidOperationException("Integrity action did not settle");
        }
        void SubmitCard(CCountry owner, CardDef card, int target) => owner.Action(new CountryAction(
            CountryAction.CARD_ACTION, card.id, target, target, 0));
        try
        {
            AssetsRoot = Path.Combine(AppContext.BaseDirectory, "assets");
            definitions.armyDefsById.Add(armyId, definition);
            definitions.armyDefsById.Add(payloadId, payload);
            states.RegisterState(new CGameState());
            var build = Card(991001, DEVELOPMENT_TYPE_CARD, new AreaStructureEffectDef
                { type = "area-structure", slot = AreaStructureSlot.CONSTRUCTION, structure = CITY,
                    operation = CardEffectOperation.ADJUST, levelDelta = 1 });
            var recruit = Card(991002, ARMY_TYPE_CARD, new DraftArmyEffectDef { type = "draft-army", armyTypeId = armyId });
            var buff = Card(991003, STRATEGY_TYPE_CARD, new UnitBuffEffectDef
                { type = "buff-army", target = BuffArmyTarget.SELECTED, buff = UnitBuffKind.ASSAULT });
            var strike = Card(991004, AIR_FORCE_TYPE_CARD, new StrategicStrikeEffectDef
                { type = "strategic-strike", payload = COMBAT_AIRSTRIKE_PAYLOAD_AIRSTRIKE, armyTypeId = payloadId });
            var bomber = Card(991005, AIR_FORCE_TYPE_CARD, new StrategicStrikeEffectDef
                { type = "strategic-strike", payload = COMBAT_AIRSTRIKE_PAYLOAD_BOMBER, armyTypeId = payloadId });
            var airborne = Card(991006, AIR_FORCE_TYPE_CARD, new AirborneDeployEffectDef
                { type = "airborne-deploy", armyTypeId = armyId, capture = true });
            var randomOutcomes = new Dictionary<int, (int ActorHp, int TargetHp, int Movement, int Experience, int TargetExperience, int CombatNext, int AiNext)>();
            var randomDefinition = TacticalDefinitions.Copy(definition);
            randomDefinition.id = 991020;
            randomDefinition.minAttack = 2; randomDefinition.maxAttack = 6;
            foreach (string engine in new[] { "legacy", "tactical-v1", "tactical-v2", "tactical-v3", "tactical-v4", "tactical-v5", "tactical-v6" })
            foreach (var pacing in new[] { (Skip: false, Time: 1f / 60), (Skip: false, Time: 1f / 40),
                (Skip: true, Time: 1f), (Skip: true, Time: 5f) })
            {
                string label = $"{engine}, dt={pacing.Time:0.000}, skip={pacing.Skip}";
                var owner = Layout(engine, pacing.Skip);
                SubmitCard(owner, build, 2); Drain(owner, pacing.Time);
                for (int i = 0; i < 100; i++) Tick(owner, 0);
                Check(owner.money == 963 && owner.industry == 489 && owner.GetCardTimes((int)build.id) == 1
                    && scene.GetArea(2).info.constructionLevel == 1,
                    label + ": one build applies one level and exactly one money/industry charge");
                SubmitCard(owner, build, 2); Drain(owner, pacing.Time);
                Check(owner.money == 926 && owner.industry == 478 && owner.GetCardTimes((int)build.id) == 2
                    && scene.GetArea(2).info.constructionLevel == 2,
                    label + ": a second intentional purchase is charged separately");
                SubmitCard(owner, recruit, 2);
                if (pacing.Skip)
                    Check(scene.GetArea(2).armyDrafting == null && scene.GetArea(2).armyCount == 1 && owner.money == 889,
                        label + ": skip commits the paid draft before any rendered animation frame");
                Drain(owner, pacing.Time);
                for (int i = 0; i < 100; i++) Tick(owner, pacing.Time);
                Check(scene.GetArea(2).armyCount == 1 && owner.money == 889 && owner.industry == 467
                    && owner.GetCardTimes((int)recruit.id) == 1,
                    label + ": accelerated draft animation creates one paid unit without duplication");
                SubmitCard(owner, buff, 2); Drain(owner, pacing.Time);
                Check(scene.GetArea(2).GetArmy(0).HasCard(ASSAULT) && owner.money == 852 && owner.industry == 456
                    && owner.GetCardTimes((int)buff.id) == 1,
                    label + ": successful tactics consume both resource costs exactly once");
                owner.money = 36;
                SubmitCard(owner, build, 2); Drain(owner, pacing.Time);
                Check(owner.money == 36 && owner.industry == 456 && scene.GetArea(2).info.constructionLevel == 2
                    && owner.GetCardTimes((int)build.id) == 2,
                    label + ": an unaffordable action grants no free building effect");
                owner.money = 1000; owner.industry = 10;
                SubmitCard(owner, build, 2); Drain(owner, pacing.Time);
                Check(owner.money == 1000 && owner.industry == 10 && scene.GetArea(2).info.constructionLevel == 2
                    && owner.GetCardTimes((int)build.id) == 2,
                    label + ": insufficient industry also rejects the action before any effect or charge");

                owner = Layout(engine, pacing.Skip);
                var actor = Unit(owner);
                var defender = Unit(manager.allCountry[1]);
                scene.GetArea(0).AddArmy(actor, true); scene.GetArea(1).AddArmy(defender, true);
                SetRandSeed(921);
                owner.Action(new CountryAction(CountryAction.ATTACK_ACTION, NO_CARD, 0, 1, 0));
                Drain(owner, pacing.Time);
                for (int i = 0; i < 100; i++) Tick(owner, pacing.Time);
                Check(actor.hp == 90 && defender.hp == 90 && actor.movement == 2 && actor.exp == 10 && defender.exp == 10,
                    label + ": one normal attack/counter preserves exact HP AP and experience after repeated updates");
                actor.movement = 3;
                owner.Action(new CountryAction(CountryAction.MOVE_ACTION, NO_CARD, 0, 2, 0));
                if (pacing.Skip)
                    Check(scene.GetArea(2).armyMovingIn == null && scene.GetArea(2).GetArmyIdx(actor) >= 0,
                        label + ": skip commits ordinary movement without waiting for a presentation update");
                Drain(owner, pacing.Time);
                for (int i = 0; i < 100; i++) Tick(owner, 0);
                Check(scene.GetArea(0).armyCount == 0 && scene.GetArea(2).armyCount == 1 && actor.movement == 2,
                    label + ": moving animation inserts one unit and spends one movement point");

                foreach (var airCard in new[] { strike, bomber })
                {
                    owner = Layout(engine, pacing.Skip);
                    for (int i = 0; i < 3; i++) scene.GetArea(1).AddArmy(Unit(manager.allCountry[1]), true);
                    SetRandSeed(922);
                    SubmitCard(owner, airCard, 1);
                    Check(owner.money == 1000 && scene.GetArea(1).GetArmy(0).hp == 100,
                        label + ": air mission defers both cost and damage until its hit commits");
                    Drain(owner, pacing.Time);
                    for (int i = 0; i < 100; i++) Tick(owner, pacing.Time);
                    bool isBomber = airCard == bomber;
                    Check(owner.money == 963 && owner.industry == 489 && owner.GetCardTimes((int)airCard.id) == 1
                        && scene.GetArea(1).GetArmy(0).hp == 80
                        && scene.GetArea(1).GetArmy(1).hp == (isBomber ? 84 : 100)
                        && scene.GetArea(1).GetArmy(2).hp == (isBomber ? 88 : 100),
                        label + ": " + (isBomber ? "bombing" : "airstrike") + " pays once and never repeats payload damage after the hit");
                }
                owner = Layout(engine, pacing.Skip);
                SubmitCard(owner, airborne, 1); Drain(owner, pacing.Time);
                for (int i = 0; i < 100; i++) Tick(owner, pacing.Time);
                Check(scene.GetArea(1).country == owner && scene.GetArea(1).armyCount == 1
                    && owner.money == 963 && owner.industry == 489 && owner.GetCardTimes((int)airborne.id) == 1,
                    label + ": one airborne mission creates one paid unit and captures once");

                owner = Layout(engine, pacing.Skip);
                var carrierDefinition = TacticalDefinitions.Copy(definition);
                carrierDefinition.isNavy = true;
                carrierDefinition.combat.attack.mode = COMBAT_ATTACK_AIRSTRIKE;
                carrierDefinition.combat.attack.payloadArmyId = payloadId;
                carrierDefinition.combat.attack.attackCost = 1;
                var carrier = new CArmy(); carrier.Init(carrierDefinition, owner); carrier.active = true;
                var navalTarget = Unit(manager.allCountry[1]);
                scene.GetArea(0).info.sea = true; scene.GetArea(1).info.sea = true;
                scene.GetArea(0).AddArmy(carrier, true); scene.GetArea(1).AddArmy(navalTarget, true);
                owner.Action(new CountryAction(CountryAction.ATTACK_ACTION, NO_CARD, 0, 1, 0));
                Drain(owner, pacing.Time);
                for (int i = 0; i < 100; i++) Tick(owner, pacing.Time);
                Check(navalTarget.hp == 80 && carrier.hp == 100 && carrier.movement == 2
                    && owner.money == 1000 && owner.industry == 500,
                    label + ": a carrier strike applies one payload and one AP cost without repeating damage");

                owner = Layout(engine, pacing.Skip);
                scene.GetArea(1).AddArmy(Unit(manager.allCountry[1]), true);
                scene.bomber.CardMission(owner, strike, 1);
                owner.money = 0;
                Drain(owner, pacing.Time);
                Check(scene.GetArea(1).GetArmy(0).hp == 100 && owner.money == 0 && owner.industry == 500
                    && owner.GetCardTimes((int)strike.id) == 0,
                    label + ": a mission unable to pay at commitment produces no free damage");
                foreach (int seed in new[] { 7, 921, 104729 })
                {
                    owner = Layout(engine, pacing.Skip);
                    var randomActor = new CArmy(); randomActor.Init(randomDefinition, owner); randomActor.active = true;
                    var randomTarget = new CArmy(); randomTarget.Init(randomDefinition, manager.allCountry[1]); randomTarget.active = true;
                    scene.GetArea(0).AddArmy(randomActor, true); scene.GetArea(1).AddArmy(randomTarget, true);
                    SetRandSeed(seed); SetAIRandSeed(seed + 4000);
                    owner.Action(new CountryAction(CountryAction.ATTACK_ACTION, NO_CARD, 0, 1, 0));
                    Drain(owner, pacing.Time);
                    for (int tick = 0; tick < 100; tick++) Tick(owner, pacing.Time);
                    var outcome = (randomActor.hp, randomTarget.hp, randomActor.movement, randomActor.exp, randomTarget.exp, GetRand(), GetAIRand());
                    if (!randomOutcomes.TryGetValue(seed, out var expected)) randomOutcomes[seed] = expected = outcome;
                    Check(outcome == expected, label + $": seed {seed} preserves randomized combat HP AP XP and both subsequent RNG streams");
                }
            }
            var cancelled = Layout("tactical-v2", true);
            cancelled.actionWaitCamera = true;
            cancelled.FinishAction();
            Check(!cancelled.actionWaitCamera, "finishing a cancelled camera-wait action clears its execution path");
            cancelled.actionWaitCamera = true;
            SubmitCard(cancelled, build, 2);
            Drain(cancelled, 1);
            Check(cancelled.GetCardTimes((int)build.id) == 1 && scene.GetArea(2).info.constructionLevel == 1,
                "a newly submitted immediate action cannot execute twice through a stale camera wait");
        }
        finally
        {
            foreach (int id in cardIds) definitions.cardDefsById.Remove(id);
            definitions.armyDefsById.Remove(armyId); definitions.armyDefsById.Remove(payloadId);
            manager.allCountry.Clear(); manager.allCountry.AddRange(savedCountries);
            manager.belligerentCountry.Clear(); manager.belligerentCountry.AddRange(savedBelligerents);
            manager.currentCountryIndex = savedCountry; manager.gameMode = savedMode;
            manager.localHost = savedHost; manager.AIAction = savedAutomatic; manager.SkipMode = savedSkip;
            manager.ActionRevision = savedRevision;
            scene.areaList.Clear(); scene.areaList.AddRange(savedAreas); scene.areaCount = savedCount;
            scene.adjoin = savedAdjoin; scene.areaData = savedAreaData;
            scene.camera = savedCamera; scene.bomber = savedBomber;
            states.states[(int)GAME] = savedGame;
            ecEffectManager.Instance().effect.Clear(); ecEffectManager.Instance().effect.AddRange(savedEffects);
            g_FightTextMgr.existingText.Clear(); g_FightTextMgr.existingText.AddRange(savedTexts);
            AssetsRoot = savedAssets;
        }
        return checks;
    }
}
