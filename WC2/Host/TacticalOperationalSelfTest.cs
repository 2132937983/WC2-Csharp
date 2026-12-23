using System.Text.Json;
using System.Xml.Linq;
using WC2.AI;

namespace WC2;

internal static class TacticalOperationalSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Adaptive operations: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp = 100, int attack = 4, int movement = 3, bool navy = false)
        {
            var definition = new ArmyDef
            {
                id = 95000 + checked((int)key),
                hp = hp,
                movement = movement,
                minAttack = attack,
                maxAttack = attack,
                isNavy = navy
            };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            definition.combat.attack.range.maxRange = 1000;
            return new(key, 0, definition, hp, hp, movement, true, 0, 0, 0, 0, 0, 100, 0, 0);
        }
        TacticalArea Area(int id, int owner, int[] links, TacticalUnit[] units, int value = 100, bool sea = false) =>
            new(id, owner, owner < 0 ? -1 : owner + 1, true, sea, false, id * 100, 0,
                NORMAL, NO_INSTALLATION, 0, 0, 0, links, units, StrategicValue: value);
        var board = template with
        {
            Country = 0,
            Alliance = 1,
            Turn = 1,
            Money = 1000,
            Industry = 1000,
            Cards = [],
            TransportCards = [],
            Expeditions = null,
            Maritime = null,
            Campaign = null,
            CampaignState = new(),
            PersistentPlanning = true,
            AdaptivePlanning = true,
            Operational = null,
            HarvestPreparations = [],
            LandingCosts = [],
            GarrisonReserved = [],
            SupportMoved = [],
            EnemyProduction = [],
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "enemy", 2, DEFEAT_TYPE.LAND)],
            Policy = new()
            {
                Workers = 1,
                OperationalPlanningNodes = 65536,
                ResponsePlanningNodes = 32768,
                ResponseActions = 64,
                CombatDepth = 0,
                OperationalFrontWidth = 5,
                OperationalRadius = 3
            },
            Areas = [Area(0, 0, [1, 2], [Unit(1, hp: 1, attack: 0)], 300),
                Area(1, 1, [0], [Unit(2, attack: 4, movement: 1)]),
                Area(2, 0, [0], [Unit(3, attack: 0)], 200)]
        };
        var all = new HashSet<int> { 0, 1, 2 };
        var selection = AiSelection.Read(XElement.Parse("<country ai-engine='tactical-v5'><ai-policy reinforce-resistance-ratio='1.7' retreat-preference='2' plan-switch-margin='0.3'/></country>"), null, "unused.xml");
        Check(selection.AdaptivePlanning && selection.PersistentPlanning && selection.PostAttackPlanning
            && selection.Policy.ReinforceResistanceRatio == 1.7 && selection.Policy.RetreatPreference == 2,
            "v5 loads configurable long-term preferences while retaining v4 capabilities");
        foreach (string field in new[] { "reinforce-resistance-ratio='0'", "retreat-preference='NaN'",
            "operational-minimum-guard='0'", "defence-exit-risk='0.9'", "response-actions='0'" })
        {
            bool rejected = false;
            try { AiSelection.Read(XElement.Parse($"<country ai-engine='tactical-v5'><ai-policy {field}/></country>"), null, "unused.xml"); }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "invalid operational preference rejected: " + field);
        }
        Check(!new AiSelection("tactical-v4", new()).AdaptivePlanning
            && new AiSelection("tactical-v4", new()).PersistentPlanning, "v4 remains selectable without adaptive planning");
        foreach (string profile in new[] { "cautious", "aggressive", "mobile-defence" })
        {
            var config = XElement.Load(Path.Combine("WC2", "assets", "ai", profile + ".xml"));
            Check(AiSelection.Read(new XElement("country", new XAttribute("ai-engine", "tactical-v5"), config),
                null, "unused.xml").AdaptivePlanning, "shipped commander profile loads: " + profile);
        }

        var noProduction = TacticalEnemyResponse.Evaluate(board, all, 32768, CancellationToken.None);
        Check(noProduction.Complete && noProduction.Board.Areas[0].Owner == 1
            && noProduction.Board.Areas[2].Units[0].Hp == 100,
            "one enemy with one AP captures once and cannot spend the same AP again");
        Check(board.Areas[0].Owner == 0 && board.Areas[0].Units[0].Hp == 1
            && board.Areas[1].Units[0].Movement == 1, "opponent response leaves the input snapshot untouched");
        var through = board with { Areas = [Area(0, 0, [1, 2], [], 1),
            Area(1, 1, [0], [Unit(80, movement: 2)]), Area(2, 0, [0], [Unit(81, attack: 0)])] };
        var throughResponse = TacticalEnemyResponse.Evaluate(through, all, 32768, CancellationToken.None);
        Check(throughResponse.Board.Areas[0].Owner == 1 && throughResponse.Board.Areas[0].Units.Any(u => u.Key == 80)
            && throughResponse.Board.Areas[2].Units[0].Hp < 100,
            "enemy move-then-fire preserves ownership of its intermediate captured firing position");
        var newborn = Unit(90, attack: 10);
        var build = new TacticalCard(700, 0, 0, -1, AiSpend.Construction, 40, 0, -1, 0, -1, 0, CITY, NO_INSTALLATION);
        var draft = new TacticalRecruitCost(701, newborn.Definition.id, 60, 0, 100, newborn);
        var production = new TacticalEnemyProduction(1, 0, new([new(0, 0, build, new([draft]),
            [build], ProjectedCity: 1, ProjectedIndustry: 0)]), []);
        var funded = board with
        {
            Countries = [board.Countries[0], board.Countries[1] with { Money = 100 }],
            EnemyProduction = [production]
        };
        var response = TacticalEnemyResponse.Evaluate(funded, all, 32768, CancellationToken.None);
        Check(response.Complete && response.ProductionSpent == 100 && response.Board.Areas[0].City == 1,
            "enemy capture upgrade and recruitment share one exact treasury");
        Check(response.Board.Areas[2].Owner == 1 && response.Loss > noProduction.Loss,
            "a newborn enemy can move or attack immediately after capture and recruitment");
        Check(response.Board.Areas.SelectMany(a => a.Units).Count(u => u.Key < -1) == 1,
            "enemy response cannot buy a second unit with already spent money");
        var cooldown = TacticalEnemyResponse.Evaluate(funded with
        {
            Countries = [board.Countries[0], board.Countries[1] with { Money = 1000 }],
            EnemyProduction = [production with { CooldownCards = [draft.CardId] }]
        }, all, 32768, CancellationToken.None);
        Check(cooldown.ProductionSpent == 100 && cooldown.Board.Areas.SelectMany(a => a.Units).Count(u => u.Key < -1) == 1,
            "opponent recruitment respects one shared cooldown even with funds for repeated purchases");
        var poor = TacticalEnemyResponse.Evaluate(funded with { Countries = [board.Countries[0], board.Countries[1] with { Money = 99 }] },
            all, 32768, CancellationToken.None);
        Check(poor.ProductionSpent == 0 && poor.Board.Areas[2].Owner == 0,
            "one missing resource prevents the complete enemy build/recruit package");
        var partial = TacticalEnemyResponse.Evaluate(board with { Policy = board.Policy with { ResponseActions = 1 } },
            all, 32768, CancellationToken.None);
        Check(!partial.Complete, "an action-limited response is not reported as a safe completed search");
        Check(!TacticalEnemyResponse.Evaluate(funded with { EnemyProduction = [] }, all, 32768, CancellationToken.None).Complete,
            "uncaptured enemy production capability is uncertainty rather than zero danger");
        var alliedBlock = board with
        {
            PersistentPlanning = false, Campaign = null, LandingRegion = null, Maritime = null,
            Areas = [Area(0, 0, [1], [Unit(1)], 300), Area(1, 2, [0, 2], [], 10) with { Alliance = 1 }, Area(2, 1, [1], [Unit(2)], 200)],
            Countries = [board.Countries[0], board.Countries[1], new(2, "ally", 1, DEFEAT_TYPE.LAND)]
        };
        var alliedPlan = new TacticalOperationalPlan(alliedBlock, new double[3], CancellationToken.None);
        Check(!alliedPlan.Operations.Any(o => o.Goal == StrategicGoal.Capture && o.Target == 2),
            "regional land attack does not select a target behind allied territory without an actual own-land route: "
                + string.Join(";", alliedPlan.Operations.Select(o => $"{o.Goal}/{o.Target}/{o.Anchor}")));

        var ship = Unit(100, hp: 500, attack: 30, navy: true);
        var seaThreat = board with { Areas = [board.Areas[0], board.Areas[1] with { Sea = true, Units = [ship] }, board.Areas[2]] };
        var navalResponse = TacticalEnemyResponse.Evaluate(seaThreat, all, 32768, CancellationToken.None);
        Check(navalResponse.Board.Areas[0].Owner == 0,
            "a powerful hostile ship can damage defenders but cannot occupy a land objective");
        var suppressed = TacticalEnemyResponse.Evaluate(board with
        {
            Areas = board.Areas.Select(a => a.Id == 1
            ? a with { Units = [] } : a).ToArray()
        }, all, 32768, CancellationToken.None);
        Check(suppressed.Loss == 0 && noProduction.Loss > 0,
            "removing an attacker before its turn removes its future damage and occupation threat");

        var retreatBoard = board with
        {
            Areas = [Area(0, 0, [1, 2], [Unit(11), Unit(12), Unit(13)], 200),
            Area(1, 1, [0], [Unit(14, attack: 20)]), Area(2, 0, [0], [], 100)]
        };
        var operation = new TacticalStrategicOperation(0, 0, 0, StrategicGoal.Protect, StrategicApproach.Hold,
            0, 1, 20, 100, 200, 100, [0, 2], [0], [0], "fixture");
        var withdrawal = TacticalWithdrawalPlanner.Preview(retreatBoard, operation, CancellationToken.None);
        Check(withdrawal != null && withdrawal.Hub == 2 && withdrawal.Board.Areas[0].Units.Length == 1
            && withdrawal.Board.Areas[2].Units.Length == 2, "withdrawal concentrates legal mobile units while retaining the token guard");
        var inactive = retreatBoard with
        {
            Areas = retreatBoard.Areas.Select(a => a.Id == 0
            ? a with { Units = a.Units.Select(u => u with { Active = false }).ToArray() } : a).ToArray()
        };
        Check(TacticalWithdrawalPlanner.Preview(inactive, operation, CancellationToken.None) == null,
            "withdrawal cannot revive inactive units or grant movement");
        var filled = retreatBoard with
        {
            Areas = retreatBoard.Areas.Select(a => a.Id == 2
            ? a with { Units = [Unit(20), Unit(21), Unit(22), Unit(23)] } : a).ToArray()
        };
        Check(TacticalWithdrawalPlanner.Preview(filled, operation, CancellationToken.None) is not { Hub: 2 },
            "withdrawal cannot overfill the concentration hub");
        var low = new TacticalOperationalPlan(retreatBoard, [100, 0, 0], CancellationToken.None);
        var highBoard = retreatBoard with
        {
            Policy = retreatBoard.Policy with
            {
                RetreatPreference = 10,
                ConcentrationPreference = 10,
                HoldGroundPreference = 0,
                PlanSwitchMargin = 0
            }
        };
        var high = new TacticalOperationalPlan(highBoard, [100, 0, 0], CancellationToken.None);
        Check(low.Operations.All(o => o.Approach != StrategicApproach.Withdraw)
            && high.Operations.Any(o => o.Approach == StrategicApproach.Withdraw),
            "the same threat allows holding or a validated withdrawal according to commander preferences");
        Check(TacticalPreferences.WithdrawalOperationValue(100, 50, 80, 100, board.Policy)
            < TacticalPreferences.WithdrawalOperationValue(100, 50, 80, 0, board.Policy),
            "enemy post-retreat production lowers withdrawal utility rather than granting a distance safety bonus");

        var front = Enumerable.Range(0, 12).Select(id => Area(id, id < 6 ? 0 : 1,
            new[] { id - 1, id + 1, id < 6 ? id + 6 : id - 6 }.Where(n => n >= 0 && n < 12 && (n < 6) == (id < 6)
                || n == (id < 6 ? id + 6 : id - 6)).Distinct().ToArray(), [], 100)).ToArray();
        var geography = new TacticalOperationalMap(board with { Areas = front }, new double[12], CancellationToken.None);
        Check(geography.Regions.Length == 2 && geography.Regions.All(r => r.Border.Length <= 5)
            && geography.Regions.SelectMany(r => r.Members).Distinct().Count() == geography.Regions.Sum(r => r.Members.Length),
            "connected fronts respect width and do not assign one reserve area to multiple fronts");
        var islandBoard = board with
        {
            Areas = [Area(0, 0, [1], []), Area(1, -1, [0, 2, 3], [], sea: true),
            Area(2, 1, [1], []), Area(3, -1, [1, 4], [], sea: true), Area(4, 1, [3], [])]
        };
        var islandMap = new TacticalOperationalMap(islandBoard, new double[5], CancellationToken.None);
        Check(islandMap.Islands[0] != islandMap.Islands[2] && islandMap.Islands[2] != islandMap.Islands[4]
            && islandMap.LandingIslands(islandBoard, 2, CancellationToken.None).Contains(islandMap.Islands[4]),
            "separate physical islands can be grouped by a bounded legal sea corridor");
        Check(!new TacticalOperationalMap(islandBoard with
        {
            Areas = islandBoard.Areas.Select(a => a.Id == 3
            ? a with { Enabled = false } : a).ToArray()
        }, new double[5], CancellationToken.None)
            .LandingIslands(islandBoard with
            {
                Areas = islandBoard.Areas.Select(a => a.Id == 3
                ? a with { Enabled = false } : a).ToArray()
            }, 2, CancellationToken.None).Contains(islandMap.Islands[4]),
            "disabled sea links do not merge landing island groups");

        var strongBoard = board with
        {
            Areas = [Area(0, 0, [1, 2], [Unit(30, hp: 300, attack: 12)]),
            Area(1, 1, [0], [Unit(31, attack: 2)], 300), Area(2, 1, [0], [Unit(32, attack: 2)], 300)],
            Policy = board.Policy with { DefenceEnterRisk = 10, PlanSwitchMargin = .5 }
        };
        var first = new TacticalOperationalPlan(strongBoard, new double[3], CancellationToken.None);
        Check(first.Operations.Any(o => o.Goal == StrategicGoal.Capture && o.Approach == StrategicApproach.Advance),
            "an unthreatened front probes and chooses a high-value enemy land objective");
        var emptyObjective = strongBoard with
        {
            Areas = strongBoard.Areas.Select(a => a.Id == 1 ? a with { Units = [] } : a.Id == 2 ? a with { Enabled = false } : a).ToArray()
        };
        var emptyObjectivePlan = TacticalPlanner.Plan(emptyObjective, new(), CancellationToken.None);
        int emptyTarget = emptyObjectivePlan.CampaignState.StrategicOperations.FirstOrDefault()?.Target ?? -1;
        Check(emptyTarget >= 0 && emptyObjectivePlan.Proposals.Any(p => p.Action == AiAction.Move && p.Destination == emptyTarget),
            "an assigned regional attack advances into a reachable empty hostile objective");
        var restrictive = new TacticalOperationalPlan(strongBoard with { Policy = strongBoard.Policy with { ReinforceResistanceRatio = .1 } },
            new double[3], CancellationToken.None);
        Check(restrictive.Operations.All(o => o.Approach == StrategicApproach.Hold),
            "lowering the configurable resistance threshold changes the same front from advance to hold");
        var coalition = strongBoard with
        {
            Countries = strongBoard.Countries.Append(new TacticalCountry(2, "ally", 1, DEFEAT_TYPE.LAND)).ToArray(),
            Areas = [strongBoard.Areas[0] with { Units = [Unit(40, attack: 1)] },
                strongBoard.Areas[1] with { Neighbors = [0, 3] }, strongBoard.Areas[2],
                Area(3, 2, [1], [Unit(41, hp: 300, attack: 12)]) with { Alliance = 1 }]
        };
        var coalitionForces = TacticalAdvanceForces.Assess(new(coalition, CancellationToken.None),
            [1], [0], new HashSet<long>(), new HashSet<int> { 0 });
        Check(coalitionForces.Complete && coalitionForces.FriendlyPower > coalition.Areas[0].Units.Sum(TacticalUnitStrength.EvaluatePower),
            "exclusive regional reserves still count reachable allied fire instead of discarding coalition support");
        var chosen = first.Operations.First();
        int alternate = chosen.Target == 1 ? 2 : 1;
        var smallChange = strongBoard with
        {
            CampaignState = first.State,
            Turn = 2,
            Areas = strongBoard.Areas.Select(a => a.Id == alternate ? a with { StrategicValue = 310 } : a).ToArray()
        };
        var retained = new TacticalOperationalPlan(smallChange, new double[3], CancellationToken.None);
        Check(retained.Operations.First().Target == chosen.Target && retained.Operations.First().StartedTurn == chosen.StartedTurn,
            "commitment margin prevents minor target-value changes from oscillating the plan");
        var lost = strongBoard with
        {
            CampaignState = first.State,
            Areas = strongBoard.Areas.Select(a => a.Id == chosen.Target
            ? a with { Owner = 0, Alliance = 1 } : a).ToArray()
        };
        Check(new TacticalOperationalPlan(lost, new double[3], CancellationToken.None).Operations.All(o => o.Target != chosen.Target
            || o.Approach == StrategicApproach.Hold), "a completed objective is not retained as an enemy capture target");
        var root = TacticalPlanner.Plan(strongBoard, new(), CancellationToken.None);
        Check(root.CampaignState.StrategicOperations.Length > 0 && root.Proposals.Length > 0,
            "actual root planner emits adaptive intent and executable short-term alternatives");
        var warm = TacticalPlanner.Plan(strongBoard, new(), CancellationToken.None, root.Cache);
        Check(root.Proposals.SequenceEqual(warm.Proposals), "adaptive cached and cold planning retain deterministic proposals");

        var cardProposal = new TacticalProposal(AiAction.Card, 0, 0, 0, -1, 10, "recruit",
            new(702, 0, 0, -1, AiSpend.Reinforcement, 100, 0, newborn.Definition.id, 0, -1, 0,
                NO_CONSTRUCTION, NO_INSTALLATION, Recruit: newborn));
        var projected = TacticalProposalProjection.Apply(board with { Money = 99 }, cardProposal, new(board, CancellationToken.None));
        Check(projected == null, "whole-sequence projection rejects recruitment without the actual funds");
        var attack = new TacticalProposal(AiAction.Attack, 0, 1, 0, 30, 100, "attack");
        var hold = new TacticalProposal(AiAction.Hold, 0, 0, 0, 30, 90, "hold");
        var ranked = TacticalTurnEvaluation.Rank(strongBoard, [attack, hold], CancellationToken.None);
        Check(ranked.Length == 2 && ranked.All(p => double.IsFinite(p.Score))
            && ranked.First(p => p.Action == AiAction.Attack).Score <= attack.Score
            && ranked.First(p => p.Action == AiAction.Hold).Score == hold.Score,
            "a counter-damaged attacker does not earn false safety credit while an unchanged hold keeps its value");

        SaveChecks(first.State, Check);
        return checks;
    }

    private static void SaveChecks(AiCampaignState campaign, Action<bool, string> check)
    {
        var manager = g_GameManager;
        var saved = manager.allCountry.Select(c => (Country: c, c.Ai, c.ScenarioAi, c.AiCampaign, c.AiBudget)).ToArray();
        int count = g_Scene.areaCount;
        string path = Path.GetFullPath("tmp/v5-operation-save.bin");
        try
        {
            g_Scene.areaCount = Math.Max(count, 12);
            var country = manager.allCountry[0];
            country.Ai = new("tactical-v5", new() { ReinforceResistanceRatio = 1.7, RetreatPreference = 2 });
            country.AiCampaign = campaign;
            string state = JsonSerializer.Serialize(campaign);
            using (var file = new ecFile()) { file.Open(path, "wb"); AiPersistence.Write(file, manager); }
            country.Ai = AiSelection.Legacy; country.AiCampaign = new();
            using (var file = new ecFile()) { file.Open(path, "rb"); AiPersistence.Restore(AiPersistence.Read(file), manager); }
            check(country.Ai.Engine == "tactical-v5" && country.Ai.Policy.RetreatPreference == 2
                && JsonSerializer.Serialize(country.AiCampaign) == state,
                "v5 goal approach region and commander preferences survive the real save extension");
            var old = JsonSerializer.Deserialize<AiCampaignState>("{\"Operations\":[],\"LandingLossTurn\":-1}");
            old.Validate(12);
            check(old.StrategicOperations.Length == 0, "older campaign state loads with empty adaptive operations");
            var malformed = campaign with { StrategicOperations = [campaign.StrategicOperations[0] with { Threat = double.NaN }] };
            bool rejected = false;
            try { malformed.Validate(12); } catch (InvalidDataException) { rejected = true; }
            check(rejected, "malformed saved adaptive operation is rejected before replacing live state");
        }
        finally
        {
            g_Scene.areaCount = count;
            foreach (var s in saved)
            { s.Country.Ai = s.Ai; s.Country.ScenarioAi = s.ScenarioAi; s.Country.AiCampaign = s.AiCampaign; s.Country.AiBudget = s.AiBudget; }
        }
    }
}
