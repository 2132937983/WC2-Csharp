namespace WC2;

/// <summary>Attack flow and result application (FightLogics.cpp). CGameState::StartBattale lives with the GUI port.</summary>
public sealed partial class CFight
{
    /// <summary>
    /// Attacker dice result at the given index. Not called by the current project; kept for
    /// completeness of the original CFight data queries.
    /// </summary>
    public int GetAttackerResult(int index)
    {
        return startArmyDices[index];
    }

    /// <summary>Defender dice result at the given index (compatibility query, see GetAttackerResult).</summary>
    public int GetDefenderResult(int index)
    {
        return targetArmyDices[index];
    }

    /// <summary>
    /// Damage pre-allocation and counter attack computation of a normal attack.
    /// </summary>
    /// <param name="StartAreaId">area of the attacking unit</param>
    /// <param name="TargetAreaId">area of the attacked unit</param>
    public void NormalAttack(int StartAreaId, int TargetAreaId)
    {
        normalSession = new NormalCombatSession(this, g_Scene.GetArea(StartAreaId), g_Scene.GetArea(TargetAreaId));
        normalSession.PrepareFirst();
    }

    /// <summary>Applies the fight result.</summary>
    public void ApplyResult()
    {
        CArea startArea = null;
        int targetArmyId;

        if (targetAreaId < 0)
        {
            return;
        }
        CArea targetArea = g_Scene.GetArea(targetAreaId);
        if (targetArea == null)
        {
            return;
        }
        if (airStrikeType == 0)
        {
            normalSession?.ApplyAndComplete();
            return;
        }
        if (airStrikeType == 2)
        {
            // bombing
            for (int i = targetArea.armyCount - 1; i >= 0; i--)
            {
                CArmy tmp_army = targetArea.GetArmy(i);
                targetArmyId = tmp_army.basicAbilities.id;
                // damage falls off by 20% per stack layer (integer arithmetic of the original)
                if (targetArea.LostArmyStrength(i, targetArmyReceiveDamage + i * targetArmyReceiveDamage / -5))
                {
                    // destroyed: add a destroy record
                    airStrikeCountry.AddDestroy(targetArmyId);
                }
            }
            if (targetArea.armyCount == 0)
            {
                g_Scene.AdjacentAreasEncirclement(targetAreaId);
            }
            if (targetArea.installationType != ANTIAIRCRAFT)
            {
                targetArea.ReduceConstructionLevel();
            }
        }
        else if (airStrikeType == 3)
        {
            // nuclear bomb, destroys everything
            for (int j = 0; j < targetArea.armyCount; j++)
            {
                CArmy pArmy = targetArea.GetArmy(j);
                airStrikeCountry.AddDestroy(pArmy.basicAbilities.id);
            }
            targetArea.DestroyConstruction();
            targetArea.installationType = NO_INSTALLATION;
            targetArea.ClearAllArmy();
            g_Scene.AdjacentAreasEncirclement(targetAreaId);
        }
        else
        {
            // normal air strike: apply the damage first
            CArmy targetArmy = targetArea.GetArmy(0);
            targetArmyId = targetArmy.basicAbilities.id;
            if (targetArea.LostArmyStrength(0, targetArmyReceiveDamage))
            {
                if (targetArea.armyCount == 0)
                {
                    g_Scene.AdjacentAreasEncirclement(targetAreaId);
                }
                airStrikeCountry.AddDestroy(targetArmyId);
            }
        }

        // Unit air strikes handle experience, rewards and movement after the payload settlement.
        // The old airStrikeType==4 convention is gone; cards never enter this branch.
        if (specialAttackFromUnit)
        {
            startArea = g_Scene.GetArea(startAreaId);
            if (startArea != null)
            {
                CArmy startArmy = startArea.GetArmy(0);
                if (startArmy != null)
                {
                    // The original added startArmyReceiveDamage as experience, but that value is always 0
                    // for air strikes (no counter), so there was no gain. We give a little experience here.
                    startArmy.AddExp(targetArmyReceiveDamage);
                    startArmy.movement = ActionMovementRules.AfterAttack(startArmy, targetArea,
                        startArmy.movement, airStrikeCost: airStrikeAttackCost);

                    if (!g_GameManager.IsPlayground && g_GameManager.gameMode != CGameManager.MULTIPLAYER &&
                        startArea.country != null &&
                        !startArea.country.ai &&
                        CActionAI.Instance().getMedal(targetArmyReceiveDamage, targetArea))
                    {
                        if (startArea.country.IsLocalPlayer())
                        {
                            g_Commander.medal++;
                            g_GameManager.randomRewardMedal++;
                        }
                        g_Scene.GainMedal((float)startArea.info.armyPos[0], (float)startArea.info.armyPos[1]);
                        g_SoundRes.PlayCharSE(LV_UP_WAV);
                    }
                }
            }
        }

        RenderAttackResults(startArea, targetArea);
    }

