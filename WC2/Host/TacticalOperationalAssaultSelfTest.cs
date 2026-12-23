using WC2.AI;

namespace WC2;

/// <summary>Persistent objectives must allow economical flank battles. These
/// synthetic fronts deliberately contain no scenario names or special unit IDs.</summary>
internal static class TacticalOperationalAssaultSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Operational assault: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }

        TacticalUnit Unit(long key, int hp, int attack)
        {
            var definition = new ArmyDef
            {
                id = 97000 + checked((int)key),
                hp = hp,
                movement = 3,
                minAttack = attack,
                maxAttack = attack
            };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            return new(key, 0, definition, hp, hp, 3, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }

        var rocket = Unit(2, 180, 9);
        rocket.Definition.combat.attack.range.minRange = 1000;
        rocket.Definition.combat.attack.range.maxRange = 2000;
        rocket.Definition.combat.attack.engagementMode = COMBAT_ENGAGEMENT_PROJECTILE;
        rocket.Definition.combat.traits |= ARMY_COMBAT_TRAIT_CANNOT_OCCUPY;
        var areas = new TacticalArea[]
        {
            new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
                [1, 2, 3], [Unit(1, 400, 2), rocket, Unit(3, 250, 6)], StrategicValue: 100),
            new(1, 1, 2, true, false, false, 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
                [0, 2], [Unit(4, 300, 8)], StrategicValue: 500),
            new(2, 1, 2, true, false, false, 100, 100, NORMAL, NO_INSTALLATION, 0, 0, 0,
                [0, 1], [Unit(5, 45, 1) with { Value = 40 }], StrategicValue: 60),
            new(3, 0, 1, true, false, false, -100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0,
                [0], [], StrategicValue: 10)
        };
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            Turn = 2,
            Areas = areas,
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "opponent", 2, DEFEAT_TYPE.LAND)],
            Cards = [],
            TransportCards = [],
            Expeditions = null,
            Maritime = null,
            Campaign = null,
            CampaignState = new(),
            LandingCosts = [],
            HarvestPreparations = [],
            GarrisonReserved = [],
            SupportMoved = [],
            EnemyProduction = [],
            PostAttackPlanning = true,
            PersistentPlanning = true,
            AdaptivePlanning = true,
            Operational = null,
            Policy = new()
            {
                Workers = 1,
                DefenceEnterRisk = 10,
                ResponsePlanningNodes = 65536,
                OperationalPlanningNodes = 65536,
                ResponseActions = 128
            }
        };
        var intent = new TacticalOperationalPlan(board, new double[areas.Length], CancellationToken.None);
        Check(intent.ForArea(0)?.Target == 1, "a strong high-value objective remains the long-term destination");

        var costly = new TacticalProposal(AiAction.Attack, 0, 1, 1, rocket.Key, 12, "costly frontal exchange");
        var flank = costly with { Target = 2, Score = 35, Reason = "economical flank exchange" };
        Check(intent.Influence(flank).Score > intent.Influence(costly).Score,
            "long-term objective bias cannot reverse a better flank exchange");
        Check(intent.Influence(flank).Score > flank.Score,
            "weakening nearby resistance counts as progress toward the persistent objective");
        Check(intent.Influence(costly with { Score = -1 }).Score == -1,
            "persistent objective cannot revive a negative-value frontal attack");

        var variants = Enumerable.Range(0, 6).Select(i => costly with { Score = 100 - i, Reason = "frontal variant " + i }).ToArray();
        var alternatives = variants.Append(flank with { Score = 94 }).ToArray();
        var shortlist = TacticalTurnEvaluation.SelectContenders(alternatives, 2);
        Check(shortlist.Length == 2 && shortlist[0] == alternatives[0] && shortlist[1].Target == 2,
            "response budget compares a distinct flank before more variants of the same frontal attack");
        var movedFire = costly with
        {
            Action = AiAction.Move,
            Target = 3,
            Destination = 3,
            Sequence = new([new(AiAction.Move, 0, 3, rocket.Key, 3), new(AiAction.Attack, 3, 1, rocket.Key)])
        };
        Check(TacticalTurnEvaluation.SelectContenders([costly, movedFire, flank], 2)[1] == flank,
            "different firing origins of the same attack do not crowd out a different combat target");
        Check(TacticalTurnEvaluation.SelectContenders([costly, movedFire], 2).Length == 2,
            "unused response slots still compare useful variants when there is only one target");
        var urgent = variants.Select(p => p with { OperationPriority = 3 }).Append(flank).ToArray();
        var urgentRanking = TacticalTurnEvaluation.Rank(board with { Policy = board.Policy with { ResponseCandidates = 2 } },
            urgent, CancellationToken.None);
        Check(urgentRanking.Take(variants.Length).All(p => p.OperationPriority == 3),
            "diverse shortlisting retains urgent fallback variants ahead of lower-priority actions");

        var scope = Enumerable.Range(0, areas.Length).ToHashSet();
        var casualty = board with
        {
            Areas = areas.Select(a => a.Id == 0 ? a with
            {
                Units = a.Units.Where(u => u.Key != rocket.Key).Append(Unit(-91, 500, 20)).ToArray()
            } : a).ToArray()
        };
        Check(TacticalPreferences.ImmediateArmyLoss(board, casualty, scope) >= rocket.Value,
            "a fresh powerful recruit cannot conceal a veteran lost during the proposed attack");
        var moved = board with
        {
            Areas = areas.Select(a => a.Id == 0 ? a with { Units = a.Units.Where(u => u.Key != rocket.Key).ToArray() }
                : a.Id == 3 ? a with { Units = [rocket] } : a).ToArray()
        };
        Check(TacticalPreferences.ImmediateArmyLoss(board, moved, scope) == 0,
            "changing a firing position is not mistaken for a casualty");

        var plan = TacticalPlanner.Plan(board, new(), CancellationToken.None);
        var firstShot = plan.Proposals.FirstOrDefault()?.Sequence?.Commands.FirstOrDefault(c => c.Action == AiAction.Attack);
        int firstTarget = firstShot?.Target ?? (plan.Proposals.FirstOrDefault()?.Action == AiAction.Attack
            ? plan.Proposals[0].Target : -1);
        Check(plan.CampaignState.StrategicOperations.Any(o => o.Target == 1)
            && firstTarget == 2,
            "root v5 planner retains the strong objective but opens with the weak flank instead of spending all fire on it");
        var warm = TacticalPlanner.Plan(board, new(), CancellationToken.None, plan.Cache);
        Check(plan.Proposals.SequenceEqual(warm.Proposals), "flank-first planning is deterministic with a warm sector cache");

        var allied = board with
        {
            CampaignState = intent.State,
            Countries = board.Countries.Append(new TacticalCountry(2, "ally", 1, DEFEAT_TYPE.LAND)).ToArray(),
            Areas = areas.Select(a => a.Id == 1 ? a with { Owner = 2, Alliance = 1 } : a).ToArray()
        };
        var afterAlly = TacticalPlanner.Plan(allied, new(), CancellationToken.None);
        Check(afterAlly.CampaignState.StrategicOperations.All(o => o.Target != 1)
            && afterAlly.Proposals.All(p => p.Action != AiAction.Attack || p.Target != 1)
            && afterAlly.Proposals.All(p => p.Sequence?.Commands.All(c => c.Action != AiAction.Attack || c.Target != 1) != false),
            "allied capture terminates the old objective and its attacks before choosing a new goal");

        OwnershipChecks(Check);
        return checks;
    }

    private static void OwnershipChecks(Action<bool, string> check)
    {
        var actor = g_GameManager.allCountry[0];
        var ally = g_GameManager.allCountry[2];
        var target = g_Scene.GetArea(1);
        var selection = actor.Ai;
        var campaign = actor.AiCampaign;
        var owner = target.country;
        int alliance = ally.alliance;
        try
        {
            actor.Ai = new("tactical-v5", new());
            ally.alliance = actor.alliance;
            actor.AiCampaign = new()
            {
                Operations = [new(AiOperationKind.Land, 0, 1, 0, 0, 1, 100)],
                StrategicOperations = [new(0, 0, 1, StrategicGoal.Capture, StrategicApproach.Advance,
                    0, 0, 100, 50, 0, 100, [0], [0], [0], "pending assault")]
            };
            target.country = ally;
            check(TacticalAiController.RefreshLandingOwnership(actor, g_Scene)
                && actor.AiCampaign.Operations.Length == 0 && actor.AiCampaign.StrategicOperations.Length == 0,
                "live ownership gate cancels both land and strategic intent as soon as an ally takes the target");
            actor.AiCampaign = new()
            {
                Operations = [new(AiOperationKind.Land, 0, 1, 0, 0, 1, 100)],
                StrategicOperations = [new(0, 0, 1, StrategicGoal.Capture, StrategicApproach.Advance,
                    0, 0, 100, 50, 0, 100, [0], [0], [0], "capture then develop")]
            };
            target.country = actor;
            check(!TacticalAiController.RefreshLandingOwnership(actor, g_Scene)
                && actor.AiCampaign.Operations.Length == 0 && actor.AiCampaign.StrategicOperations.Length == 0,
                "our own completed capture retires the goal without cancelling paired construction and recruitment");
            actor.AiCampaign = new()
            {
                StrategicOperations = [new(0, 0, 0, StrategicGoal.Capture, StrategicApproach.Hold,
                    0, 0, 100, 0, 0, 0, [0], [0], [0], "wait for an opportunity")]
            };
            check(!TacticalAiController.RefreshLandingOwnership(actor, g_Scene)
                && actor.AiCampaign.StrategicOperations.Length == 1,
                "an owned holding anchor does not repeatedly cancel the planner while waiting");
        }
        finally
        {
            actor.Ai = selection;
            actor.AiCampaign = campaign;
            target.country = owner;
            ally.alliance = alliance;
        }
    }
}
