namespace WC2;

/// <summary>Normal-combat command runner. Counter damage belongs to an exchange;
/// later attacks are explicit queued commands. No animation controls rule execution.</summary>
internal sealed class NormalCombatSession
{
    private readonly CFight fight;
    private readonly CombatBattleContext battle;
    private readonly List<Action> structureEffects = new();
    private readonly List<Action> rewardEffects = new();
    private readonly List<(CArea Source, CArea Target, CArmy Unit)> advances = new();
    private readonly List<CArmy> breakthroughs = new();
    private readonly Dictionary<CArmy, int> additionalCosts = new();
    private CombatExchange current;
    private bool applying;
    private bool exhaustMovement;
    private bool actorSurvivedPrimary;

    public NormalCombatSession(CFight fight, CArea source, CArea target)
    {
        if (source?.GetArmy(0)?.basicAbilities == null || target?.GetArmy(0)?.basicAbilities == null
            || source == target || source.country == null || target.country == null)
            throw new InvalidDataException("Normal combat requires two distinct, occupied areas.");
        this.fight = fight;
        battle = new CombatBattleContext(source, target, source.GetArmy(0));
        fight.Battle = battle;
    }

    public void PrepareFirst()
    {
        fight.Hooks.FireBeforeBattle(battle);
        battle.ActorRules = CombatAttackRules.Capture(battle.Actor);
        current = Prepare(battle.SourceArea, battle.TargetArea, battle.Actor, battle.TargetArea.GetArmy(0),
            CombatDamageKind.Attack, true, true);
    }

    private CombatExchange Prepare(CArea sourceArea, CArea targetArea, CArmy source, CArmy target,
        CombatDamageKind kind, bool allowCounter, bool allowFurther)
    {
        int index = battle.ExchangeCount++;
        var exchange = new CombatExchange
        {
            Index = index, SourceArea = sourceArea, TargetArea = targetArea,
            Source = source, Target = target, SourceCountry = source.country, TargetCountry = target.country,
            Rules = CombatAttackRules.Capture(source), Kind = kind,
            AllowCounter = allowCounter, AllowFurtherAttacks = allowFurther,
            Attack = kind == CombatDamageKind.FortCounter ? null
                : new CombatDamageContext(battle, index, kind, source, target, sourceArea, targetArea)
        };
        if (exchange.Attack != null)
            exchange.Attack.AllowsFurtherAttacks = allowFurther;
        fight.CalculateNormalExchange(battle, exchange);
        return exchange;
    }

    public void ApplyAndComplete()
    {
        if (battle.IsCompleted) return;
        if (applying) throw new InvalidOperationException("Combat settlement cannot be re-entered.");
        applying = true;
        try
        {
            ApplyExchange(current);
            while (battle.TryDequeue(out var next))
            {
                if (!IsAliveAt(next.SourceArea, next.Source) || !IsAliveAt(next.TargetArea, next.Target))
                    continue;
                int reserved = additionalCosts.GetValueOrDefault(next.Source);
                int available = next.Source == battle.Actor
                    ? ActionMovementRules.AfterNormalAttack(battle.StartingMovement, exhaustMovement)
                    : next.Source.movement;
                if (next.MovementCost > available - reserved)
                    continue;
                additionalCosts[next.Source] = reserved + next.MovementCost;
                current = Prepare(next.SourceArea, next.TargetArea, next.Source, next.Target,
                    next.Kind, next.AllowCounter, next.AllowFurtherAttacks);
                ApplyExchange(current);
            }
            CompleteBattle();
        }
        finally
        {
            applying = false;
        }
    }

    private static bool IsAliveAt(CArea area, CArmy unit) => area != null && unit != null
        && unit.hp > 0 && area.GetArmyIdx(unit) >= 0;