    /// <summary>Shows the floating damage texts after a fight.</summary>
    /// <param name="startArea">attacking area (may be null for card air strikes)</param>
    /// <param name="targetArea">attacked area</param>
    public void RenderAttackResults(CArea startArea, CArea targetArea)
    {
        string tmpChar;
        if (secondAttackIndex == 1)
        {
            if (startArea != null && startArmyReceiveDamageFirst > 0)
            {
                ecEffectManager.Instance().AddEffect("effect_exp.xml", true)
                    ?.FireAt((float)startArea.info.armyPos[0], (float)startArea.info.armyPos[1], 0.0f);
                tmpChar = Sprintf("-%d", startArmyReceiveDamageFirst);
                g_FightTextMgr.AddText((float)startArea.info.armyPos[0], (float)startArea.info.armyPos[1] - 30.0f, tmpChar, 0xFF0000FF);
            }
            if (targetArmyReceiveDamageFirst > 0)
            {
                ecEffectManager.Instance().AddEffect("effect_exp.xml", true)
                    ?.FireAt((float)targetArea.info.armyPos[0], (float)targetArea.info.armyPos[1], 0.0f);
                tmpChar = Sprintf("-%d", targetArmyReceiveDamageFirst);
                g_FightTextMgr.AddText((float)targetArea.info.armyPos[0], (float)targetArea.info.armyPos[1] - 30.0f, tmpChar, 0xFF0000FF);
            }
        }
        if (!startArmySecondAttack && !targetArmySecondAttack)
        {
            if (startArea != null && startArmyReceiveDamage > 0)
            {
                ecEffectManager.Instance().AddEffect("effect_exp.xml", true)
                    ?.FireAt((float)startArea.info.armyPos[0], (float)startArea.info.armyPos[1], 0.0f);
                tmpChar = Sprintf("-%d", startArmyReceiveDamage);
                g_FightTextMgr.AddText((float)startArea.info.armyPos[0], (float)startArea.info.armyPos[1] - 30.0f + (float)secondAttackIndex * 18.0f, tmpChar, 0xFF0000FF);
            }
            if (targetArmyReceiveDamage > 0)
            {
                ecEffectManager.Instance().AddEffect("effect_exp.xml", true)
                    ?.FireAt((float)targetArea.info.armyPos[0], (float)targetArea.info.armyPos[1], 0.0f);
                tmpChar = Sprintf("-%d", targetArmyReceiveDamage);
                g_FightTextMgr.AddText((float)targetArea.info.armyPos[0], (float)targetArea.info.armyPos[1] - 30.0f + (float)secondAttackIndex * 18.0f, tmpChar, 0xFF0000FF);
            }
            if (airStrikeType == 3)
            {
                ecEffectManager.Instance().AddEffect("effect_nuclearbomb.xml", true)
                    ?.FireAt((float)targetArea.info.armyPos[0], (float)targetArea.info.armyPos[1], 0.0f);
            }
            g_SoundRes.PlayCharSE(EXP_WAV);
        }
    }

    /// <summary>Runs the first attack.</summary>
    /// <param name="StartAreaID">attacking area id</param>
    /// <param name="TargetAreaID">attacked area id</param>
    public void FirstAttack(int StartAreaID, int TargetAreaID)
    {
        secondAttackIndex = 0;
        NormalAttack(StartAreaID, TargetAreaID);
        startArmyReceiveDamageFirst = startArmyReceiveDamage;
        targetArmyReceiveDamageFirst = targetArmyReceiveDamage;
    }

    [Obsolete("Additional attacks are resolved by the combat session queue in ApplyResult().")]
    public void SecondAttack()
    {
        throw new InvalidOperationException("Use ResolveBattle or FirstAttack + ApplyResult; additional attacks are queued explicitly.");
    }

    public CombatBattleContext ResolveBattle(int sourceArea, int targetArea)
    {
        FirstAttack(sourceArea, targetArea);
        ApplyResult();
        return Battle;
    }
}
