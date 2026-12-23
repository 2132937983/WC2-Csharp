using WC2.AI;

namespace WC2;

internal static class TacticalProductionPlanningSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Production plan: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var original = template.Areas.SelectMany(a => a.Units).First();
        var recruits = Enumerable.Range(0, 3).Select(i => original with { Key = -5000 + i, Slot = i }).ToArray();
        var build = new TacticalCard(800, 0, 0, -1, AiSpend.Construction, 10, 0, -1, 0, -1, 0, INDUSTRY, NO_INSTALLATION);
        var draft = new TacticalCard(801, 0, 0, -1, AiSpend.Reinforcement, 20, 0,
            original.Definition.id, 100, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Recruit: original);
        var choice = new TacticalRecruitCost(draft.Id, draft.ArmyId, draft.Money, draft.Industry, 100, original);
        TacticalFootholdOption Option(int levels, TacticalRecruitCost recruit, int money = 10) =>
            new(0, 0, build, new([recruit]), Enumerable.Repeat(build with { Money = money }, levels).ToArray(),
                ProjectedCity: 0, ProjectedIndustry: levels, EconomicGain: levels * 100);
        var one = Option(1, choice);
        var three = Option(3, choice);
        var minimal = TacticalProductionOptions.MinimalRecruitChains(new([one, three])).ToArray();
        Check(minimal.Length == 1 && minimal[0] == one,
            "one-industry recruit does not buy three industry levels for an unrelated economic bonus");
        var stronger = choice with { Recruit = original with { Hp = original.Hp + 100, MaxHp = original.MaxHp + 100 } };
        Check(TacticalProductionOptions.MinimalRecruitChains(new([one, Option(3, stronger)])).Count() == 2,
            "higher production remains an option when it actually changes the produced unit");
        Check(TacticalProductionOptions.MinimalRecruitChains(new([one, Option(3, choice, money: 1)])).Count() == 2,
            "a longer but cheaper alternative remains available instead of a blanket level cap");
        var orders = recruits.Select(u => new TacticalCommand(AiAction.Attack, 0, 1, u.Key)).ToArray();
        var sequence = TacticalCombatPlanner.RecruitmentOrders([draft, draft, draft], recruits, orders, 2);
        Check(sequence.Commands.Take(2).All(c => c.Action == AiAction.Card)
            && sequence.Commands[2].Action == AiAction.Attack && sequence.Commands[3].Action == AiAction.Attack
            && sequence.Commands[4].ReviewRecruitTarget == 1 && sequence.Commands[4].ProducesUnitKey == recruits[2].Key,
            "three-unit plan probes two recruits and attacks before the conditional third purchase");
        Check(sequence.Commands.Count(c => c.Card?.Recruit != null) == 3,
            "the full three-unit force remains in the plan before real output is observed");
        var five = Enumerable.Range(0, 5).Select(i => original with { Key = -6000 + i }).ToArray();
        var fivePlan = TacticalCombatPlanner.RecruitmentOrders(Enumerable.Repeat(draft, 5).ToArray(), five,
            five.Select(u => new TacticalCommand(AiAction.Attack, 0, 1, u.Key)).ToArray(), 2);
        Check(fivePlan.Commands.Select(c => c.Action).SequenceEqual(new[]
            { AiAction.Card, AiAction.Card, AiAction.Attack, AiAction.Attack,
                AiAction.Card, AiAction.Card, AiAction.Attack, AiAction.Attack, AiAction.Card, AiAction.Attack }),
            "configurable step two handles an arbitrary five-unit commitment as two then two then one");
        var soloPlan = TacticalCombatPlanner.RecruitmentOrders([draft, draft, draft], recruits, orders, 1);
        Check(soloPlan.Commands.Select(c => c.Action).SequenceEqual(new[]
            { AiAction.Card, AiAction.Attack, AiAction.Card, AiAction.Attack, AiAction.Card, AiAction.Attack }),
            "step one observes each real recruit attack before the next purchase");
        var effect = new DraftArmyEffectDef();
        var definition = new CardDef { effects = { effect } };
        Check(TacticalCapture.RepeatableDraft(definition), "an ordinary draft may participate in a repeated batch");
        effect.conditions.Add(new SourceCountryBuffCountConditionDef { lessThan = 1 });
        Check(!TacticalCapture.RepeatableDraft(definition),
            "a source-count condition prevents promising repeated recruits from one current availability check");
        var area = template.Areas[0] with { Owner = template.Country, Alliance = template.Alliance, Units = [], Neighbors = [] };
        var target = template.Areas[1] with { Owner = 1, Alliance = 2, Units = [], Neighbors = [] };
        var board = template with { Areas = [area, target], Money = 60, Industry = 0 };
        var commitment = new TacticalProposal(AiAction.Card, 0, 0, 0, -1, 100, "committed force", draft,
            Sequence: new(sequence.Commands.Where(c => c.Action == AiAction.Card)));
        var projected = TacticalProposalProjection.Apply(board, commitment, new(board, CancellationToken.None));
        Check(projected?.Areas[0].Units.Length == 3 && projected.Money == 0 && board.Money == 60 && board.Areas[0].Units.Length == 0,
            "committed force projection reserves all three costs and slots without producing live phantom units");
        Check(TacticalProposalProjection.Apply(board with { Money = 59 }, commitment, new(board, CancellationToken.None)) == null,
            "two affordable recruits cannot justify promising an unaffordable third");
        var infantry = TacticalDefinitions.Copy(original.Definition);
        infantry.hp = 100; infantry.movement = 3; infantry.minAttack = infantry.maxAttack = 12;
        var recruit = original with { Key = -1, Definition = infantry, Hp = 100, MaxHp = 100, Movement = 3,
            Active = true, Value = 100, Cards = 0, Level = 0, AttackBonus = 0, Defence = 0 };
        var opposition = TacticalDefinitions.Copy(infantry);
        opposition.minAttack = opposition.maxAttack = 10;
        var battle = board with
        {
            Country = 0, Alliance = 1, Money = 1000, Industry = 1000, PostAttackPlanning = true,
            PersistentPlanning = true, AdaptivePlanning = true, Campaign = null, CampaignState = new(),
            Areas = [area with { Id = 0, Owner = 0, Alliance = 1, Neighbors = [1], StrategicValue = 0 },
                target with { Id = 1, Owner = 1, Alliance = 2, Neighbors = [0, 2], StrategicValue = 0,
                    Units = [recruit with { Key = 91, Definition = opposition, Hp = 210, MaxHp = 210, Value = 500 }] },
                target with { Id = 2, Owner = 1, Alliance = 2, Neighbors = [1], Units = [] }],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "opposition", 2, DEFEAT_TYPE.LAND)],
            Cards = [draft with { Money = 10, Recruit = recruit, Repeatable = true }], TransportCards = [],
            Policy = new() { Workers = 1, ReserveFraction = 0, CombatDepth = 3, CombatRecruitBatch = 4,
                ProductionPlanningNodes = 32768 }
        };
        var plans = TacticalCombatPlanner.Plan(battle, [0], new double[3], new(), 65536, CancellationToken.None).ToArray();
        Check(plans.Any(p => p.Sequence?.Commands.Count(c => c.Card?.Recruit != null) >= 3
            && p.Sequence.Commands.Any(c => c.ReviewRecruitTarget >= 0)),
            "real combat search emits a funded multi-recruit battle with a deferred observation checkpoint");
        Check(plans.OrderByDescending(p => p.Score).First().Sequence.Commands.Count(c => c.Card?.Recruit != null) >= 2,
            "single and multi-recruit plans share a scoring scale so the useful complete force can win");
        Check(TacticalCombatPlanner.Plan(battle with { Money = 29 }, [0], new double[3], new(), 65536, CancellationToken.None)
            .All(p => p.Sequence?.Commands.Count(c => c.Card?.Recruit != null) < 3),
            "real combat search reserves the full force cost before offering a third recruit");
        Check(TacticalCombatPlanner.Plan(battle with { Cards = [battle.Cards[0] with { Repeatable = false }] },
            [0], new double[3], new(), 65536, CancellationToken.None)
            .All(p => p.Sequence?.Commands.Count(c => c.Card?.Recruit != null) <= 1),
            "real combat search does not repeat a cooldown-limited draft");
        var two = plans.Where(p => p.CombatFunding?.Purchases == 2).OrderByDescending(p => p.Score).First();
        var threeUnits = plans.Where(p => p.CombatFunding is { Purchases: 3, ImmediatePurchases: 2 })
            .OrderByDescending(p => p.Score).First();
        // Keep the actual searched/safety-checked sequences; isolate allocation
        // from their relative tactical scores for the resource boundary checks.
        two = two with { Score = 100 };
        threeUnits = threeUnits with { Score = 200 };
        var fundingBoard = battle with { CompetingBudgets = true, LandingRegion = null, RecoveryReserve = null,
            Policy = battle.Policy with { EmergencyReserveFraction = 0 } };
        var funded = TacticalBudgetAllocation.Resolve(fundingBoard, new(), [threeUnits, two], CancellationToken.None);
        Check(funded.Requests.Any(r => r.Purpose == TacticalFundingPurpose.CombatContingency
            && r.Use == TacticalFundingUse.Save && r.Money == 10 && r.RequiresProposal == two
            && r.Condition != null),
            "real staged combat emits a purpose-labelled conditional budget for the later recruit");
        Check(funded.Proposals.Single().Sequence == threeUnits.Sequence
            && funded.Grants.Sum(g => g.Money) == 30,
            "granting the immediate and conditional budgets submits the original complete three-unit battle and funds every purchase once");
        var reducedFunding = TacticalBudgetAllocation.Resolve(fundingBoard with { Money = 25 }, new(), [threeUnits, two], CancellationToken.None);
        Check(reducedFunding.Proposals.Single().Sequence == two.Sequence
            && reducedFunding.Grants.All(g => g.Request.Purpose != TacticalFundingPurpose.CombatContingency),
            "rejecting the conditional recruit selects the independently searched two-unit battle instead of truncating three-unit safety assumptions");
        var isolated = TacticalBudgetAllocation.Resolve(fundingBoard, new(), [threeUnits], CancellationToken.None);
        Check(isolated.Proposals.Single().Sequence == threeUnits.Sequence
            && isolated.Grants.Single().Money == 30 && isolated.Grants.Single().Request.Use == TacticalFundingUse.Spend,
            "without a verified smaller plan a full battle remains an indivisible immediate commitment");
        Check(TacticalBudgetAllocation.Resolve(fundingBoard with { Money = 15 }, new(), [threeUnits, two], CancellationToken.None)
            .Proposals.Length == 0,
            "when even immediate production is cut no old full-force sequence is executed on an underfunded budget");
        var oneAction = TacticalDefinitions.Copy(infantry); oneAction.movement = 1;
        var weakCounter = TacticalDefinitions.Copy(opposition); weakCounter.minAttack = weakCounter.maxAttack = 1;
        weakCounter.combat.counter.range.minRange = 1000; weakCounter.combat.counter.range.maxRange = 0;
        var broadBattle = fundingBoard with { Policy = fundingBoard.Policy with { CombatDepth = 4 },
            Cards = [fundingBoard.Cards[0] with { Recruit = recruit with { Definition = oneAction, Movement = 1 } }],
            Areas = fundingBoard.Areas.Select(a => a.Id == 1 ? a with { Units = [a.Units[0] with
                { Definition = weakCounter, Hp = 500, MaxHp = 500 }] } : a).ToArray() };
        var wider = TacticalCombatPlanner.Plan(broadBattle, [0], new double[3], new(), 65536, CancellationToken.None)
            .Where(p => p.CombatFunding != null).ToArray();
        Check(new[] { 2, 3, 4 }.All(n => wider.Any(p => p.CombatFunding.Purchases == n)),
            "native combat search independently evaluates two-, three- and four-unit battle commitments");
        var packages = new[] { 2, 3, 4 }.Select(n => wider.Where(p => p.CombatFunding.Purchases == n)
            .OrderByDescending(p => p.Score).First() with { Score = n == 2 ? 100 : n == 3 ? 180 : 240 }).ToArray();
        var middle = TacticalBudgetAllocation.Resolve(broadBattle with { Money = 30 }, new(), packages, CancellationToken.None);
        Check(middle.Proposals.Single().Sequence == packages[1].Sequence
            && middle.Grants.Where(g => g.Request.Purpose == TacticalFundingPurpose.CombatContingency).Single().Money == 10,
            "cutting a two-recruit contingency in half selects the independently planned three-unit battle and reserves exactly one extra recruit");
        Check(TacticalBudgetAllocation.Resolve(broadBattle with { Money = 40 }, new(), packages, CancellationToken.None)
            .Proposals.Single().Sequence == packages[2].Sequence,
            "a complete contingency award retains the full independently planned four-unit commitment");
        return checks;
    }
}
