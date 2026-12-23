using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalConquestPlanSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Conquest projection: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, int attack, bool sea = false)
        {
            var def = new ArmyDef { id = 978000 + checked((int)key), hp = hp, minAttack = attack, maxAttack = attack, movement = 3, isNavy = sea };
            armydef_internal.SetDefaultCombatProfile(def.combat.attack);
            armydef_internal.SetDefaultCombatProfile(def.combat.counter);
            def.combat.counter.range.maxRange = 0;
            def.combat.counter.range.minRange = 1000;
            return new(key, 0, def, hp, hp, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        var actor = Unit(1, 500, 100);
        var defender = Unit(2, 20, 1);
        var ship = Unit(4, 400, 20, true);
        int[][] links = [[1, 2], [0, 3], [0], [1, 4], [3]];
        var areas = links.Select((neighbors, id) => new TacticalArea(id, id == 0 ? 0 : id == 4 ? -1 : 1,
            id == 0 ? 1 : id == 4 ? -1 : 2, true, id == 2, false, id * 50, 0, id == 1 ? LARGE_CITY : NORMAL,
            NO_INSTALLATION, 0, 0, 0, neighbors, id == 0 ? [actor] : id == 1 ? [defender, defender with { Key = 3, Slot = 1 }]
                : id == 2 ? [ship] : [])).ToArray();
        var board = template with
        {
            Areas = areas,
            Topology = null,
            Country = 0,
            Alliance = 1,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "target", 2, DEFEAT_TYPE.CORE)],
            AdaptivePlanning = true,
            PostAttackPlanning = true,
            PersistentPlanning = true,
            Cards = [],
            CampaignState = new(),
            Campaign = null,
            Operational = null,
            Maritime = null,
            LandingCosts = [],
            Expeditions = null,
            GarrisonReserved = [],
            Policy = template.Policy with { EliminationMaxPlans = 2, CombatDepth = 3 }
        };
        var kill = new CombatForecast(20, 0, 1, 0, false);
        var first = TacticalBattleProjection.Hit(board, 0, 0, 1, actor, kill, 3);
        Check(!first.Occupied && first.Board.Areas[1].Units.Length == 1 && first.Board.Areas[2].Units.Length == 1,
            "killing only the first of several core defenders never removes the country's remote navy");
        var last = TacticalBattleProjection.Hit(first.Board, 0, 0, 1, first.Actor, kill, first.Actor.Movement);
        Check(last.Occupied && last.Board.Areas[1].Owner == 0 && last.Board.Areas[2].Owner == -1
            && last.Board.Areas[2].Units.Length == 0 && last.Board.Areas[3].Owner == 0,
            "clearing and occupying the final core removes all losing units, transfers normal land and releases sea ownership");
        Check(board.Areas[1].Units.Length == 2 && board.Areas[2].Units.Length == 1 && board.Areas[3].Owner == 1,
            "conquest settlement only changes a private battle branch");
        var battle = TacticalCombatPlanner.LocalBattle(board with { Policy = board.Policy with { ExtinctionBonus = 500 } },
            new() { actor.Key }, new HashSet<int> { 1, 2 }, 65536, CancellationToken.None);
        Check(battle.Orders.Count(c => c.Action == AiAction.Attack && c.Target == 1) == 2
            && battle.Board.Areas[2].Units.Length == 0,
            "joint battle search can clear both home defenders and remove the remote fleet through conquest instead of separately attacking it");
        var lastLand = board with
        {
            Countries = [board.Countries[0], board.Countries[1] with { Defeat = DEFEAT_TYPE.LAND }],
            Areas = areas.Select(a => a.Id == 3 ? a with { Owner = -1, Alliance = -1 } : a).ToArray()
        };
        var landFirst = TacticalBattleProjection.Hit(lastLand, 0, 0, 1, actor, kill, 3);
        var landLast = TacticalBattleProjection.Hit(landFirst.Board, 0, 0, 1, landFirst.Actor, kill, landFirst.Actor.Movement);
        Check(landLast.Board.Areas[2].Units.Length == 0,
            "occupying the last LAND territory removes its remaining warships without separately attacking them");
        var army = lastLand with { Countries = [lastLand.Countries[0], lastLand.Countries[1] with { Defeat = DEFEAT_TYPE.ARMY }] };
        var armyFirst = TacticalBattleProjection.Hit(army, 0, 0, 1, actor, kill, 3);
        var armyLast = TacticalBattleProjection.Hit(armyFirst.Board, 0, 0, 1, armyFirst.Actor, kill, armyFirst.Actor.Movement);
        Check(armyLast.Board.Areas[2].Units.Length == 1,
            "ARMY mode retains an offshore surviving army after the last land capture");
        var rules = new TacticalRules(landFirst.Board, CancellationToken.None);
        Check(rules.CompareAttack(landFirst.Board.Areas[1], kill, true).After == 0
            && rules.CompareAttack(landFirst.Board.Areas[1], kill, false).After > 0,
            "post-attack threat removes defeated-country fleets only when the last defending layer is really occupied");
        var nonoccupier = landFirst.Actor with { Definition = TacticalDefinitions.Copy(actor.Definition) };
        nonoccupier.Definition.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        Check(!TacticalBattleProjection.Hit(landFirst.Board, 0, 0, 1, nonoccupier, kill, 2).Occupied,
            "a nonoccupying ranged clear does not invent a final-land capture or conquest");
        var emptyCore = board with
        {
            Areas = areas.Select(a => a.Id == 1 ? a with { Units = [] }
            : a.Id == 3 ? a with { Units = [defender] } : a).ToArray()
        };
        var endedOnMove = TacticalBattleProjection.Hit(emptyCore, 0, 1, 3, actor, kill with { Counter = 1000, DeathChance = 1 }, 2);
        Check(!endedOnMove.Died && !endedOnMove.Killed && endedOnMove.Actor.Movement == 2 && endedOnMove.Board.Areas[3].Units.Length == 0,
            "capturing a vacant final core before firing cancels a now-obsolete attack instead of inventing counter damage or an AP charge");
        var plan = new TacticalEliminationPlan(board, CancellationToken.None).Operations.Single();
        Check(plan.Elimination.CriticalAreas.SequenceEqual([1]),
            "CORE elimination targets come from rules and omit normal land and all sea areas");
        var nearbyCountries = new TacticalEliminationPlan(board with
        {
            Countries = board.Countries.Append(new TacticalCountry(2, "second", 3, DEFEAT_TYPE.CORE)).ToArray(),
            Areas = areas.Select(a => a.Id == 0 ? a with { Neighbors = [1, 2, 4] }
                : a.Id == 3 ? a with { Owner = 2, Alliance = 3, Type = LARGE_CITY }
                : a.Id == 4 ? a with { Owner = 2, Alliance = 3, Neighbors = [0, 3] } : a).ToArray()
        }, CancellationToken.None);
        Check(nearbyCountries.Operations.Length == 2 && nearbyCountries.Operations[0].Elimination.Country == "target",
            "when several countries are eligible, the closer critical-country objective receives the first elimination slot");
        var landPlan = new TacticalEliminationPlan(lastLand, CancellationToken.None).Operations.Single();
        Check(landPlan.Elimination.CriticalAreas.SequenceEqual([1]), "LAND elimination plans never require naval cleanup");
        var offshoreOnly = lastLand with { Areas = lastLand.Areas.Select(a => a.Id == 0 ? a with { Neighbors = [2] }
            : a.Id == 2 ? a with { Neighbors = [0, 1] } : a).ToArray() };
        Check(new TacticalEliminationPlan(offshoreOnly, CancellationToken.None).Operations.Length == 0,
            "an offshore country within two hops is not an elimination objective without a direct land border");
        var expanded = lastLand with
        {
            Turn = lastLand.Turn + 1,
            CampaignState = new() { Operations = [landPlan] },
            Areas = lastLand.Areas.Select(a => a.Id == 4 ? a with { Owner = 1, Alliance = 2 } : a).ToArray()
        };
        var failed = new TacticalEliminationPlan(expanded, CancellationToken.None);
        Check(failed.Operations.Length == 0 && failed.State.Transitions.Any(t => t.Outcome == AiPlanOutcome.Failed),
            "an enemy retreat into a newly acquired distant land fails the close elimination plan instead of keeping stale objectives");
        var refresh = new TacticalEliminationPlan(board with
        {
            Turn = board.Turn + 1,
            CampaignState = new() { Operations = [plan] },
            Areas = areas.Select(a => a.Id == 3 ? a with { Type = LARGE_CITY } : a).ToArray()
        }, CancellationToken.None);
        Check(refresh.Operations.Single().Elimination.CriticalAreas.SequenceEqual([1, 3])
            && refresh.Operations.Single().StartedTurn == plan.StartedTurn,
            "rule-derived critical territories refresh across turns without restarting an existing country's plan");
        var stalled = new TacticalEliminationPlan(board with
        {
            Turn = plan.LastProgressTurn + board.Policy.EliminationStallTurns,
            CampaignState = new() { Operations = [plan] }
        }, CancellationToken.None);
        Check(stalled.Operations.Length == 0 && stalled.State.Transitions.Any(t => t.Outcome == AiPlanOutcome.Failed),
            "a persistently stalled elimination plan expires and cannot recreate itself repeatedly within the same turn");
        var registry = new AiCampaignState { Operations = [plan with { Activity = AiPlanActivity.Suspended, SuspensionReason = "fixture" }] };
        var restored = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(registry));
        restored.Validate(board.Areas.Length);
        var detached = restored.DetachedCopy();
        detached.Operations[0].Elimination.CriticalAreas[0] = 0;
        Check(restored.Operations[0].Activity == AiPlanActivity.Suspended && restored.Operations[0].Elimination.CriticalAreas[0] == 1,
            "country objectives and suspended activity round-trip through saves with detached requirement arrays");
        var waiting = AiLongTermLifecycle.SetActivity(new AiOperation(AiOperationKind.Landing, 0, 1, 1, 1, 2, 40),
            AiPlanActivity.Suspended, 2, "land funding");
        var retained = AiLongTermLifecycle.RetainObjective(waiting, 20, 2, 40, 4, int.MaxValue, true);
        var activeAgain = AiLongTermLifecycle.SetActivity((AiOperation)retained.After, AiPlanActivity.Active, 20);
        Check(retained.After != null && activeAgain.StartedTurn == 1 && activeAgain.LastProgressTurn == 1
            && AiLongTermLifecycle.RetainObjective(activeAgain, 21, 2, 40, 4, int.MaxValue, true).After != null,
            "suspension preserves the original intent and progress clock while paused turns do not count as stalled planning");
        var completed = AiLongTermLifecycle.ReviewOwnership(plan, new TacticalPlanWorld(last.Board));
        Check(completed.Outcome == AiPlanOutcome.Completed,
            "a real conquered country completes the persistent country objective rather than merely redirecting to its former fleet");
        var landingBoard = board with
        {
            Areas = areas.Select(a => a.Id == 0 ? a with { Neighbors = [2], Units = [] }
            : a.Id == 2 ? a with { Owner = 0, Alliance = 1, Neighbors = [0, 1, 3], Units = [actor with { Key = 30, Cards = 1 << (int)CARRIER }] }
            : a.Id == 3 ? a with { Neighbors = [1, 2, 4] } : a).ToArray(),
            CampaignState = new() { Operations = [new(AiOperationKind.Landing, 0, 1, board.Turn, board.Turn, 1, 40)] }
        };
        landingBoard = TacticalLongTermPlanning.Prepare(landingBoard, CancellationToken.None);
        var opportunity = TacticalOpportunisticLandingPlanner.Plan(landingBoard, new double[5], new(), CancellationToken.None)
            .FirstOrDefault(p => p.FootholdTarget == 3);
        Check(landingBoard.Campaign.LandingGoal == 1 && opportunity != null && opportunity.Sequence.Commands[0].Destination == 3,
            "a locked occupied landing target does not prevent entering another adjacent empty shore and starting independent base development");
        var fundingBoard = board with
        {
            Areas = areas.Select(a => a.Id == 0 ? a with { StrategicValue = 200, Units = [] }
            : a.Id == 1 ? a with { Units = [Unit(20, 800, 100)] } : a).ToArray(),
            Cards = [new(979001, 0, 0, -1, AiSpend.Reinforcement, 50, 10, actor.Definition.id, 100, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: actor)]
        };
        var funding = TacticalMaritimeFunding.Assess(fundingBoard, CancellationToken.None);
        Check(funding.LandUrgent && funding.Money > 0 && funding.Industry > 0,
            "urgent land defence reserves actual native recruitment prices before optional maritime expansion");
        var navalCard = fundingBoard.Cards[0] with { Recruit = ship };
        Check(!new AiBudgetState().Allows(navalCard, fundingBoard with { MaritimeFunding = funding, Money = funding.Money, Industry = funding.Industry }, false)
            && new AiBudgetState().Allows(navalCard, fundingBoard with { MaritimeFunding = funding, Money = funding.Money + 1000, Industry = funding.Industry + 1000 }, false),
            "funding blocks an unaffordable second front but permits simultaneous land and naval work when money is sufficient");
        var defencePlan = TacticalPlanner.Plan(fundingBoard with { Money = 1000, Industry = 1000 }, new(), CancellationToken.None);
        Check(defencePlan.Proposals.Any(p => p.Source == 0 && p.Card?.Recruit?.Definition.IsNavy() == false
            && p.BudgetOwner?.StartsWith("region/", StringComparison.Ordinal) == true)
            && defencePlan.CampaignState.StrategicOperations.Any(o => o.Goal == StrategicGoal.Protect && o.Members.Contains(0)),
            "threatened-city reinforcement is funded by the current defensive operation rather than an independent card priority");
        var distantThreat = fundingBoard with { Areas = fundingBoard.Areas.Select(a => a.Id == 0
            ? a with { Neighbors = [2] } : a.Id == 2 ? a with { Sea = false, Owner = 0, Alliance = 1, Units = [], Neighbors = [0, 3] }
            : a.Id == 3 ? a with { Owner = 0, Alliance = 1, Units = [], Neighbors = [2, 1] }
            : a.Id == 1 ? a with { Neighbors = [3] } : a).ToArray() };
        Check(TacticalMaritimeFunding.Assess(distantThreat, CancellationToken.None).Money > 0,
            "valuable-city defence at three tiles receives the same budget protection as adjacent threats");
        var distantDefence = TacticalPlanner.Plan(distantThreat with { Money = 1000, Industry = 1000 }, new(), CancellationToken.None);
        Check(distantDefence.CampaignState.StrategicOperations.Any(o => o.Goal == StrategicGoal.Protect && o.Members.Contains(0))
            && distantDefence.Funding.Requests.Any(r => r.Intent is TacticalStrategicOperation { Goal: StrategicGoal.Protect }),
            "three-tile defence activates the regional plan and submits its budget without waiting for direct border contact");
        Check(distantDefence.Proposals.Any(p => p.Source == 0 && p.Card?.Recruit != null && p.BudgetOwner != null),
            "a better counterattack or elimination plan may win the threatened city's recruitment budget instead of a compulsory passive garrison");
        return checks;
    }
}
