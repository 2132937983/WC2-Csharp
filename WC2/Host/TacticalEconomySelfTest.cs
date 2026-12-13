using WC2.AI;

namespace WC2;

internal static class TacticalEconomySelfTest
{
    internal static int Run(TacticalSnapshot template)
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Tactical economy: " + message);
            checks++; Console.WriteLine("PASS " + message);
        }
        TacticalCard Build(int id, CONSTRUCTION_TYPE construction, double tax, double industry) =>
            new(id, 0, 0, -1, AiSpend.Construction, 10, 0, -1, 0, -1, 0, construction, NO_INSTALLATION,
                EconomicGain: tax + industry * 2, TaxGain: tax, IndustryGain: industry);
        var city = Build(801, CITY, 5, 0);
        var industry = Build(802, INDUSTRY, 0, 5);
        var board = template with
        {
            Country = 0, Alliance = 1, Money = 20, Industry = 1000, Cards = [city, industry],
            ResourceDemand = new(100, 100), MoneyIncome = 20, IndustryIncome = 1000,
            Areas = [new(0, 0, 1, true, false, false, 0, 0, NORMAL, NO_INSTALLATION, 3, 0, 0, [], [])]
        };
        var budget = new AiBudgetState();
        var scores = TacticalEconomy.RearScores(board, budget, [0]);
        Check(TacticalEconomy.Scarcity(board) == ScarceResource.Money && scores.ContainsKey(city)
            && !scores.ContainsKey(industry), "money-poor rear economy prefers tax income even when industrial gain has a larger generic value");
        var industrialShortage = board with { Money = 1000, Industry = 20, MoneyIncome = 1000, IndustryIncome = 20 };
        Check(TacticalEconomy.Scarcity(board with { Money = 10000, Industry = 0 }) == ScarceResource.Money
            && TacticalEconomy.Scarcity(industrialShortage with { Money = 0, Industry = 10000 }) == ScarceResource.Industry,
            "construction scarcity follows per-turn income even when treasury balances suggest the opposite");
        scores = TacticalEconomy.RearScores(industrialShortage, budget, [0]);
        Check(TacticalEconomy.Scarcity(industrialShortage) == ScarceResource.Industry
            && scores.ContainsKey(industry) && !scores.ContainsKey(city),
            "industry-poor rear economy selects industrial production instead of another city");
        Check(TacticalPlanner.Plan(board, budget, CancellationToken.None).Proposals.First().Card == city
            && TacticalPlanner.Plan(industrialShortage, budget, CancellationToken.None).Proposals.First().Card == industry,
            "resource priorities reach the actual country action plan");
        Check(TacticalEconomy.RearScores(board with { Cards = [industry] }, budget, [0]).ContainsKey(industry),
            "another productive resource is allowed when the scarce resource cannot be improved");
        var costlyCity = city with { Money = 100 };
        Check(TacticalEconomy.RearScores(board with { Cards = [costlyCity, industry] }, budget, [0]).ContainsKey(industry),
            "unaffordable scarce-resource construction does not freeze every other rear investment");
        Check(TacticalEconomy.RearScores(board with { Policy = board.Policy with { ConstructionShare = 0 } }, budget, [0]).Count == 0,
            "resource policy respects a disabled construction budget");
        Check(TacticalEconomy.RearScores(board with { Cards = [Build(803, AIRPORT, 0, 0)] }, budget, [0]).Count == 0,
            "rear buildings without resource gains do not masquerade as an economy fix");
        var hybrid = Build(804, AIRPORT, 2, 3);
        Check(TacticalEconomy.RearScores(board with { Cards = [hybrid] }, budget, [0]).ContainsKey(hybrid)
            && TacticalEconomy.RearScores(industrialShortage with { Cards = [hybrid] }, budget, [0]).ContainsKey(hybrid),
            "the real resource gains of a custom card matter rather than its building label");
        var demand = TacticalEconomy.Demand([(100, 50), (200, 0), (1000, 500)]);
        Check(demand.Money == 400 && demand.Industry == 100,
            "income scarcity compares coverage against separate recruitment cost scales");
        Check(TacticalEconomy.Scarcity(board with { ResourceDemand = new(100, 0) }) == ScarceResource.Money,
            "a country without industrial spending demand does not build industry merely because the number is lower");
        Check(TacticalEconomy.FrontlineBonus(board, city) is > 0 and <= 8
            && TacticalEconomy.FrontlineBonus(board, industry) == 0,
            "resource scarcity only adds a small bounded frontline preference");
        var definition = new ArmyDef { id = 880, hp = 100, movement = 2, minAttack = 2, maxAttack = 2 };
        armydef_internal.SetDefaultCombatProfile(definition.combat.attack);
        armydef_internal.SetDefaultCombatProfile(definition.combat.counter);
        var enemy = new TacticalUnit(880, 0, definition, 100, 100, 2, true, 0, 0, 0, 0, 0, 100, 0, 0);
        var paired = industry with { Followup = new(881, 880, 10, 0, 150) };
        var frontline = board with { Cards = [paired], Areas = [board.Areas[0] with { Neighbors = [1] },
            board.Areas[0] with { Id = 1, Owner = 1, Alliance = 2, Neighbors = [0], Units = [enemy] }] };
        Check(TacticalPlanner.Plan(frontline, budget, CancellationToken.None).Proposals.Any(p =>
            p.Card == paired && p.Sequence?.Commands.Count == 2),
            "money scarcity does not veto a frontline industry-plus-recruitment mission");
        return checks;
    }
}
