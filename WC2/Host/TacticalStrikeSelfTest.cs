using WC2.AI;

namespace WC2;

internal static class TacticalStrikeSelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical strike: " + message);
            checks++;
            Console.WriteLine("PASS " + message);
        }
        var unit = template.Areas[0].Units[0] with { Hp = 100, MaxHp = 100, Value = 100 };
        var target = template.Areas[1] with
        {
            Installation = NO_INSTALLATION, Neighbors = [], Busy = false,
            Units = Enumerable.Range(0, 3).Select(i => unit with { Key = 900 + i, Slot = i }).ToArray()
        };
        var board = template with
        {
            Areas = [template.Areas[0] with { Units = [], Neighbors = [] }, target],
            Cards = [], Money = 10000, Industry = 10000
        };
        var air = new TacticalCard(900, target.Id, 0, -1, AiSpend.Strike, 0, 0, -1,
            50, -1, 0, NO_CONSTRUCTION, NO_INSTALLATION, Strike: new(1, 10, 10));
        var bomber = air with { Id = 901, Strike = new(2, 10, 10) };
        double Score(TacticalCard card, TacticalArea area, TacticalSnapshot snapshot = null) =>
            TacticalStrikePlanner.Score(card, area, new(snapshot ?? board, CancellationToken.None));

        Check(Score(air, target) == 50 && Score(bomber, target) == 120,
            "bombing values all original stack layers at 100/80/60 percent while airstrike only hits the first");
        Check(Score(bomber, target with { Installation = ANTIAIRCRAFT }) == 36
            && Score(bomber, target with { Installation = RADAR }) == 60,
            "bombing applies anti-air and radar reduction before stack-layer falloff");
        var smallRoll = bomber with { Strike = new(2, 3, 3) };
        Check(Score(smallRoll, target with { Installation = ANTIAIRCRAFT }) == 11
            && Score(smallRoll, target with { Installation = RADAR }) == 18,
            "odd strike rolls preserve production integer rounding at each damage stage");
        var wounded = target with { Units = target.Units.Select(u => u with { Hp = 10 }).ToArray() };
        Check(Score(bomber, wounded) == 90 && Score(air, wounded) == 30,
            "strike value caps damage at remaining HP and awards each actual stack kill once");
        Check(Score(air with { Strike = new(1, 1, 2) }, target with { Units = [unit with { Hp = 10 }] }) == 17.5,
            "kill value is averaged over damage rolls rather than assuming the mean roll guarantees a kill");
        Check(Score(air, target with { Units = [] }) == 0,
            "an empty target provides no unit strike value");

        var eliminationBoard = board with
        {
            Countries = board.Countries.Select(c => c.Id == target.Owner ? c with { Defeat = DEFEAT_TYPE.ARMY } : c).ToArray(),
            Areas = [board.Areas[0], target with { Sea = true }]
        };
        var lastStack = eliminationBoard.Areas[1];
        Check(Score(air with { Strike = new(1, 100, 100) }, lastStack, eliminationBoard) == 120,
            "destroying just the first unit never earns a whole-country elimination reward");
        Check(Score(bomber with { Strike = new(2, 100, 100) }, lastStack, eliminationBoard) == 860,
            "clearing the last stack awards national elimination once after all layer outcomes");
        Check(Score(bomber with { Strike = new(3, 0, 0) }, lastStack with { Installation = ANTIAIRCRAFT }, eliminationBoard) == 860,
            "nuclear payload values removal of the entire stack independently of conventional anti-air reduction");
        var plan = TacticalPlanner.Plan(board with { Cards = [air, bomber] }, new(), CancellationToken.None);
        Check(plan.Proposals.First().Card == bomber,
            "whole-stack strike gains affect actual planner choice between equally priced payloads");
        var weakDefinition = TacticalDefinitions.Copy(unit.Definition);
        weakDefinition.minAttack = weakDefinition.maxAttack = 2;
        var eliteDefinition = TacticalDefinitions.Copy(unit.Definition);
        eliteDefinition.minAttack = eliteDefinition.maxAttack = 20;
        var weakStack = target with { Id = 1, Type = CAPITAL, City = 4, Industry = 4,
            Units = Enumerable.Range(0, 3).Select(i => unit with
                { Key = 950 + i, Slot = i, Definition = weakDefinition, Hp = 20, MaxHp = 100, Value = 400 }).ToArray() };
        var eliteStack = target with { Id = 2, Type = NORMAL, City = 0, Industry = 0,
            Units = [unit with { Key = 960, Definition = eliteDefinition, Hp = 500, MaxHp = 500,
                Defence = 2, AttackBonus = 2, Value = 100 }] };
        var nuclear = bomber with { Id = 902, Strike = new(3, 0, 0) };
        var nuclearBoard = board with { PostAttackPlanning = true,
            Countries = board.Countries.Select(c => c with { Defeat = DEFEAT_TYPE.LAND }).ToArray(),
            Areas = [board.Areas[0], weakStack, eliteStack] };
        Check(Score(nuclear, eliteStack, nuclearBoard) > Score(nuclear, weakStack, nuclearBoard),
            "v3 nuclear targeting favors actual high-HP high-output forces over expensive wounded cheap kills in a capital");
        Check(Score(nuclear, eliteStack with { Units = [eliteStack.Units[0] with { Value = 1 }] }, nuclearBoard)
            == Score(nuclear, eliteStack, nuclearBoard),
            "nuclear force removal does not depend on estimated recruitment price");
        Check(Score(nuclear, eliteStack with { Units = [eliteStack.Units[0] with { Hp = 20 }] }, nuclearBoard)
            < Score(nuclear, eliteStack, nuclearBoard),
            "nuclear targeting discounts an elite unit that has already lost most of its HP and output");
        Check(Score(nuclear, eliteStack with { Units = [eliteStack.Units[0] with { Defence = 3, AttackBonus = 3 }] }, nuclearBoard)
            > Score(nuclear, eliteStack, nuclearBoard),
            "nuclear force removal includes actual offensive and defensive enhancement bonuses");
        var nuclearChoices = new[] { nuclear with { Area = 1, Money = 300 }, nuclear with { Area = 2, Money = 300 } };
        var nuclearPlan = TacticalPlanner.Plan(nuclearBoard with { Cards = nuclearChoices }, new(), CancellationToken.None);
        Check(nuclearPlan.Proposals.First(p => p.Card?.Strike?.Payload == 3).Card.Area == 2
            && !nuclearPlan.Proposals.Any(p => p.Card == nuclearChoices[0]),
            "actual v3 nuclear purchase targets the elite stack and rejects poor damage benefit after real cost");
        var illegalElite = eliteStack with { Id = 3, Units = [eliteStack.Units[0] with { Hp = 2000, MaxHp = 2000 }] };
        var nuclearSites = TacticalStrikePlanner.NuclearSites([weakStack, illegalElite, eliteStack], board.Alliance,
            1, id => id != 3).ToArray();
        Check(nuclearSites.Length == 1 && nuclearSites[0].Id == 2,
            "nuclear candidate cap retains the strongest legal target before city or frontline ranking can discard it");
        var protectedSites = new[] { eliteStack with { Owner = board.Country, Alliance = board.Alliance },
            eliteStack with { Id = 3, Spectator = true }, eliteStack with { Id = 4, Alliance = (int)NEUTRAL },
            eliteStack with { Id = 5, Enabled = false }, eliteStack with { Id = 6, Units = [] } };
        Check(TacticalStrikePlanner.NuclearSites(protectedSites, board.Alliance, 4, _ => true).Select(a => a.Id).SequenceEqual([4]),
            "nuclear targeting permits neutral opponents while excluding allies observers disabled areas and empty sites");
        var v3Elimination = eliminationBoard with { PostAttackPlanning = true };
        Check(Score(nuclear, lastStack, v3Elimination)
            == TacticalStrikePlanner.NuclearTargetValue(lastStack) + 500,
            "v3 nuclear scoring preserves actual whole-country elimination benefit once");
        Check(Score(nuclear, weakStack, nuclearBoard with { PostAttackPlanning = false }) == 300,
            "v2 nuclear scoring keeps the prior price-based evaluation");
        return checks;
    }
}
