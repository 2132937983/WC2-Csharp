using System.Text.Json;
using WC2.AI;

namespace WC2;

internal static class TacticalSiegeReinforcementSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Siege reinforcement: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalUnit Unit(long key, int hp, int attack, double value)
        {
            var definition = new ArmyDef { id = 984000 + checked((int)key), hp = hp, movement = 3, minAttack = attack, maxAttack = attack };
            armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
            armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
            return new(key, 0, definition, hp, hp, 0, false, 0, 0, 0, 0, 0, value, 0, 0);
        }
        var weak = Unit(1, 500, 1, 200);
        var strong = Unit(2, 200, 5, 200);
        var wing = Unit(3, 100, 1, 50);
        var board = template with { Country = 0, Alliance = 1, Turn = 1, AdaptivePlanning = true,
            PostAttackPlanning = true, PersistentPlanning = false, Campaign = null, Operational = null, CampaignState = new(),
            Cards = [], TransportCards = [], EnemyProduction = [], Policy = new() { Workers = 1, CombatDepth = 0,
                DefenceEnterRisk = 9, ReinforceResistanceRatio = 10, AdvantageExpansionPreference = 0 },
            Countries = [new(0, "own", 1, DEFEAT_TYPE.LAND), new(1, "opponent", 2, DEFEAT_TYPE.LAND)],
            Areas = [new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [1, 2], [weak], StrategicValue: 500),
                new(1, 1, 2, true, false, false, 100, 0, NORMAL, NO_INSTALLATION, 0, 0, 0, [0], [strong], StrategicValue: 500),
                new(2, 1, 2, true, false, false, 0, 100, NORMAL, NO_INSTALLATION, 0, 0, 0, [0], [wing], StrategicValue: 100)] };
        var first = new TacticalOperationalPlan(board, new double[3], CancellationToken.None);
        Check(first.Operations.Single().Target == 1 && first.Operations.Single().Goal == StrategicGoal.Capture,
            "the stronger valuable target remains the persistent assault intent");
        var stalled = new TacticalOperationalPlan(board with { Turn = 3, CampaignState = first.State }, new double[3], CancellationToken.None);
        Check(stalled.Operations.Single().NeedsSiegeReinforcement && stalled.Operations.Single().LastProgressTurn == 1,
            "unchanged resistance over configured turns creates a persistent siege-reinforcement need");
        var attrition = (TacticalArea[])board.Areas.Clone(); attrition[2] = attrition[2] with { Units = [wing with { Hp = 20 }] };
        var advancing = new TacticalOperationalPlan(board with { Areas = attrition, Turn = 3, CampaignState = first.State }, new double[3], CancellationToken.None);
        Check(!advancing.Operations.Single().NeedsSiegeReinforcement && advancing.Operations.Single().LastProgressTurn == 3,
            "effective flank attrition is progress even while the main stronghold HP is unchanged");
        var saved = JsonSerializer.Deserialize<AiCampaignState>(JsonSerializer.Serialize(stalled.State)); saved.Validate(3);
        Check(saved.StrategicOperations.Single().NeedsSiegeReinforcement && saved.StrategicOperations.Single().ProgressAreas.SequenceEqual([0, 1, 2]),
            "siege progress and reinforcement intent survive campaign-state serialization");
        var reinforced = new TacticalOperationalPlan(board with { Turn = 2, CampaignState = first.State,
            Areas = board.Areas.Select(a => a.Id == 1 ? a with { Units = [strong with { Hp = 250 }] } : a).ToArray() },
            new double[3], CancellationToken.None);
        var baitRemoved = new TacticalOperationalPlan(board with { Turn = 3, CampaignState = reinforced.State },
            new double[3], CancellationToken.None);
        Check(baitRemoved.Operations.Single().LastProgressTurn == 1,
            "enemy reinforcement followed by removing only that reinforcement cannot fake persistent offensive progress");
        var chip = new TacticalOperationalPlan(board with { Turn = 2, CampaignState = first.State,
            Areas = board.Areas.Select(a => a.Id == 1 ? a with { Units = [strong with { Hp = 199 }] } : a).ToArray() },
            new double[3], CancellationToken.None);
        var accumulated = new TacticalOperationalPlan(board with { Turn = 3, CampaignState = chip.State,
            Areas = board.Areas.Select(a => a.Id == 1 ? a with { Units = [strong with { Hp = 192 }] } : a).ToArray() },
            new double[3], CancellationToken.None);
        Check(chip.Operations.Single().LastProgressTurn == 1 && accumulated.Operations.Single().LastProgressTurn == 3,
            "small attacks accumulate toward real progress instead of losing their effect at every planning snapshot");
        var reconsidered = new TacticalOperationalPlan(board with { Turn = 9, CampaignState = stalled.State },
            new double[3], CancellationToken.None);
        Check(reconsidered.Operations.Single().Reason.Contains("replanned without persistence", StringComparison.Ordinal),
            "eight stalled land-attack turns trigger a fresh objective comparison without the old commitment preference");
        var hard = board with { Areas = [board.Areas[0] with { Neighbors = [1] }, board.Areas[1]] };
        Check(new TacticalSiegeReinforcement(hard, CancellationToken.None).Demand(0, hard.Areas, [hard.Areas[1]]) > 0,
            "a formation without a profitable next-turn exchange asks for siege capability rather than mistaking spent AP for the cause");
        var wingAreas = (TacticalArea[])board.Areas.Clone(); wingAreas[2] = wingAreas[2] with { Units = [wing with { Hp = 5 }] };
        Check(new TacticalSiegeReinforcement(board with { Areas = wingAreas }, CancellationToken.None).Demand(0, wingAreas, [wingAreas[1], wingAreas[2]]) == 0,
            "a profitable wing attack prevents the immediate no-attack siege trigger");
        var basic = new TacticalCapability(40, 30, 50, 50, 0, 0);
        double Value(TacticalCapability ability) => TacticalPreferences.SiegeReinforcementValue(ability, board.Policy);
        Check(Value(basic with { Durability = 300 }) > Value(basic)
            && Value(basic with { CounterLoss = 0 }) > Value(basic)
            && Value(basic with { Output = 0, Durability = 1000 }) == 0,
            "siege quality rewards real durability and safe fire but gives no artillery-name or useless-body bonus");
        Check(Value(basic with { CounterLoss = 0, Output = 5 }) < Value(basic),
            "native matchup-reduced output can make nominally safe ranged reinforcement a worse siege choice");
        var assaultPolicy = board.Policy with { CombatDepth = 3, ProductionPlanningNodes = 65536 };
        var late = board with { Turn = 6, Policy = assaultPolicy, Operational = stalled, Money = 100, Industry = 100 };
        Check(TacticalSiegeAssaultPlanner.Stalled(late, stalled.Operations.Single())
            && !TacticalSiegeAssaultPlanner.Stalled(late with { Turn = 5 }, stalled.Operations.Single()),
            "costly assault is a separate configurable escalation after five full no-progress turns");
        var newUnit = Unit(41, 800, 30, 200) with { Active = true, Movement = 3 };
        var build = new TacticalCard(984100, 0, 0, -1, AiSpend.Construction, 20, 10,
            -1, 0, -1, 0, INDUSTRY, NO_INSTALLATION);
        late = late with { LocalProductionSites = new() { [0] = new([new(0, 0, build,
            new([new(984101, newUnit.Definition.id, 30, 10, 500, newUnit)]),
            ProjectedCity: 0, ProjectedIndustry: 1)]) } };
        var reserve = TacticalSiegeAssaultPlanner.Plan(late, new(), CancellationToken.None).FirstOrDefault();
        Check(reserve?.Action == AiAction.Card && reserve.Sequence.Commands.Count(c => c.Card != null) == 2
            && reserve.Sequence.Commands[0].Card == build,
            "a stalled front buys the complete minimal building and stronger reachable reserve package");
        var blocked = late with { Areas = late.Areas.Select(a => a.Id == 0 ? a with { Neighbors = [] }
            : a with { Neighbors = a.Neighbors.Where(id => id != 0).ToArray() }).ToArray() };
        Check(!TacticalSiegeAssaultPlanner.Plan(blocked, new(), CancellationToken.None).Any(),
            "an unreachable factory behind a blocked front cannot receive an imaginary assault role");
        Check(!TacticalSiegeAssaultPlanner.Plan(late with { Money = 40 }, new(), CancellationToken.None).Any(),
            "an affordable factory without money for its stronger recruit is not submitted alone");
        var gathered = late with { LocalProductionSites = null, Areas = late.Areas.Select(a => a.Id == 0
            ? a with { Units = Enumerable.Range(50, 3).Select((key, slot) => newUnit with { Key = key, Slot = slot }).ToArray() } : a).ToArray() };
        var assault = TacticalSiegeAssaultPlanner.Plan(gathered, new(), CancellationToken.None).FirstOrDefault();
        Check(assault?.Sequence.Commands.Any(c => c.Action == AiAction.Attack) == true
            && assault.OperationPriority == 1 && !assault.Sequence.Commands.Any(c => c.Card != null),
            "a ready effective concentration launches a concrete assault instead of buying reserves indefinitely");
        var nuclear = new TacticalCard(984200, 1, 0, -1, AiSpend.Strike, 10, 10, -1, 0, -1, 0,
            NO_CONSTRUCTION, NO_INSTALLATION, Strike: new((int)COMBAT_AIRSTRIKE_PAYLOAD_NUCLEAR, 0, 0));
        double ordinaryNuke = TacticalStrikePlanner.Score(nuclear, late.Areas[1], new(late with { Operational = null }, CancellationToken.None));
        double siegeNuke = TacticalStrikePlanner.Score(nuclear, late.Areas[1], new(late, CancellationToken.None));
        Check(Math.Abs(siegeNuke - ordinaryNuke * late.Policy.SiegeNuclearPriority) < .001
            && TacticalStrikePlanner.Score(nuclear, late.Areas[1], new(late with { Turn = 3 }, CancellationToken.None)) == ordinaryNuke,
            "nuclear priority rises only for the persistently stalled hostile front and retains real force value");
        var allied = late with { Areas = late.Areas.Select(a => a.Id is 1 or 2
            ? a with { Owner = 0, Alliance = 1 } : a).ToArray() };
        Check(!TacticalSiegeAssaultPlanner.Plan(allied, new(), CancellationToken.None).Any(),
            "an objective captured by allies immediately terminates the assault capability");
        return checks;
    }
}
