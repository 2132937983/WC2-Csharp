namespace WC2;

/// <summary>Headless end-to-end combat fixtures using the production calculator and settlement.</summary>
internal static partial class CombatPipelineSelfTest
{
    private sealed record Fixture(CArea Source, CArea Target, CArmy Actor, CArmy Defender);

    public static void Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
            checks++;
            Console.WriteLine("PASS " + message);
        }

        var f = MakeFixture();
        var fight = new CFight();
        int beforeBattle = 0, beforeDamage = 0, afterDamage = 0, afterBattle = 0;
        fight.Hooks.BeforeBattle += battle => beforeBattle++;
        fight.Hooks.BeforeDamage += damage => beforeDamage++;
        fight.Hooks.AfterDamage += damage =>
        {
            afterDamage++;
            Check(f.Actor.hp == 90 && f.Defender.hp == 90, "damage-after observes both committed HP changes");
        };
        fight.Hooks.AfterBattle += battle =>
        {
            afterBattle++;
            Check(battle.IsCompleted && f.Actor.movement == 2, "battle-after observes final movement settlement");
        };
        var result = fight.ResolveBattle(0, 1);
        Check(beforeBattle == 1 && beforeDamage == 2 && afterDamage == 2 && afterBattle == 1,
            "battle hooks fire once while damage hooks fire per attack/counter packet");
        Check(result.Damage.Count == 2 && result.ExchangeCount == 1 && f.Actor.exp == 10 && f.Defender.exp == 10,
            "normal attack preserves baseline damage and experience");
        fight.ApplyResult();
        Check(afterBattle == 1 && f.Actor.hp == 90, "repeated settlement cannot apply damage or effects twice");

        f = MakeFixture();
        fight = new CFight();
        fight.Hooks.BeforeDamage += damage =>
        {
            if (damage.Kind == CombatDamageKind.Attack)
                damage.ExtraDefence = 1;
        };
        fight.ResolveBattle(0, 1);
        Check(f.Defender.hp == 95 && f.Actor.hp == 90,
            "damage-before temporary defence changes this damage calculation without changing the counter");
        Check(f.Defender.basicAbilities.minAttack == 2 && f.Defender.cards == 0,
            "temporary damage adjustments do not modify shared definitions or unit buffs");

        f = MakeFixture(counter: false);
        f.Defender.hp = 1;
        f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
        var lower = NewUnit(f.Defender.basicAbilities, f.Target.country);
        f.Target.AddArmy(lower, true);
        var oldTop = f.Defender;
        result = new CFight().ResolveBattle(0, 1);
        Check(result.ActorHadKill && result.MovementRefunded == 1 && result.OccupationMovementSpent == 0
            && f.Actor.movement == 3, "kill refund settles once at battle end when no advance occurs");
        var hit = result.Damage.Single();
        Check(hit.Context.Target == oldTop && hit.Killed && hit.CalculatedDamage == 10 && hit.ActualDamage == 1
            && f.Target.GetArmy(0) == lower && lower.hp == 100,
            "damage/death records retain the original unit after stack compaction and distinguish overkill");

        f = MakeFixture(counter: false);
        f.Defender.hp = 1;
        f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
        result = new CFight().ResolveBattle(0, 1);
        Check(result.ActorHadKill && result.MovementRefunded == 1 && result.DidAdvanceIntoTarget
            && result.OccupationMovementSpent == 1 && f.Actor.movement == 2,
            "clearing advance has separate attack, refund and occupation ledger entries");

        f = MakeFixture(counter: false);
        f.Defender.hp = 1;
        f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
        f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        result = new CFight().ResolveBattle(0, 1);
        Check(result.ActorHadKill && !result.DidAdvanceIntoTarget && result.OccupationMovementSpent == 0
            && f.Actor.movement == 3, "clearing without actual occupation does not incorrectly consume the kill refund");

        f = MakeFixture(counter: false);
        f.Defender.hp = 1;
        result = new CFight().ResolveBattle(0, 1);
        Check(result.DidAdvanceIntoTarget && f.Actor.movement == 2,
            "non-refunding units preserve the existing combined attack/advance cost by default");

        f = MakeFixture(counter: false);
        f.Defender.hp = 1;
        f.Actor.basicAbilities.combat.movementRestoreAfterKill = 1;
        f.Target.installationType = ENTRENCHMENT;
        result = new CFight().ResolveBattle(0, 1);
        Check(f.Actor.movement == 0 && result.MovementRefunded == 0,
            "entrenchment exhaustion still overrides a battle-end kill refund");

        f = MakeFixture();
        f.Actor.hp = f.Defender.hp = 10;
        f.Actor.basicAbilities.minAttack = f.Actor.basicAbilities.maxAttack = 10;
        f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 10;
        f.Actor.basicAbilities.combat.constructionLevelDegrade = 1;
        f.Actor.basicAbilities.combat.constructionLevelDegradeChance = 100;
        f.Target.info.constructionType = CITY;
        f.Target.info.constructionLevel = 3;
        fight = new CFight();
        bool deferred = true;
        fight.Hooks.AfterDamage += damage =>
        {
            deferred &= f.Target.info.constructionLevel == 3;
            // Verify the later effect reads captured values, even if live traits change.
            f.Actor.basicAbilities.combat.constructionLevelDegrade = 0;
        };
        result = fight.ResolveBattle(0, 1);
        Check(result.Damage.Count(d => d.Killed) == 2 && f.Source.armyCount == 0 && f.Target.armyCount == 0,
            "simultaneous lethal attack/counter produce two confirmed deaths without cancelling either hit");
        Check(deferred && f.Target.info.constructionLevel == 2 && result.ActorRules.ConstructionDamage == 1,
            "building degradation is deferred and survives attacker death, trait mutation and clear fallback");

        f = MakeFixture();
        f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
        f.Target.installationType = FORT;
        f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 1;
        fight = new CFight();
        int retaliationPackets = 0;
        fight.Hooks.BeforeDamage += damage =>
        {
            if (damage.ExchangeIndex == 0) return;
            retaliationPackets++;
            Check(damage.Kind == CombatDamageKind.FortCounter && damage.Source == f.Defender
                && damage.Target == f.Actor && fight.startAreaId == 0 && fight.targetAreaId == 1,
                "fort retaliation retains original battle roles and emits only defender counter damage");
        };
        result = fight.ResolveBattle(0, 1);
        Check(retaliationPackets == 1 && fight.startAreaId == 0 && fight.targetAreaId == 1,
            "fort retaliation never swaps the original attacker and defender areas");
        Check(result.ExchangeCount == 2 && result.Damage.Count == 3
            && result.Damage.Last().Context.Kind == CombatDamageKind.FortCounter
            && result.Damage.Last().Context.Source == f.Defender && result.Damage.Last().Context.Target == f.Actor,
            "fort follow-up has explicit defender-to-attacker direction and no extra counter");
        Check(f.Actor.hp == 90 && f.Defender.hp == 95 && f.Actor.movement == 2 && f.Defender.movement == 3,
            "fort follow-up is free and only damages the original attacker");
        Check(result.Phases.Count(p => p.Phase == CombatPhase.BeforeBattle) == 1
            && result.Phases.Count(p => p.Phase == CombatPhase.AfterBattle) == 1,
            "follow-up exchanges do not repeat battle-before or battle-after");

        f = MakeFixture();
        f.Actor.hp = 8;
        f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
        f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 1;
        f.Target.installationType = FORT;
        f.Source.info.constructionType = CITY;
        f.Source.info.constructionLevel = 3;
        var originalOwner = f.Source.country;
        result = new CFight().ResolveBattle(0, 1);
        Check(f.Actor.hp == 0 && f.Defender.hp > 0 && f.Source.country == originalOwner
            && f.Source.info.constructionLevel == 3 && f.Source.armyMovingIn == null
            && f.Defender.movement == 3 && f.Actor.movement == 2 && f.Defender.morale == (int)MORALE_NORMAL,
            "lethal retaliation cannot occupy, demolish or grant breakthrough as a new attack");

        f = MakeFixture();
        f.Actor.hp = 1;
        f.Target.Encirclement();
        Check(f.Defender.morale == (int)MORALE_UPSET, "fixture survivor starts encircled");
        new CFight().ResolveBattle(0, 1);
        Check(f.Actor.hp == 0 && f.Defender.morale == (int)MORALE_NORMAL,
            "clearing the surrounding enemy stack refreshes survivor encirclement and morale");

        f = MakeFixture();
        f.Actor.basicAbilities.combat.traits = ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER;
        f.Target.installationType = FORT;
        f.Defender.basicAbilities.minAttack = f.Defender.basicAbilities.maxAttack = 1;
        f.Defender.basicAbilities.combat.counterDamageRates.armyIds[f.Actor.basicAbilities.id] = 2000;
        f.Defender.basicAbilities.combat.attackDamageRates.armyIds[f.Actor.basicAbilities.id] = 5000;
        result = new CFight().ResolveBattle(0, 1);
        Check(f.Actor.hp == 80 && result.Damage.Last().CalculatedDamage == 10,
            "fort follow-up reads counter-phase multipliers rather than the defender's normal attack multiplier");

        f = MakeFixture(counter: false);
        f.Actor.exp = 89;
        fight = new CFight();
        fight.Hooks.AfterDamage += damage =>
        {
            if (damage.Context.Kind == CombatDamageKind.Attack)
                damage.Context.Battle.QueueAttack(new CombatAdditionalAttack(f.Source, f.Target, f.Actor, f.Defender));
        };
        result = fight.ResolveBattle(0, 1);
        Check(result.ExchangeCount == 2 && result.Damage.Count == 2 && result.Damage[1].CalculatedDamage == 15
            && f.Actor.level == 1 && f.Defender.hp == 75 && f.Actor.movement == 2,
            "queued extra attack is free and observes upgrades from per-exchange experience");

        f = MakeFixture(counter: false);
        fight = new CFight();
        fight.Hooks.AfterDamage += damage =>
        {
            if (damage.Context.Kind == CombatDamageKind.Attack)
                damage.Context.Battle.QueueAttack(new CombatAdditionalAttack(f.Source, f.Target,
                    f.Actor, f.Defender, MovementCost: 1));
        };
        result = fight.ResolveBattle(0, 1);
        Check(result.ExchangeCount == 2 && result.AdditionalMovementSpent == 1 && f.Actor.movement == 1,
            "additional attack cost is explicit and charged separately from the root attack");

        f = MakeFixture(counter: false);
        fight = new CFight();
        fight.Hooks.AfterDamage += damage => damage.Context.Battle.QueueAttack(new CombatAdditionalAttack(
            f.Source, f.Target, f.Actor, f.Defender, MovementCost: 3));
        result = fight.ResolveBattle(0, 1);
        Check(result.ExchangeCount == 1 && result.AdditionalMovementSpent == 0 && f.Actor.movement == 2,
            "unaffordable additional attacks cannot spend a future battle-end refund");

        f = MakeFixture(counter: false);
        f.Defender.hp = 1;
        lower = NewUnit(f.Defender.basicAbilities, f.Target.country);
        f.Target.AddArmy(lower, true);
        fight = new CFight();
        fight.Hooks.AfterDamage += damage => damage.Context.Battle.QueueAttack(
            new CombatAdditionalAttack(f.Source, f.Target, f.Actor, f.Defender));
        result = fight.ResolveBattle(0, 1);
        Check(result.ExchangeCount == 1 && lower.hp == 100,
            "a queued attack on a dead unit never silently hits the replacement stack slot");
        bool rejected = false;
        try { result.QueueAttack(new CombatAdditionalAttack(f.Source, f.Target, f.Actor, lower)); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "battle-after cannot reopen the completed action queue");
        Console.WriteLine($"Combat pipeline: {checks} checks passed.");
    }

    private static Fixture MakeFixture(bool counter = true)
    {
        g_GameManager.allCountry.Clear();
        g_GameManager.belligerentCountry.Clear();
        g_GameManager.gameMode = CGameManager.MULTIPLAYER;
        g_GameManager.result = false;
        var owner = new CCountry { id = "a", alliance = 'a', ai = true };
        var enemy = new CCountry { id = "b", alliance = 'b', ai = true };
        g_GameManager.allCountry.AddRange(new[] { owner, enemy });
        g_Scene.areaList.Clear();
        g_Scene.areaSelected = null;
        g_Scene.areaCount = 4;
        g_Scene.adjoin = new int[68];
        g_Scene.adjoin[0] = g_Scene.adjoin[17] = 1;
        g_Scene.adjoin[1] = 1; g_Scene.adjoin[18] = 0;
        for (int i = 0; i < 4; i++)
        {
            var country = i % 2 == 0 ? owner : enemy;
            country.areaIdList.Add(i);
            g_Scene.areaList.Add(new CArea { id = i, country = country,
                info = new AreaInfo { enable = true, areaType = NORMAL, armyPos = new[] { i * 100, 0 } } });
        }
        ArmyDef Definition(int id)
        {
            var def = new ArmyDef { id = id, name = "fixture-" + id, hp = 100, movement = 3, minAttack = 2, maxAttack = 2 };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            return def;
        }
        var actor = NewUnit(Definition(9000), owner);
        var defender = NewUnit(Definition(9001), enemy);
        if (!counter)
        {
            defender.basicAbilities.combat.counter.range.minRange = 1000;
            defender.basicAbilities.combat.counter.range.maxRange = 0;
        }
        g_Scene.GetArea(0).AddArmy(actor, false);
        g_Scene.GetArea(1).AddArmy(defender, false);
        return new(g_Scene.GetArea(0), g_Scene.GetArea(1), actor, defender);
    }

    private static CArmy NewUnit(ArmyDef definition, CCountry country)
    {
        var unit = new CArmy();
        unit.Init(definition, country);
        unit.active = true;
        return unit;
    }
}