    private void ApplyExchange(CombatExchange exchange)
    {
        // Retain the old random draw position, but defer the world mutation until battle end.
        // The captured rule values survive the attacker's death and area ownership changes.
        bool fortCounter = exchange.Kind == CombatDamageKind.FortCounter;
        // Legacy fort retaliation is another damage exchange inside the original
        // attack command, not a new territorial attack by the defender. Preserve
        // the original command's building-effect source and target on that round.
        var structureRules = fortCounter ? battle.ActorRules : exchange.Rules;
        var structureTarget = fortCounter ? battle.TargetArea : exchange.TargetArea;
        int levels = structureRules.ConstructionDamage;
        int chance = structureRules.ConstructionChance;
        bool constructionReduced = levels > 0 && chance > 0 && (chance >= 100 || GetRand() % 100 < chance);
        if (constructionReduced)
            structureEffects.Add(() => ReduceBuilding(structureTarget, levels));
        if (exchange.Index == 0)
            exhaustMovement = ActionMovementRules.ExhaustsNormalAttack(exchange.TargetArea.installationType,
                battle.ActorRules.Traits);

        // Both HP changes are committed before either unit is removed. Each damage record
        // owns a stable unit reference rather than a mutable stack index.
        var pending = new List<(CombatDamageContext Context, int Damage, int Before, int After)>();
        if (exchange.Counter != null)
            pending.Add(CommitHp(exchange.Counter, exchange.CounterDamage));
        if (exchange.Attack != null)
            pending.Add(CommitHp(exchange.Attack, exchange.AttackDamage));
        foreach (var hit in pending)
        {
            if (hit.After > 0) continue;
            int slot = hit.Context.TargetArea.GetArmyIdx(hit.Context.Target);
            if (slot >= 0)
                hit.Context.TargetArea.LostArmyStrength(slot, 0);
        }
        // LostArmyStrength removes corpses but does not refresh surrounding morale.
        // The legacy ApplyNormalAttackDmg wrapper performed this on a cleared stack.
        // Refresh only after all deaths in the batch are confirmed, before AfterDamage.
        foreach (var area in pending.Where(hit => hit.After <= 0)
                     .Select(hit => hit.Context.TargetArea).Distinct())
            if (area.armyCount == 0)
                g_Scene.AdjacentAreasEncirclement(area.id);
        exchange.SourceKilled = !IsAliveAt(exchange.SourceArea, exchange.Source);
        exchange.TargetKilled = !IsAliveAt(exchange.TargetArea, exchange.Target);
        if (exchange.Index == 0)
            actorSurvivedPrimary = !exchange.SourceKilled;
        var results = pending.Select(hit => new CombatDamageResult(hit.Context, hit.Damage,
            Math.Max(0, hit.Before - hit.After), hit.Before, hit.After, hit.Before > 0 && hit.After <= 0)).ToArray();
        foreach (var result in results)
            battle.AddDamage(result);
        foreach (var result in results)
            fight.Hooks.FireAfterDamage(result);

        // Existing experience timing/order is deliberately retained: an upgrade may affect
        // the next queued exchange. It is based on calculated, not HP-capped, damage.
        if (!exchange.TargetKilled)
            exchange.Target.AddExp(exchange.CounterDamage);
        if (!exchange.SourceKilled)
            exchange.Source.AddExp(exchange.AttackDamage);

        if (exchange.AllowFurtherAttacks && !exchange.SourceKilled && !exchange.TargetKilled
            && exchange.TargetArea.installationType == FORT && exchange.CounterOccurred
            && (exchange.Rules.Traits & ARMY_COMBAT_TRAIT_RECV_FORT_SECOND_COUNTER) != 0)
        {
            // Retain the original attacker/defender roles. This command settles only
            // another counter-damage packet; it never starts an attack by the defender.
            battle.QueueAttack(new CombatAdditionalAttack(exchange.SourceArea, exchange.TargetArea,
                exchange.Source, exchange.Target, CombatDamageKind.FortCounter, AllowCounter: true));
        }

        if (!fortCounter && exchange.TargetKilled && exchange.TargetArea.armyCount == 0)
        {
            if (!constructionReduced)
                structureEffects.Add(() => ReduceBuilding(exchange.TargetArea, 1));
            if (GetRand() % 100 <= 49)
                structureEffects.Add(() => exchange.TargetArea.installationType = NO_INSTALLATION);
            if (!exchange.SourceKilled)
            {
                if ((exchange.Rules.Traits & ARMY_COMBAT_TRAIT_CANNOT_OCCUPY) == 0
                    && exchange.SourceArea.info.sea == exchange.TargetArea.info.sea)
                    advances.Add((exchange.SourceArea, exchange.TargetArea, exchange.Source));
                if (GetRand() % 100 <= 29)
                    breakthroughs.Add(exchange.Source);
            }
        }
        // Compatibility: the original reward pass runs after occupation and queries
        // the areas' then-current owners. Freezing the old defender here changes not
        // only medal ownership, but also how many values are consumed from the global
        // AI random stream (including when a human country's turn is hosted by AI).
        // Damage attribution still uses the stable country references in its context.
        rewardEffects.Add(() => GrantMedal(exchange.SourceArea.country, exchange.AttackDamage,
            exchange.TargetArea, exchange.SourceArea));
        rewardEffects.Add(() => GrantMedal(exchange.TargetArea.country, exchange.CounterDamage,
            exchange.TargetArea, exchange.TargetArea));
        PresentExchange(exchange);
    }

