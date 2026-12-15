namespace WC2;

/// <summary>Existing dice and damage formulas, now operating on locked exchange participants.</summary>
public sealed partial class CFight
{
    internal void CalculateNormalExchange(CombatBattleContext battle, CombatExchange exchange)
    {
        CArea startArea = exchange.SourceArea;
        CArea targetArea = exchange.TargetArea;
        CArmy startArmy = exchange.Source;
        CArmy targetArmy = exchange.Target;
        bool fortCounter = exchange.Kind == CombatDamageKind.FortCounter;
        startAreaId = startArea.id;
        targetAreaId = targetArea.id;
        topologicalDistance = g_Scene.GetTopologicalDistance(startArea.id, targetArea.id);

        // decide here whether a counter attack is triggered
        CheckCounter(startArmy, targetArmy, targetArea);
        if (!exchange.AllowCounter)
            canCounter = counterOccurred = false;
        exchange.CounterOccurred = counterOccurred && !fortCounter;
        if (canCounter)
        {
            exchange.Counter = new CombatDamageContext(battle, exchange.Index,
                fortCounter ? CombatDamageKind.FortCounter : CombatDamageKind.Counter,
                targetArmy, startArmy, targetArea, startArea);
            exchange.Counter.AllowsFurtherAttacks = exchange.AllowFurtherAttacks;
        }
        if (exchange.Attack != null)
            Hooks.FireBeforeDamage(exchange.Attack);
        if (exchange.Counter != null)
            Hooks.FireBeforeDamage(exchange.Counter);

        // the following block computes the base damage rolled between min and max attack
        startArmyNumDices = startArmy.GetNumDices();
        startArmyDices.Clear();
        startArmyReceiveDamage = 0;
        startArmyNumDices1 = startArmy.GetNumDices();
        startArmyMaxAttack = startArmy.basicAbilities.maxAttack;
        startArmyMinAttack = startArmy.basicAbilities.minAttack;

        targetArmyReceiveDamage = 0;
        targetArmyNumDices = targetArmy.GetNumDices();
        targetArmyDices.Clear();
        targetArmyMaxAttack = targetArmy.basicAbilities.maxAttack;
        targetArmyMinAttack = targetArmy.basicAbilities.minAttack;
        targetArmyNumDices1 = targetArmy.GetNumDices();

        float atkDmgRate = 1.0f, counterDmgRate = 1.0f;
        // extra attack / defence buffs of attacker and defender
        bool radarHalve;
        (startArmyExtraAttack, startArmyDefence, atkDmgRate, radarHalve) =
            GetAttackDmgParameters(startArmy, targetArmy, startArea, targetArea);
        (targetArmyExtraAttack, targetArmyDefence, counterDmgRate) =
            GetCounterDmgParameters(startArmy, targetArmy, startArea, targetArea);

        if (exchange.Attack != null)
        {
            startArmyExtraAttack += exchange.Attack.ExtraAttack;
            targetArmyDefence += exchange.Attack.ExtraDefence;
            atkDmgRate *= exchange.Attack.DamageMultiplier;
        }
        if (exchange.Counter != null)
        {
            targetArmyExtraAttack += exchange.Counter.ExtraAttack;
            startArmyDefence += exchange.Counter.ExtraDefence;
            counterDmgRate *= exchange.Counter.DamageMultiplier;
        }

        // Keep the original participant and random draw order even for fort retaliation.
        // On that round only the defender's counter damage is committed below.
        int targetReceiveDmg = RowDicesForDamage(startArmyMinAttack, startArmyMaxAttack,
            startArmyNumDices1, startArmyExtraAttack, startArmyDices);
        int starterReceiveDmg = RowDicesForDamage(targetArmyMinAttack, targetArmyMaxAttack,
            targetArmyNumDices1, targetArmyExtraAttack, targetArmyDices);
        if (canCounter)
        {
            startArmyReceiveDamage = CombatDamageRules.ResolveRoll(starterReceiveDmg, startArmyNumDices1,
                startArmyDefence, counterDmgRate, false, startArmy.hp);
        }
        targetArmyReceiveDamage = CombatDamageRules.ResolveRoll(targetReceiveDmg, targetArmyNumDices1,
            targetArmyDefence, atkDmgRate, radarHalve, targetArmy.hp);
        if (fortCounter)
            targetArmyReceiveDamage = 0;
        // not an air strike: normal attack type
        airStrikeType = 0;
        airStrikePayload = 0;
        specialAttackFromUnit = false;
        // normal attacks never read this field, keep the sentinel anyway
        airStrikeAttackCost = -1;
        startArmySecondAttack = false;
        targetArmySecondAttack = false;

        // battle animation data, kept for later
        exchange.AttackDamage = targetArmyReceiveDamage;
        exchange.CounterDamage = startArmyReceiveDamage;
        startArmyNumDicesLost = startArmyNumDices - startArmy.GetNumDicesIfLostStrength(startArmyReceiveDamage);
        targetArmyNumDicesLost = targetArmyNumDices - targetArmy.GetNumDicesIfLostStrength(targetArmyReceiveDamage);
    }

}
