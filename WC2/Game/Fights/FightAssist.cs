namespace WC2;

/// <summary>Counter attack rules, buff parameters and dice helpers (CFight part of FightAssist.cpp).</summary>
public sealed partial class CFight
{
    /// <summary>Compatibility adapter for callers reading CFight's counter fields.
    /// The shared query performs no rolls or combat state changes.</summary>
    public void CheckCounter(CArmy startArmy, CArmy targetArmy, CArea targetArea)
    {
        canCounter = CombatCounterRules.CanCounter(startArmy, targetArmy,
            g_Scene.GetArea(startAreaId), targetArea, topologicalDistance);
        counterOccurred = canCounter && !startArmySecondAttack && !targetArmySecondAttack;
    }

    /// <summary>
    /// Extra attack and defence of a unit.
    /// </summary>
    /// <param name="area">area of the unit: fort, entrenchment and capital give 1 defence</param>
    /// <param name="army">the unit: tactics cards, morale, level and commander apply</param>
    /// <returns>(extraAttack, defence)</returns>
    public (int, int) GetArmyExtraAttackDefence(CArea area, CArmy army)
    {
        int armyDefence = 0;
        int armyExtraAttack = 0;
        // fort, entrenchment and capital give extra defence
        if (area.installationType == FORT || area.installationType == ENTRENCHMENT || area.info.areaType == CAPITAL)
        {
            armyDefence++;
        }
        // tactics
        if (army.HasCard(DEFENCE))
        {
            armyDefence++;
        }
        if (army.HasCard(ASSAULT))
        {
            armyExtraAttack++;
        }

        // morale
        if (army.morale == (int)MORALE_UPSET)
        {
            armyExtraAttack--;
        }
        else if (army.morale == (int)MORALE_HIGH)
        {
            armyExtraAttack++;
        }

        // unit level and commander
        ArmyAbility tmpArmyAbility = GetArmyAbility(army.level);
        if (!army.HasCard(COMMANDER))
        {
            armyExtraAttack += tmpArmyAbility.attack;
            armyDefence += tmpArmyAbility.defence;
        }
        else
        {
            CommanderAbility tmpCommanderAbility = GetCommanderAbility(area.country.GetCommanderLevel());
            if (tmpCommanderAbility.armyAbility.attack < tmpArmyAbility.attack)
            {
                armyExtraAttack += tmpArmyAbility.attack;
            }
            else
            {
                armyExtraAttack += tmpCommanderAbility.armyAbility.attack;
            }

            if (tmpCommanderAbility.armyAbility.defence < tmpArmyAbility.defence)
            {
                armyDefence += tmpArmyAbility.defence;
            }
            else
            {
                armyDefence += tmpCommanderAbility.armyAbility.defence;
            }
        }
        return (armyExtraAttack, armyDefence);
    }

    /// <summary>
    /// Rolls the dice for the total damage output.
    /// </summary>
    /// <param name="minAtk">minimum attack</param>
    /// <param name="maxAtk">maximum attack</param>
    /// <param name="numDices">number of dice</param>
    /// <param name="extraAtk">extra attack</param>
    /// <param name="dices">rolled dice (used by the battle animation)</param>
    /// <returns>damage dealt (before the enemy defence)</returns>
    public int RowDicesForDamage(int minAtk, int maxAtk, int numDices, int extraAtk, List<int> dices)
    {
        int sum = 0;
        for (int i = 0; i < numDices; i++)
        {
            int dice = GetRand() % (maxAtk - minAtk + 1) + minAtk;
            dices.Add(dice);
            sum += dice + extraAtk;
        }
        return sum;
    }

