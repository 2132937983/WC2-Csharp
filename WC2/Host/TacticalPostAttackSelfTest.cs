using System.Xml.Linq;
using WC2.AI;

namespace WC2;

internal static class TacticalPostAttackSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Post-attack planning: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int attack, int hp = 100, int value = 100)
        {
            var def = new ArmyDef
            {
                id = 83000 + checked((int)key),
                name = "post-shot-" + key,
                hp = hp,
                movement = 3,
                minAttack = attack,
                maxAttack = attack
            };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.attack.range.maxRange = 1000;
            def.combat.counter.range.maxRange = 0;
            def.combat.counter.range.minRange = 1000;
            return new(key, 0, def, hp, hp, 3, true, 0, 0, 0, 0, 0, value, 0, 0);
        }
        var actor = Unit(1, 16);
        var defender = Unit(2, 20);
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            Cards = [],
            TransportCards = [],
            PostAttackPlanning = true,
            Areas = [new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [actor]),
                new(1, 1, 2, true, false, false, 100, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [0, 2], []),
                new(2, 1, 2, true, false, false, 200, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [defender])],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = template.Policy with { Workers = 1, CombatDepth = 0, ExtinctionBonus = 0 }
        };
        var rules = new TacticalRules(board, CancellationToken.None);
        var forecast = rules.Forecast(board.Areas[1], board.Areas[2], actor, defender);
        var before = TacticalOccupation.Assess(rules, board.Areas[0], board.Areas[1], actor);
        var after = TacticalAttackAdvance.AfterShot(rules, board.Areas[0], board.Areas[1], board.Areas[2], actor, forecast);
        Check(before.Damage == 100 && after.Complete && after.Damage == 60 && forecast.Damage == 80,
            "moving then suppressing an enemy below a dice tier reduces its subsequent threat");
        var opportunityBoard = board with { AdaptivePlanning = true };
        var opportunity = new TacticalRules(opportunityBoard, CancellationToken.None);
        double prevented = opportunity.AttackOpportunity(board.Areas[2], forecast);
        Check(prevented > 0 && opportunity.AttackOpportunity(board.Areas[2], forecast with { Damage = 1 }) == 0,
            "leaving a dangerous enemy intact has a cost, but damage that removes no output tier invents no prevention benefit");
        Check(opportunity.AttackOpportunity(board.Areas[2], forecast with { Damage = 100, KillChance = 1 }) > prevented,
            "removing an enemy's entire next-turn attack offers more prevention benefit than partial suppression");
        Check(opportunity.WorkUsed == 0 && opportunity.AttackOpportunity(board.Areas[2], forecast) == prevented,
            "cached before-after threat comparisons do not consume the original attack search allowance");
        var pressured = opportunityBoard with { Areas = [board.Areas[0] with { Neighbors = [1,2] }, board.Areas[1],
            board.Areas[2] with { Neighbors = [0,1] }] };
        var pressuredRules = new TacticalRules(pressured, CancellationToken.None);
        var pressureForecast = pressuredRules.Forecast(pressured.Areas[0], pressured.Areas[2], actor, defender);
        var pressureComparison = pressuredRules.CompareAttack(pressured.Areas[2], pressureForecast);
        var pressureValue = TacticalCombatPlanner.HitUtility(pressured, pressuredRules, pressured.Areas[0], pressured.Areas[2], actor, pressureForecast);
        Check(pressureComparison.Complete && pressureComparison.Before > pressureComparison.After && pressureValue > 0,
            "an already threatened stack retains a profitable suppressing attack by comparing attack-and-retaliation with leaving the enemy intact");
        var comparison = opportunity.CompareAttack(board.Areas[2], forecast);
        var accepted = forecast with { Counter = 20, DeathChance = 0 };
        double safe = TacticalPreferences.ComparedAttackValue(board.Policy, actor, accepted, comparison, -10);
        Check(safe > 0 && TacticalPreferences.ComparedAttackValue(board.Policy, actor,
                accepted with { Counter = 25 }, comparison, -10) < safe,
            "a preventive attack within the idle-threat tolerance remains eligible and lower combined loss ranks higher");
        Check(TacticalPreferences.ComparedAttackValue(board.Policy with { AttackRiskAcceptanceRatio = 0 }, actor,
                accepted, comparison, -10) == -10,
            "the configurable preventive-attack ratio changes willingness without overriding existing profitable attacks");
        var harmless = defender with { Definition = TacticalDefinitions.Copy(defender.Definition) };
        harmless.Definition.combat.attack.range.minRange = 10000;
        harmless.Definition.combat.attack.range.maxRange = 11000;
        var noHit = opportunityBoard with { Areas = board.Areas.Select(a => a.Id == 2 ? a with { Units = [harmless] } : a).ToArray() };
        Check(new TacticalRules(noHit, CancellationToken.None).AttackOpportunity(noHit.Areas[2], forecast) == 0,
            "a nearby enemy unable to reach a legal damaging shot provides no invented preventive-attack reward");
        Check(new TacticalRules(board, CancellationToken.None).AttackOpportunity(board.Areas[2], forecast) == 0
            && new TacticalRules(opportunityBoard with { Policy = board.Policy with { AttackOpportunityNodes = 0 } },
                CancellationToken.None).AttackOpportunity(board.Areas[2], forecast) == 0,
            "legacy planning and exhausted optional threat queries retain their original exchange scores");
        Check(board.Areas[0].Units[0].Hp == 100 && board.Areas[2].Units[0].Hp == 100 && board.Areas[1].Units.Length == 0,
            "post-shot assessment never mutates live or previously published unit positions and HP");
        var plan = TacticalPlanner.Plan(board, new(), CancellationToken.None);
        Check(plan.Proposals.Any(p => p.Sequence?.Commands.Any(c => c.Action == AiAction.Attack && c.Target == 2) == true),
            "v3 can move onto an exposed tile and attack when suppression makes the complete action worthwhile");
        var weak = actor with { Definition = TacticalDefinitions.Copy(actor.Definition) };
        weak.Definition.minAttack = weak.Definition.maxAttack = 1;
        var weakForecast = rules.Forecast(board.Areas[1], board.Areas[2], weak, defender);
        var unsafeAfter = TacticalAttackAdvance.AfterShot(rules, board.Areas[0], board.Areas[1], board.Areas[2], weak, weakForecast);
        Check(unsafeAfter.Damage > after.Damage
            && TacticalAttackAdvance.RiskCost(board, weak, weakForecast, unsafeAfter)
                > TacticalAttackAdvance.RiskCost(board, actor, forecast, after),
            "an ineffective first shot does not invent the same protection as meaningful suppression");
        var reserveBoard = board with
        {
            Areas = board.Areas.Append(new TacticalArea(3, 1, 2, true, false, false,
            100, 100, NORMAL, NO_INSTALLATION, 3, 0, 0, [1], [Unit(3, 20)]))
            .Select(a => a.Id == 1 ? a with { Neighbors = [0, 2, 3] } : a).ToArray()
        };
        var reserveRisk = TacticalAttackAdvance.AfterShot(new(reserveBoard, CancellationToken.None), reserveBoard.Areas[0],
            reserveBoard.Areas[1], reserveBoard.Areas[2], actor, forecast);
        Check(reserveRisk.Damage > after.Damage,
            "untouched enemy reserves still contribute full residual threat after the first target is suppressed");
        Check(TacticalAttackAdvance.AfterShot(rules, board.Areas[0], board.Areas[1], board.Areas[2], actor,
            forecast with { Counter = 100, DeathChance = 1 }).Complete == false,
            "a lethal immediate counter is not erased by future enemy suppression");
        var bomber = actor with { Definition = TacticalDefinitions.Copy(actor.Definition) };
        bomber.Definition.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        var kill = new CombatForecast(100, 0, 1, 0, false);
        Check(TacticalAttackAdvance.AfterShot(rules, board.Areas[0], board.Areas[1], board.Areas[2], bomber, kill).Damage == 0,
            "destroying the last enemy unit removes its future threat without assuming occupation by a nonoccupying weapon");
        var stacked = board with
        {
            Areas = board.Areas.Select(a => a.Id == 2 ? a with
            { Units = [defender, defender with { Key = 4, Slot = 1 }] } : a).ToArray()
        };
        Check(TacticalAttackAdvance.AfterShot(new(stacked, CancellationToken.None), stacked.Areas[0], stacked.Areas[1],
            stacked.Areas[2], actor, kill).Damage > 0,
            "killing the first defender does not remove the rest of the enemy stack from threat assessment");
        var advanced = board with { Policy = board.Policy with { OccupationThreatMode = 1 } };
        Check(TacticalAttackAdvance.AfterShot(new(advanced, CancellationToken.None), advanced.Areas[0], advanced.Areas[1],
            advanced.Areas[2], actor, forecast).Complete,
            "advanced residual threat analysis handles an already deployed survivor without duplicating it");
        var settings = XElement.Parse("<country ai-engine='tactical-v3'/>");
        Check(AiSelection.Read(settings, null, "unused.xml").Tactical
            && AiSelection.Read(settings, null, "unused.xml").Policy.CombatDepth > 0
            && AiSelection.Read(XElement.Parse("<country ai-engine='tactical-v2'/>"), null, "unused.xml").Engine == "tactical-v2",
            "v3 is a separately selectable engine while v2 remains available unchanged");
        var oldPlan = TacticalPlanner.Plan(board with { PostAttackPlanning = false }, new(), CancellationToken.None);
        var warm = TacticalPlanner.Plan(board, new(), CancellationToken.None, oldPlan.Cache);
        Check(warm.ReusedZones == 0 && warm.Proposals.SequenceEqual(plan.Proposals),
            "v2 cached sector decisions are invalidated when switching to v3 post-shot planning");
        return checks;
    }
}