    private static (CombatDamageContext Context, int Damage, int Before, int After) CommitHp(
        CombatDamageContext context, int amount)
    {
        int before = context.Target.hp;
        context.Target.LostStrength(amount);
        return (context, amount, before, context.Target.hp);
    }

    private void CompleteBattle()
    {
        battle.IsSettling = true;
        foreach (var effect in structureEffects)
            effect();
        foreach (var advance in advances)
        {
            if (!IsAliveAt(advance.Source, advance.Unit) || advance.Target.armyCount != 0)
                continue;
            int slot = advance.Source.GetArmyIdx(advance.Unit);
            if (slot > 0)
                advance.Source.MoveArmyToFront(slot, false);
            advance.Source.OccupyArea(advance.Target);
            if (ReferenceEquals(advance.Unit, battle.Actor) && advance.Target.armyMovingIn == battle.Actor)
                battle.DidAdvanceIntoTarget = true;
        }
        foreach (var unit in breakthroughs)
            if (unit.hp > 0) unit.Breakthrough();
        SettleMovement();
        foreach (var effect in rewardEffects)
            effect();
        battle.IsCompleted = true;
        fight.startArmySecondAttack = fight.targetArmySecondAttack = false;
        fight.Hooks.FireAfterBattle(battle);
    }

    private void SettleMovement()
    {
        foreach (var (unit, cost) in additionalCosts)
            if (unit != battle.Actor && unit.hp > 0)
                unit.movement = Math.Max(0, unit.movement - cost);
        // A later retaliation must not erase the attack cost already incurred after
        // surviving the primary exchange. Dead actors cannot receive kill refunds.
        if (!actorSurvivedPrimary) return;
        var ledger = ActionMovementRules.SettleNormalBattle(battle.StartingMovement, exhaustMovement,
            battle.ActorRules.MaximumMovement, battle.Actor.hp > 0 ? battle.ActorRules.KillMovementRefund : 0, battle.ActorHadKill,
            additionalCosts.GetValueOrDefault(battle.Actor), battle.DidAdvanceIntoTarget ? battle.AdditionalOccupationCost : 0);
        battle.AttackMovementSpent = ledger.AttackSpent;
        battle.AdditionalMovementSpent = ledger.AdditionalSpent;
        battle.MovementRefunded = ledger.Refunded;
        battle.OccupationMovementSpent = ledger.OccupationSpent;
        battle.Actor.movement = ledger.Remaining;
    }

    private static void ReduceBuilding(CArea area, int levels)
    {
        for (int i = 0; i < levels; i++)
            area.ReduceConstructionLevel();
    }

    private static void GrantMedal(CCountry country, int damage, CArea attackedArea, CArea displayArea)
    {
        if (country == null || country.ai || g_GameManager.IsPlayground || g_GameManager.gameMode == CGameManager.MULTIPLAYER)
            return;
        if (!CActionAI.Instance().getMedal(damage, attackedArea)) return;
        if (country.IsLocalPlayer())
        {
            g_Commander.medal++;
            g_GameManager.randomRewardMedal++;
        }
        g_Scene.GainMedal(displayArea.info.armyPos[0], displayArea.info.armyPos[1]);
        g_SoundRes.PlayCharSE(LV_UP_WAV);
    }

    private static void PresentExchange(CombatExchange exchange)
    {
        if (ecGraphics.Instance().device == null) return;
        void Present(CArea area, int damage)
        {
            if (damage <= 0) return;
            ecEffectManager.Instance().AddEffect("effect_exp.xml", true)
                ?.FireAt(area.info.armyPos[0], area.info.armyPos[1], 0);
            g_FightTextMgr.AddText(area.info.armyPos[0], area.info.armyPos[1] - 30,
                Sprintf("-%d", damage), 0xFF0000FF);
        }
        Present(exchange.SourceArea, exchange.CounterDamage);
        Present(exchange.TargetArea, exchange.AttackDamage);
        g_SoundRes.PlayCharSE(EXP_WAV);
    }
}