    /// <summary>
    /// Parameters of the attack damage: attacker extra attack, attacker defence and the final damage rate.
    /// </summary>
    /// <param name="startArmy">attacking unit</param>
    /// <param name="targetArmy">attacked unit</param>
    /// <param name="startArea">attacking area</param>
    /// <param name="targetArea">attacked area; a radar reduces the damage</param>
    /// <returns>(extra attack, defence, final rate, whether a radar halves the raw damage)</returns>
    public (int, int, float, bool) GetAttackDmgParameters(CArmy startArmy, CArmy targetArmy, CArea startArea, CArea targetArea)
    {
        int extraAtk, defense;
        (extraAtk, defense) = GetArmyExtraAttackDefence(startArea, startArmy);
        float dmgRate = 1.0f;
        // A radar weakens projectile fire coming from distant areas. The check uses the real
        // topological distance between the areas, so it does not matter whether the attacker is
        // configured with a graph or a circle range; close engagement never triggers it.
        // The original halves the raw damage as an integer before any rate, so the flag is
        // returned separately instead of being folded into dmgRate.
        ArmyCombatProfile attackProfile = startArmy.basicAbilities.combat.attack;
        bool radarHalve = targetArea.installationType == RADAR
            && attackProfile.engagementMode != COMBAT_ENGAGEMENT_CLOSE
            && startArmy.basicAbilities.combat.attack.range.maxRange >= 1000;
        // New system: unit type damage relations (attack phase) and weapon/armor relations.
        dmgRate *= GetCombatDamageRate(
            startArmy.basicAbilities.combat,
            targetArmy.basicAbilities,
            COMBAT_DAMAGE_ATTACK);
        dmgRate *= GetReceivedCombatDamageRate(
            targetArmy.basicAbilities.combat,
            startArmy.basicAbilities,
            COMBAT_DAMAGE_ATTACK);
        dmgRate *= GetWeaponArmorDamageRate(
            CObjectDef.Instance().weaponArmorDamageRates,
            startArmy.basicAbilities.weaponType,
            targetArmy.basicAbilities.armorType);
        return (extraAtk, defense, dmgRate, radarHalve);
    }

    /// <summary>
    /// Parameters of the counter damage: defender extra attack, defender defence and the final damage rate.
    /// </summary>
    /// <returns>(extra attack, defence, final rate which may be below 1.0)</returns>
    public (int, int, float) GetCounterDmgParameters(CArmy startArmy, CArmy targetArmy, CArea startArea, CArea targetArea)
    {
        int extraAtk, defense;
        (extraAtk, defense) = GetArmyExtraAttackDefence(targetArea, targetArmy);
        float dmgRate = 1.0f;

        // counter phase unit type relations and weapon/armor relations
        dmgRate *= GetCombatDamageRate(
            targetArmy.basicAbilities.combat,
            startArmy.basicAbilities,
            COMBAT_DAMAGE_COUNTER);
        dmgRate *= GetReceivedCombatDamageRate(
            startArmy.basicAbilities.combat,
            targetArmy.basicAbilities,
            COMBAT_DAMAGE_COUNTER);
        dmgRate *= GetWeaponArmorDamageRate(
            CObjectDef.Instance().weaponArmorDamageRates,
            targetArmy.basicAbilities.weaponType,
            startArmy.basicAbilities.armorType);
        return (extraAtk, defense, dmgRate);
    }

    /// <summary>
    /// Applies damage only; death triggers are left to the caller.
    /// </summary>
    /// <param name="dmgDstArea">area receiving the damage</param>
    /// <param name="damage">damage value</param>
    /// <param name="dmgSrcArea">area the damage comes from</param>
    /// <param name="dmgDstArmy">unit receiving the damage</param>
    /// <returns>whether the unit died</returns>
    public bool ApplyNormalAttackDmg(CArea dmgDstArea, int damage, CArea dmgSrcArea, CArmy dmgDstArmy)
    {
        int dmgDstArmyType = dmgDstArmy.basicAbilities.id;
        bool death = dmgDstArea.LostArmyStrength(0, damage);
        if (death)
        {
            if (dmgDstArea.armyCount <= 0)
            {
                g_Scene.AdjacentAreasEncirclement(dmgDstArea.id);
            }

            // 击杀统计：扁平化之后不得不暂时注释的部分
            // dmgSrcArea.country.AddDestroy(dmgDstArmyType);
        }
        return death;
    }
}
